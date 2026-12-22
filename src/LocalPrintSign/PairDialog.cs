using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using LocalPrintSign.Core;

namespace LocalPrintSign
{
    internal static class AppIconFactory
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Icon CreateTrayIcon(ConnectionState state)
        {
            Color dot = Color.FromArgb(148, 163, 184);
            if (state == ConnectionState.Online)
            {
                dot = Color.FromArgb(22, 163, 74);
            }
            else if (state == ConnectionState.Connecting || state == ConnectionState.Offline)
            {
                dot = Color.FromArgb(217, 119, 6);
            }
            else if (state == ConnectionState.CertError || state == ConnectionState.Unpaired)
            {
                dot = Color.FromArgb(220, 38, 38);
            }

            using (var bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bg = new SolidBrush(Color.White))
                using (var border = new Pen(Color.FromArgb(51, 65, 85), 2))
                {
                    g.FillRectangle(bg, 4, 3, 24, 26);
                    g.DrawRectangle(border, 4, 3, 24, 26);
                }

                using (var line = new Pen(Color.FromArgb(100, 116, 139), 2))
                {
                    g.DrawLine(line, 9, 9, 23, 9);
                    g.DrawLine(line, 9, 14, 19, 14);
                    g.DrawLine(line, 9, 19, 16, 19);
                }

                using (var dotBrush = new SolidBrush(dot))
                using (var dotBorder = new Pen(Color.White, 2))
                {
                    g.FillEllipse(dotBrush, 16, 16, 14, 14);
                    g.DrawEllipse(dotBorder, 16, 16, 14, 14);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }

    internal sealed class PairDialog : Form
    {
        private readonly IAgentTransport _transport;
        private readonly string _version;
        private readonly bool _canUseQuickMode;
        private readonly PairingInfo _initialInfo;

        private bool _quickMode;
        private readonly Label _titleLabel;
        private readonly Label _messageLabel;
        private readonly Label _serverLabel;
        private readonly TextBox _serverBox;
        private readonly Label _codeLabel;
        private readonly TextBox _codeBox;
        private readonly CheckBox _autostartBox;
        private readonly Button _connectButton;
        private readonly Button _toggleModeButton;
        private readonly Button _cancelButton;

        public PairDialog(IAgentTransport transport, string version, PairingInfo initialInfo)
        {
            _transport = transport;
            _version = version;
            _initialInfo = initialInfo;
            _canUseQuickMode = initialInfo != null;
            _quickMode = _canUseQuickMode;

            Text = "LocalPrintSign - подключение";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 270);
            Font = new Font("Segoe UI", 9.5F);

            _titleLabel = new Label { Left = 18, Top = 16, Width = 404, Height = 26, Font = new Font("Segoe UI", 11F, FontStyle.Bold) };
            _messageLabel = new Label { Left = 18, Top = 46, Width = 404, Height = 44 };
            _serverLabel = new Label { Left = 18, Top = 96, Width = 404, Height = 20, Text = "Адрес сервера (например, example.com):" };
            _serverBox = new TextBox { Left = 18, Top = 118, Width = 404 };
            _codeLabel = new Label { Left = 18, Top = 148, Width = 404, Height = 20, Text = "Код привязки с экрана сайта (6 знаков или ключ):" };
            _codeBox = new TextBox { Left = 18, Top = 170, Width = 404 };
            _autostartBox = new CheckBox
            {
                Left = 18,
                Top = 202,
                Width = 404,
                Text = "Запускать вместе с Windows (автозапуск текущего пользователя)",
                Checked = true
            };

            _connectButton = new Button { Left = 18, Top = 232, Width = 128, Height = 28, Text = "Подключить" };
            _toggleModeButton = new Button { Left = 154, Top = 232, Width = 174, Height = 28, Text = "Ввести вручную" };
            _cancelButton = new Button { Left = 336, Top = 232, Width = 86, Height = 28, Text = "Отмена", DialogResult = DialogResult.Cancel };

            _connectButton.Click += OnConnectClick;
            _toggleModeButton.Click += (s, e) => SetMode(!_quickMode, string.Empty);

            Controls.AddRange(new Control[]
            {
                _titleLabel, _messageLabel,
                _serverLabel, _serverBox,
                _codeLabel, _codeBox,
                _autostartBox,
                _connectButton, _toggleModeButton, _cancelButton
            });

            AcceptButton = _connectButton;
            CancelButton = _cancelButton;

            if (_initialInfo != null)
            {
                _serverBox.Text = _initialInfo.Host;
            }

            SetMode(_quickMode, string.Empty);
        }

        public AgentConfig ResultConfig { get; private set; }
        public bool EnableAutostart { get { return _autostartBox.Checked; } }
        public bool ServerWantsSign { get; private set; }

        private void SetMode(bool quickMode, string warning)
        {
            _quickMode = quickMode && _canUseQuickMode;
            if (_quickMode)
            {
                _titleLabel.Text = "Подключить к " + _initialInfo.Host + "?";
                _messageLabel.Text = string.IsNullOrEmpty(warning)
                    ? "Ключ привязки взят из имени файла. Нажмите «Подключить», чтобы привязать этот компьютер к серверу."
                    : warning;
                _serverLabel.Visible = false;
                _serverBox.Visible = false;
                _codeLabel.Visible = false;
                _codeBox.Visible = false;
                _autostartBox.Top = 104;
                _connectButton.Top = 140;
                _toggleModeButton.Top = 140;
                _cancelButton.Top = 140;
                _toggleModeButton.Visible = true;
                _toggleModeButton.Text = "Другой сервер или код";
                ClientSize = new Size(440, 184);
            }
            else
            {
                _titleLabel.Text = "Привязка к серверу";
                _messageLabel.Text = string.IsNullOrEmpty(warning)
                    ? "Введите адрес вашего сервера (HTTPS) и одноразовый код привязки."
                    : warning;
                _serverLabel.Visible = true;
                _serverBox.Visible = true;
                _codeLabel.Visible = true;
                _codeBox.Visible = true;
                _autostartBox.Top = 202;
                _connectButton.Top = 232;
                _toggleModeButton.Top = 232;
                _cancelButton.Top = 232;
                _toggleModeButton.Visible = _canUseQuickMode;
                _toggleModeButton.Text = "Назад к файлу";
                ClientSize = new Size(440, 274);
            }
        }

        private void OnConnectClick(object sender, EventArgs e)
        {
            string url;
            string key;
            if (_quickMode)
            {
                url = _initialInfo.ServerUrl;
                key = _initialInfo.PairKey;
            }
            else
            {
                url = PairingParser.BuildServerUrl(_serverBox.Text);
                if (url == null)
                {
                    MessageBox.Show(this, "Некорректный адрес сервера. Для внешних адресов требуется HTTPS.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                key = PairingParser.NormalizeManualCode(_codeBox.Text);
                if (key == null)
                {
                    MessageBox.Show(this, "Введите корректный код привязки (не короче 6 символов).", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            _connectButton.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                var req = new PairRequest
                {
                    PairKey = key,
                    Computer = Environment.MachineName,
                    Version = _version,
                    Printers = WinRawPrinter.GetInstalledPrinters()
                };
                ApiResponse resp = _transport.PostJson(url, "/agent/pair", JsonCodec.Serialize(req), null, 20);
                if (resp.StatusCode == 403)
                {
                    SetMode(false, "Ключ привязки устарел или уже использован. Введите новый код с экрана сайта.");
                    return;
                }

                if (resp.StatusCode != 200)
                {
                    MessageBox.Show(this, "Сервер отклонил подключение (код " + resp.StatusCode + ").", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                var parsed = JsonCodec.Deserialize<PairResponse>(resp.Body);
                if (parsed == null || string.IsNullOrEmpty(parsed.Token))
                {
                    MessageBox.Show(this, "Сервер вернул некорректный ответ при привязке.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                ServerWantsSign = parsed.Sign;
                ResultConfig = new AgentConfig { Url = url, Token = parsed.Token };
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                string msg = _transport.LastCertificateFailed
                    ? "Сертификат сайта не прошёл проверку Windows."
                    : "Не удалось связаться с сервером: " + ex.Message;
                MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
                _connectButton.Enabled = true;
            }
        }
    }
}
