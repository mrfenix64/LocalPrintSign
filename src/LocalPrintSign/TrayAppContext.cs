using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using LocalPrintSign.Core;

namespace LocalPrintSign
{
    internal sealed class TrayAppContext : ApplicationContext, IStatusSink
    {
        private readonly AppOptions _options;
        private readonly string _dataDir;
        private readonly string _version;
        private readonly ConfigStore _configStore;
        private readonly DoneStore _doneStore;
        private readonly FileLogger _agentLogger;
        private readonly FileLogger _signLogger;
        private readonly HttpAgentTransport _transport;
        private readonly WinPrinterBackend _printerBackend;
        private readonly WinCryptoProBackend _signBackend;
        private readonly NotifyIcon _trayIcon;
        private readonly MainForm _mainForm;
        private readonly EventWaitHandle _showUiEvent;
        private readonly CancellationTokenSource _uiSignalCts = new CancellationTokenSource();

        private readonly object _workerLock = new object();
        private CancellationTokenSource _workerCts;
        private Thread _printThread;
        private Thread _signThread;
        private bool _signStarted;
        private AgentConfig _currentConfig;

        public TrayAppContext(AppOptions options, string version, EventWaitHandle showUiEvent)
        {
            _options = options;
            _version = version;
            _showUiEvent = showUiEvent;
            _dataDir = Path.GetDirectoryName(Path.GetFullPath(options.ConfigPath)) ?? SelfInstall.DefaultInstallDir;
            _configStore = new ConfigStore(options.ConfigPath);
            _doneStore = new DoneStore(Path.Combine(_dataDir, "done.json"));
            _agentLogger = new FileLogger(Path.Combine(_dataDir, "agent.log"));
            _signLogger = new FileLogger(Path.Combine(_dataDir, "sign.log"));
            _transport = new HttpAgentTransport(_version);
            _printerBackend = new WinPrinterBackend(options.DryRunDir, _agentLogger);
            _signBackend = new WinCryptoProBackend(_dataDir, _signLogger);

            _mainForm = new MainForm(
                _dataDir,
                _version,
                _signBackend,
                OnRepairClick,
                OnUninstallClick,
                OnAutostartChanged);
            _mainForm.RefreshAutostart(AutoRunManager.IsEnabled());

            var menu = new ContextMenuStrip();
            menu.Items.Add("Открыть состояние", null, (s, e) => ShowMainWindow());
            menu.Items.Add("Привязать заново", null, (s, e) => OnRepairClick());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, (s, e) => ExitApplication());

            _trayIcon = new NotifyIcon
            {
                Icon = AppIconFactory.CreateTrayIcon(ConnectionState.Stopped),
                Text = "LocalPrintSign " + _version,
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ShowMainWindow();

            StartShowUiListener();
            Bootstrap();
        }

        private void Bootstrap()
        {
            PairingInfo fromName = PairingParser.ParseExecutablePath(Application.ExecutablePath);
            AgentConfig existing = _configStore.Load();

            // Новый запуск с токеном в имени файла всегда открывает окно подтверждения привязки.
            if (fromName != null || existing == null || string.IsNullOrEmpty(existing.Url) || string.IsNullOrEmpty(existing.Token))
            {
                if (!RunPairDialog(fromName, existing == null))
                {
                    if (existing == null)
                    {
                        ExitApplication();
                        return;
                    }

                    StartWorkers(existing);
                    if (!_options.Minimized)
                    {
                        ShowMainWindow();
                    }

                    return;
                }

                return;
            }

            StartWorkers(existing);
            if (!_options.Minimized)
            {
                ShowMainWindow();
            }
        }

        private bool RunPairDialog(PairingInfo initialInfo, bool isFirstSetup)
        {
            using (var dlg = new PairDialog(_transport, _version, initialInfo))
            {
                if (dlg.ShowDialog() != DialogResult.OK || dlg.ResultConfig == null)
                {
                    return false;
                }

                StopWorkers();
                string exePath = Application.ExecutablePath;
                if (!SelfInstall.IsRunningFromInstallDir() && string.IsNullOrEmpty(_options.ExplicitConfigPath))
                {
                    try
                    {
                        SelfInstall.StopOtherInstancesInInstallDir();
                        exePath = SelfInstall.CopyToInstallDir();
                    }
                    catch (Exception ex)
                    {
                        _agentLogger.Info("не удалось скопировать в папку установки: " + ex.Message);
                    }
                }

                _configStore.Save(dlg.ResultConfig);
                try
                {
                    AutoRunManager.SetEnabled(dlg.EnableAutostart, exePath);
                    _mainForm.RefreshAutostart(AutoRunManager.IsEnabled());
                }
                catch (Exception ex)
                {
                    _agentLogger.Info("не удалось обновить автозапуск: " + ex.Message);
                }

                _agentLogger.Info("установлен, версия " + _version);
                StartWorkers(dlg.ResultConfig);
                if (dlg.ServerWantsSign)
                {
                    EnsureSignWorkerStarted();
                }

                _trayIcon.ShowBalloonTip(4000, "LocalPrintSign", "Компьютер подключён к серверу.", ToolTipIcon.Info);
                if (isFirstSetup)
                {
                    ShowMainWindow();
                }

                return true;
            }
        }

        private void StartWorkers(AgentConfig config)
        {
            lock (_workerLock)
            {
                StopWorkersLocked();
                _currentConfig = config;
                _signStarted = false;
                _workerCts = new CancellationTokenSource();
                CancellationToken token = _workerCts.Token;
                _mainForm.SetServer(config.Url);

                var worker = new PrintWorker(
                    _transport,
                    _printerBackend,
                    _doneStore,
                    _agentLogger,
                    this,
                    EnsureSignWorkerStarted,
                    null,
                    ms => token.WaitHandle.WaitOne(ms));

                _printThread = new Thread(() => worker.Run(config, _options.Once, token))
                {
                    IsBackground = true,
                    Name = "LocalPrintSign.PrintWorker"
                };
                _printThread.Start();
            }
        }

        private void EnsureSignWorkerStarted()
        {
            lock (_workerLock)
            {
                if (_signStarted || _currentConfig == null || _workerCts == null || _workerCts.IsCancellationRequested)
                {
                    return;
                }

                _signStarted = true;
                AgentConfig config = _currentConfig;
                CancellationToken token = _workerCts.Token;
                var signWorker = new SignWorker(
                    new HttpAgentTransport(_version),
                    _signBackend,
                    _configStore,
                    _signLogger,
                    this,
                    _version,
                    null,
                    null,
                    ms => token.WaitHandle.WaitOne(ms));

                _signThread = new Thread(() => signWorker.Run(config, _options.Once, token))
                {
                    IsBackground = true,
                    Name = "LocalPrintSign.SignWorker"
                };
                _signThread.Start();
            }
        }

        private void StopWorkers()
        {
            lock (_workerLock)
            {
                StopWorkersLocked();
            }
        }

        private void StopWorkersLocked()
        {
            if (_workerCts != null)
            {
                _workerCts.Cancel();
                _workerCts.Dispose();
                _workerCts = null;
            }

            _signStarted = false;
        }

        private void StartShowUiListener()
        {
            if (_showUiEvent == null)
            {
                return;
            }

            var thread = new Thread(() =>
            {
                WaitHandle[] handles = new WaitHandle[] { _showUiEvent, _uiSignalCts.Token.WaitHandle };
                while (!_uiSignalCts.IsCancellationRequested)
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx == 0)
                    {
                        ShowMainWindow();
                    }
                    else
                    {
                        return;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "LocalPrintSign.UiSignal"
            };
            thread.Start();
        }

        private void ShowMainWindow()
        {
            if (_mainForm.IsDisposed)
            {
                return;
            }

            if (_mainForm.InvokeRequired)
            {
                _mainForm.BeginInvoke(new Action(ShowMainWindow));
                return;
            }

            _mainForm.RefreshAutostart(AutoRunManager.IsEnabled());
            _mainForm.RefreshDiagnostics();
            if (!_mainForm.Visible)
            {
                _mainForm.Show();
            }

            if (_mainForm.WindowState == FormWindowState.Minimized)
            {
                _mainForm.WindowState = FormWindowState.Normal;
            }

            _mainForm.Activate();
        }

        private void OnRepairClick()
        {
            RunPairDialog(null, false);
        }

        private void OnAutostartChanged(bool enabled)
        {
            try
            {
                string exe = SelfInstall.IsRunningFromInstallDir() ? SelfInstall.DefaultExePath : Application.ExecutablePath;
                AutoRunManager.SetEnabled(enabled, exe);
            }
            catch (Exception ex)
            {
                MessageBox.Show(_mainForm, "Не удалось изменить автозапуск: " + ex.Message, "LocalPrintSign", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _mainForm.RefreshAutostart(AutoRunManager.IsEnabled());
            }
        }

        private void OnUninstallClick()
        {
            DialogResult answer = MessageBox.Show(
                _mainForm,
                "Отключить автозапуск, удалить настройки, журналы и программу LocalPrintSign с этого компьютера?",
                "Удаление LocalPrintSign",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                return;
            }

            StopWorkers();
            try
            {
                SelfInstall.ScheduleSelfDeleteAndRemoveData(_dataDir, Application.ExecutablePath);
            }
            catch (Exception ex)
            {
                MessageBox.Show(_mainForm, "Часть файлов не удалось удалить автоматически: " + ex.Message, "LocalPrintSign", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            ExitApplication();
        }

        private void ExitApplication()
        {
            _uiSignalCts.Cancel();
            StopWorkers();
            _mainForm.AllowExit = true;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _mainForm.Close();
            _mainForm.Dispose();
            ExitThread();
        }

        public void SetConnection(ConnectionState state, string detail)
        {
            _mainForm.SetConnection(state, detail);
            UpdateTrayIcon(state, detail);
        }

        public void SetLastPrint(string text)
        {
            _mainForm.SetLastPrint(text);
        }

        public void SetSignActive(bool active)
        {
            _mainForm.SetSignActive(active);
        }

        public void SetLastSign(string text)
        {
            _mainForm.SetLastSign(text);
        }

        private void UpdateTrayIcon(ConnectionState state, string detail)
        {
            if (_mainForm.IsDisposed)
            {
                return;
            }

            if (_mainForm.InvokeRequired)
            {
                try
                {
                    _mainForm.BeginInvoke(new Action(() => UpdateTrayIcon(state, detail)));
                }
                catch
                {
                    // Форма закрывается.
                }

                return;
            }

            Icon old = _trayIcon.Icon;
            _trayIcon.Icon = AppIconFactory.CreateTrayIcon(state);
            if (old != null)
            {
                old.Dispose();
            }

            string tip = "LocalPrintSign: " + (detail ?? string.Empty);
            _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }
    }

    internal sealed class AppOptions
    {
        public string ConfigPath { get; set; }
        public string ExplicitConfigPath { get; set; }
        public string DryRunDir { get; set; }
        public bool Once { get; set; }
        public bool Minimized { get; set; }

        public static AppOptions Parse(string[] args)
        {
            var opts = new AppOptions
            {
                ConfigPath = Path.Combine(SelfInstall.DefaultInstallDir, "config.json")
            };

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    opts.ConfigPath = args[++i];
                    opts.ExplicitConfigPath = opts.ConfigPath;
                }
                else if (string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    opts.DryRunDir = args[++i];
                }
                else if (string.Equals(arg, "--once", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Once = true;
                }
                else if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Minimized = true;
                }
            }

            return opts;
        }
    }

    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\LocalPrintSign";
        private const string ShowUiEventName = @"Local\LocalPrintSign_ShowUi";
        private const string AppVersion = "1.0.0";

        [STAThread]
        private static int Main(string[] args)
        {
            AppOptions options = AppOptions.Parse(args);
            if (options.Once)
            {
                return RunOnce(options);
            }

            bool createdNew;
            using (var mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    EventWaitHandle existingEvent;
                    if (EventWaitHandle.TryOpenExisting(ShowUiEventName, out existingEvent))
                    {
                        using (existingEvent)
                        {
                            existingEvent.Set();
                        }
                    }

                    return 0;
                }

                using (var showUiEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowUiEventName))
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new TrayAppContext(options, AppVersion, showUiEvent));
                }
            }

            return 0;
        }

        private static int RunOnce(AppOptions options)
        {
            string dataDir = Path.GetDirectoryName(Path.GetFullPath(options.ConfigPath)) ?? SelfInstall.DefaultInstallDir;
            var configStore = new ConfigStore(options.ConfigPath);
            var logger = new FileLogger(Path.Combine(dataDir, "agent.log"));
            AgentConfig cfg = configStore.Load();
            if (cfg == null || string.IsNullOrEmpty(cfg.Url) || string.IsNullOrEmpty(cfg.Token))
            {
                logger.Info("нет config.json, нужна привязка");
                return 3;
            }

            var transport = new HttpAgentTransport(AppVersion);
            var doneStore = new DoneStore(Path.Combine(dataDir, "done.json"));
            var printer = new WinPrinterBackend(options.DryRunDir, logger);
            var signBackend = new WinCryptoProBackend(dataDir, new FileLogger(Path.Combine(dataDir, "sign.log")));
            bool runSign = false;

            using (var cts = new CancellationTokenSource())
            {
                var printWorker = new PrintWorker(transport, printer, doneStore, logger, new NullStatusSink(), () => runSign = true);
                bool ok = printWorker.Run(cfg, true, cts.Token);
                if (ok && runSign)
                {
                    var signWorker = new SignWorker(
                        transport,
                        signBackend,
                        configStore,
                        new FileLogger(Path.Combine(dataDir, "sign.log")),
                        new NullStatusSink(),
                        AppVersion);
                    signWorker.Run(cfg, true, cts.Token);
                }

                return ok ? 0 : 2;
            }
        }
    }
}
