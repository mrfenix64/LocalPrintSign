using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LocalPrintSign.Core;

namespace LocalPrintSign
{
    internal sealed class MainForm : Form
    {
        private readonly string _dataDir;
        private readonly string _version;
        private readonly WinCryptoProBackend _signBackend;
        private readonly Action _onRepair;
        private readonly Action _onUninstall;
        private readonly Action<bool> _onAutostartChanged;

        private readonly Label _connectionLabel;
        private readonly Label _serverLabel;
        private readonly Label _printersLabel;
        private readonly Label _lastPrintLabel;
        private readonly Label _signStatusLabel;
        private readonly Label _cspLabel;
        private readonly Label _licenseLabel;
        private readonly Label _rutokenLabel;
        private readonly Label _jacartaLabel;
        private readonly Label _certsLabel;
        private readonly CheckBox _autostartCheck;
        private bool _updatingAutostart;

        public bool AllowExit { get; set; }

        public MainForm(
            string dataDir,
            string version,
            WinCryptoProBackend signBackend,
            Action onRepair,
            Action onUninstall,
            Action<bool> onAutostartChanged)
        {
            _dataDir = dataDir;
            _version = version;
            _signBackend = signBackend;
            _onRepair = onRepair;
            _onUninstall = onUninstall;
            _onAutostartChanged = onAutostartChanged;

            Text = "LocalPrintSign " + _version;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(540, 446);
            Font = new Font("Segoe UI", 9F);

            var printGroup = new GroupBox { Left = 14, Top = 12, Width = 512, Height = 132, Text = "Связь и печать" };
            _connectionLabel = new Label { Left = 14, Top = 24, Width = 340, Height = 20, Text = "Статус: запуск..." };
            _serverLabel = new Label { Left = 14, Top = 48, Width = 484, Height = 20, Text = "Сервер: -" };
            _printersLabel = new Label { Left = 14, Top = 72, Width = 484, Height = 20, Text = "Принтеры: -" };
            _lastPrintLabel = new Label { Left = 14, Top = 96, Width = 330, Height = 20, Text = "Последняя печать: -" };
            var repairBtn = new Button { Left = 354, Top = 92, Width = 144, Height = 26, Text = "Привязать заново" };
            repairBtn.Click += (s, e) => _onRepair();
            printGroup.Controls.AddRange(new Control[] { _connectionLabel, _serverLabel, _printersLabel, _lastPrintLabel, repairBtn });

            var signGroup = new GroupBox { Left = 14, Top = 152, Width = 512, Height = 190, Text = "Подпись и драйверы" };
            _signStatusLabel = new Label { Left = 14, Top = 24, Width = 484, Height = 20, Text = "Служба подписи: не запрашивалась сервером" };
            _cspLabel = new Label { Left = 14, Top = 48, Width = 330, Height = 20, Text = "КриптоПро CSP: проверка..." };
            _licenseLabel = new Label { Left = 14, Top = 72, Width = 484, Height = 20, Text = "Лицензия CSP: -" };
            _rutokenLabel = new Label { Left = 14, Top = 96, Width = 330, Height = 20, Text = "Рутокен: -" };
            _jacartaLabel = new Label { Left = 14, Top = 120, Width = 330, Height = 20, Text = "JaCarta: -" };
            _certsLabel = new Label { Left = 14, Top = 144, Width = 330, Height = 20, Text = "Сертификаты с ИНН и ключом: -" };

            var cspBtn = new Button { Left = 354, Top = 44, Width = 144, Height = 24, Text = "Скачать КриптоПро" };
            var rutokenBtn = new Button { Left = 354, Top = 92, Width = 144, Height = 24, Text = "Драйвер Рутокен" };
            var jacartaBtn = new Button { Left = 354, Top = 118, Width = 144, Height = 24, Text = "Клиент JaCarta" };
            var refreshBtn = new Button { Left = 354, Top = 148, Width = 144, Height = 26, Text = "Проверить снова" };

            cspBtn.Click += (s, e) => OpenUrl(WinEnvDiagnostics.CryptoProUrl);
            rutokenBtn.Click += (s, e) => OpenUrl(WinEnvDiagnostics.RutokenUrl);
            jacartaBtn.Click += (s, e) => OpenUrl(WinEnvDiagnostics.JaCartaUrl);
            refreshBtn.Click += (s, e) => RefreshDiagnostics();

            signGroup.Controls.AddRange(new Control[]
            {
                _signStatusLabel, _cspLabel, _licenseLabel, _rutokenLabel, _jacartaLabel, _certsLabel,
                cspBtn, rutokenBtn, jacartaBtn, refreshBtn
            });

            var manageGroup = new GroupBox { Left = 14, Top = 350, Width = 512, Height = 82, Text = "Управление" };
            _autostartCheck = new CheckBox
            {
                Left = 14,
                Top = 24,
                Width = 484,
                Text = "Запускать вместе с Windows (автозапуск текущего пользователя)"
            };
            _autostartCheck.CheckedChanged += (s, e) =>
            {
                if (!_updatingAutostart)
                {
                    _onAutostartChanged(_autostartCheck.Checked);
                }
            };

            var logsBtn = new Button { Left = 14, Top = 48, Width = 160, Height = 26, Text = "Открыть папку логов" };
            logsBtn.Click += (s, e) => OpenLogsFolder();
            var uninstallBtn = new Button { Left = 278, Top = 48, Width = 220, Height = 26, Text = "Отключить и удалить помощник" };
            uninstallBtn.Click += (s, e) => _onUninstall();
            manageGroup.Controls.AddRange(new Control[] { _autostartCheck, logsBtn, uninstallBtn });

            Controls.AddRange(new Control[] { printGroup, signGroup, manageGroup });
            RefreshDiagnostics();
        }

        public void SetServer(string url)
        {
            UpdateUi(() => _serverLabel.Text = "Сервер: " + (string.IsNullOrEmpty(url) ? "-" : PairingParser.ExtractHost(url)));
        }

        public void SetConnection(ConnectionState state, string detail)
        {
            UpdateUi(() =>
            {
                _connectionLabel.Text = "Статус: " + detail;
                _connectionLabel.ForeColor = state == ConnectionState.Online
                    ? Color.FromArgb(21, 128, 61)
                    : (state == ConnectionState.CertError || state == ConnectionState.Unpaired
                        ? Color.FromArgb(185, 28, 28)
                        : Color.FromArgb(161, 98, 7));
            });
        }

        public void SetLastPrint(string text)
        {
            UpdateUi(() => _lastPrintLabel.Text = "Последняя печать: " + text);
        }

        public void SetSignActive(bool active)
        {
            UpdateUi(() => _signStatusLabel.Text = active
                ? "Служба подписи: активна"
                : "Служба подписи: не запрашивалась сервером");
        }

        public void SetLastSign(string text)
        {
            UpdateUi(() => _signStatusLabel.Text = "Служба подписи: " + text);
        }

        public void RefreshAutostart(bool enabled)
        {
            UpdateUi(() =>
            {
                _updatingAutostart = true;
                try
                {
                    _autostartCheck.Checked = enabled;
                }
                finally
                {
                    _updatingAutostart = false;
                }
            });
        }

        public void RefreshDiagnostics()
        {
            UpdateUi(() =>
            {
                string[] printers = WinRawPrinter.GetInstalledPrinters();
                _printersLabel.Text = printers.Length > 0
                    ? "Принтеры: " + string.Join(", ", printers)
                    : "Принтеры: не найдены";

                EnvironmentSnapshot snap = WinEnvDiagnostics.Collect(_signBackend);
                if (string.IsNullOrEmpty(snap.CspVersion))
                {
                    _cspLabel.Text = "КриптоПро CSP: не найден";
                    _cspLabel.ForeColor = Color.FromArgb(185, 28, 28);
                }
                else if (snap.CspVersionSupported)
                {
                    _cspLabel.Text = "КриптоПро CSP: " + snap.CspVersion;
                    _cspLabel.ForeColor = Color.FromArgb(21, 128, 61);
                }
                else
                {
                    _cspLabel.Text = "КриптоПро CSP: " + snap.CspVersion + " (нужна 5.0 R2+)";
                    _cspLabel.ForeColor = Color.FromArgb(185, 28, 28);
                }

                if (snap.License != null && (!string.IsNullOrEmpty(snap.License.Type) || !string.IsNullOrEmpty(snap.License.Expires)))
                {
                    _licenseLabel.Text = "Лицензия CSP: "
                        + (snap.License.Type ?? "-")
                        + (string.IsNullOrEmpty(snap.License.Expires) ? string.Empty : ", до " + snap.License.Expires);
                }
                else
                {
                    _licenseLabel.Text = "Лицензия CSP: не прочитана";
                }

                _rutokenLabel.Text = snap.Rutoken.Installed
                    ? "Рутокен: установлен (" + snap.Rutoken.Version + ")"
                    : "Рутокен: не найден";
                _rutokenLabel.ForeColor = snap.Rutoken.Installed ? Color.FromArgb(21, 128, 61) : Color.FromArgb(71, 85, 105);

                _jacartaLabel.Text = snap.JaCarta.Installed
                    ? "JaCarta: установлен (" + snap.JaCarta.Version + ")"
                    : "JaCarta: не найден";
                _jacartaLabel.ForeColor = snap.JaCarta.Installed ? Color.FromArgb(21, 128, 61) : Color.FromArgb(71, 85, 105);

                DateTime now = DateTime.Now;
                int usable = snap.Certificates == null
                    ? 0
                    : snap.Certificates.Count(c => c.HasKey && c.NotAfter > now);
                _certsLabel.Text = "Сертификаты с ИНН и ключом: " + usable;
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            base.OnFormClosing(e);
        }

        private void OpenUrl(string url)
        {
            try
            {
                WinEnvDiagnostics.OpenInBrowser(url);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось открыть браузер: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenLogsFolder()
        {
            try
            {
                System.IO.Directory.CreateDirectory(_dataDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = _dataDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось открыть папку: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void UpdateUi(Action action)
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(action);
                }
                catch
                {
                    // Форма закрывается.
                }
            }
            else
            {
                action();
            }
        }
    }
}
