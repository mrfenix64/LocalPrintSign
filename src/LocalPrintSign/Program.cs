using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using LocalPrintSign.Core;

namespace LocalPrintSign
{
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
        internal const string SingleInstanceMutexName = @"Local\LocalPrintSign";
        internal const string ShowUiEventName = @"Local\LocalPrintSign_ShowUi";
        private const string AppVersion = "1.0.0";

        [STAThread]
        private static int Main(string[] args)
        {
            AppOptions options = AppOptions.Parse(args);
            if (options.Once)
            {
                return RunOnce(options);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            PairingInfo fromName = PairingParser.ParseExecutablePath(Application.ExecutablePath);
            bool allowInstallerFlow = string.IsNullOrEmpty(options.ExplicitConfigPath);
            AgentConfig existing = new ConfigStore(options.ConfigPath).Load();
            bool hasConfig = existing != null && !string.IsNullOrEmpty(existing.Url) && !string.IsNullOrEmpty(existing.Token);

            // При запуске с токеном в имени файла или первой установке вне папки программы
            // привязка выполняется ДО захвата рабочего мьютекса, а затем запускается копия из %LOCALAPPDATA%.
            if (allowInstallerFlow && (fromName != null || (!hasConfig && !SelfInstall.IsRunningFromInstallDir())))
            {
                return RunInstallerPairing(options, fromName);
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
                    Application.Run(new TrayAppContext(options, AppVersion, showUiEvent));
                }
            }

            return 0;
        }

        private static int RunInstallerPairing(AppOptions options, PairingInfo fromName)
        {
            var transport = new HttpAgentTransport(AppVersion);
            using (var dlg = new PairDialog(transport, AppVersion, fromName))
            {
                if (dlg.ShowDialog() != DialogResult.OK || dlg.ResultConfig == null)
                {
                    return 0;
                }

                SelfInstall.StopOtherInstancesInInstallDir();
                SelfInstall.WaitForMutexRelease(SingleInstanceMutexName, 3000);

                string targetExe = SelfInstall.DefaultExePath;
                if (!SelfInstall.IsRunningFromInstallDir())
                {
                    targetExe = SelfInstall.CopyToInstallDir();
                }

                var configStore = new ConfigStore(options.ConfigPath);
                configStore.Save(dlg.ResultConfig);
                new FileLogger(Path.Combine(SelfInstall.DefaultInstallDir, "agent.log")).Info("установлен, версия " + AppVersion);

                try
                {
                    AutoRunManager.SetEnabled(dlg.EnableAutostart, targetExe);
                }
                catch
                {
                    // Автозапуск пользователь сможет включить в окне состояния.
                }

                // Если процесс уже работает из папки установки, запускаем себя без захвата файла в Downloads.
                if (!SelfInstall.IsRunningFromInstallDir())
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = targetExe,
                        WorkingDirectory = SelfInstall.DefaultInstallDir,
                        UseShellExecute = true
                    });
                    return 0;
                }

                bool createdNew;
                using (var mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
                {
                    if (!createdNew)
                    {
                        return 0;
                    }

                    using (var showUiEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowUiEventName))
                    {
                        Application.Run(new TrayAppContext(options, AppVersion, showUiEvent));
                    }
                }

                return 0;
            }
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
