using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalPrintSign.Core
{
    public interface IAgentTransport
    {
        bool LastCertificateFailed { get; }
        ApiResponse PostJson(string baseUrl, string path, string jsonBody, string bearerToken, int timeoutSeconds);
    }

    public sealed class PrintExecutionResult
    {
        public bool Ok { get; set; }
        public string ErrorText { get; set; }
        public string Reason { get; set; }
        public bool Partial { get; set; }
    }

    public interface IPrinterBackend
    {
        string[] GetPrinters();
        PrintExecutionResult Print(string jobId, string printerName, byte[] tsplData);
    }

    public sealed class SignBytesResult
    {
        public bool Ok { get; set; }
        public string Signature { get; set; }
        public string Thumbprint { get; set; }
        public string Reason { get; set; }
        public string Detail { get; set; }
    }

    public interface ISignBackend
    {
        string GetCspVersion();
        ProbePayload BuildProbe(DateTime now);
        SignBytesResult SignBytes(
            string inn,
            string thumbprint,
            string form,
            byte[] data,
            IDictionary<string, string> pins,
            DateTime deadlineUtc,
            DateTime nowLocal,
            DateTime nowUtc);
    }

    public enum ConnectionState
    {
        Stopped,
        Connecting,
        Online,
        Offline,
        CertError,
        Unpaired
    }

    public interface IStatusSink
    {
        void SetConnection(ConnectionState state, string detail);
        void SetLastPrint(string text);
        void SetSignActive(bool active);
        void SetLastSign(string text);
    }

    public sealed class NullStatusSink : IStatusSink
    {
        public void SetConnection(ConnectionState state, string detail) { }
        public void SetLastPrint(string text) { }
        public void SetSignActive(bool active) { }
        public void SetLastSign(string text) { }
    }

    public sealed class PrintWorker
    {
        private readonly IAgentTransport _transport;
        private readonly IPrinterBackend _printer;
        private readonly DoneStore _doneStore;
        private readonly IAgentLogger _logger;
        private readonly IStatusSink _status;
        private readonly Action _onSignEnabled;
        private readonly Func<DateTime> _utcNow;
        private readonly Action<int> _sleepMs;

        private string _lastError;

        public PrintWorker(
            IAgentTransport transport,
            IPrinterBackend printer,
            DoneStore doneStore,
            IAgentLogger logger,
            IStatusSink status,
            Action onSignEnabled,
            Func<DateTime> utcNow = null,
            Action<int> sleepMs = null)
        {
            _transport = transport;
            _printer = printer;
            _doneStore = doneStore;
            _logger = logger;
            _status = status ?? new NullStatusSink();
            _onSignEnabled = onSignEnabled;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _sleepMs = sleepMs ?? Thread.Sleep;
        }

        public bool Run(AgentConfig config, bool once, CancellationToken cancel)
        {
            string baseUrl = (config.Url ?? string.Empty).TrimEnd('/');
            string token = config.Token ?? string.Empty;
            int delaySeconds = 5;
            _status.SetConnection(ConnectionState.Connecting, "Подключение...");

            while (!cancel.IsCancellationRequested)
            {
                DateTime began = _utcNow();
                int pauseSeconds = 0;
                try
                {
                    var req = new PollRequest
                    {
                        Printers = _printer.GetPrinters() ?? new string[0],
                        Error = _lastError
                    };
                    ApiResponse resp = _transport.PostJson(baseUrl, "/agent/poll", JsonCodec.Serialize(req), token, 40);
                    if (resp.StatusCode == 401)
                    {
                        _logger.Info("отвязан на сайте");
                        _status.SetConnection(ConnectionState.Unpaired, "Отвязан на сайте");
                        return false;
                    }

                    if (resp.StatusCode != 200)
                    {
                        throw new InvalidOperationException("ответ сайта " + resp.StatusCode);
                    }

                    delaySeconds = 5;
                    _status.SetConnection(ConnectionState.Online, "На связи");

                    var payload = JsonCodec.Deserialize<PollResponse>(resp.Body);
                    if (payload != null && payload.Sign && _onSignEnabled != null)
                    {
                        _onSignEnabled();
                    }

                    if (payload != null && payload.Job != null && !string.IsNullOrEmpty(payload.Job.Id))
                    {
                        bool keepRunning = HandleJob(baseUrl, token, payload.Job);
                        if (!keepRunning)
                        {
                            return false;
                        }
                    }
                    else if ((_utcNow() - began).TotalSeconds < 2)
                    {
                        pauseSeconds = 1;
                    }
                }
                catch (Exception ex)
                {
                    if (_transport.LastCertificateFailed)
                    {
                        _logger.Info("сертификат сайта не прошёл проверку Windows, связь отклонена");
                        _status.SetConnection(ConnectionState.CertError, "Ошибка сертификата сайта");
                        pauseSeconds = 60;
                    }
                    else
                    {
                        _logger.Info("ошибка связи: " + ex.Message);
                        _status.SetConnection(ConnectionState.Offline, "Нет связи с сервером");
                        pauseSeconds = delaySeconds;
                        delaySeconds = Math.Min(60, delaySeconds * 2);
                    }
                }

                if (once)
                {
                    return true;
                }

                if (pauseSeconds > 0 && SleepInterruptible(pauseSeconds * 1000, cancel))
                {
                    return true;
                }
            }

            return true;
        }

        private bool HandleJob(string baseUrl, string token, PrintJobPayload job)
        {
            string id = job.Id;
            if (_doneStore.Contains(id))
            {
                _logger.Info("задание " + id + " уже печаталось, повтор пропущен");
                return SendResult(baseUrl, token, id, true, string.Empty, null, false);
            }

            bool ok;
            string errorText;
            string reason;
            bool partial;
            try
            {
                byte[] bytes = Convert.FromBase64String(job.Data ?? string.Empty);
                PrintExecutionResult res = _printer.Print(id, job.Printer, bytes);
                ok = res.Ok;
                errorText = res.Ok ? string.Empty : (res.ErrorText ?? "не удалось напечатать");
                reason = res.Ok ? null : res.Reason;
                partial = !res.Ok && res.Partial;
                if (ok)
                {
                    _logger.Info("задание " + id + " напечатано, " + bytes.Length + " байт");
                    _status.SetLastPrint("Напечатано: " + id);
                }
                else
                {
                    _logger.Info("задание " + id + " не напечатано: " + errorText);
                    _status.SetLastPrint("Ошибка: " + errorText);
                }
            }
            catch (Exception ex)
            {
                PrintFailure failure = TsplRules.MapPrintException(ex);
                ok = false;
                errorText = failure.ErrorText;
                reason = failure.Reason;
                partial = false;
                _logger.Info("задание " + id + " не напечатано: " + errorText);
                _status.SetLastPrint("Ошибка: " + errorText);
            }

            // Отмечаем до отправки итога: при обрыве связи задание не должно печататься повторно.
            _doneStore.Add(id);
            _lastError = errorText;
            return SendResult(baseUrl, token, id, ok, errorText, reason, partial);
        }

        private bool SendResult(
            string baseUrl,
            string token,
            string jobId,
            bool ok,
            string errorText,
            string reason,
            bool partial)
        {
            var req = new PrintResultRequest
            {
                JobId = jobId,
                Ok = ok,
                Error = errorText,
                Reason = reason,
                Partial = !string.IsNullOrEmpty(reason) && partial
            };
            string body = JsonCodec.Serialize(req);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    ApiResponse resp = _transport.PostJson(baseUrl, "/agent/result", body, token, 20);
                    if (resp.StatusCode == 401)
                    {
                        _logger.Info("отвязан на сайте");
                        _status.SetConnection(ConnectionState.Unpaired, "Отвязан на сайте");
                        return false;
                    }

                    if (resp.StatusCode != 200)
                    {
                        _logger.Info("результат задания " + jobId + " не принят, код " + resp.StatusCode);
                    }

                    return true;
                }
                catch
                {
                    _logger.Info("результат задания " + jobId + ": сеть недоступна (" + attempt + ")");
                    _sleepMs(2000 * attempt);
                }
            }

            return true;
        }

        private bool SleepInterruptible(int totalMs, CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested)
            {
                return true;
            }

            _sleepMs(totalMs);
            return cancel.IsCancellationRequested;
        }
    }

    public sealed class SignWorker
    {
        private static readonly Regex SafeJobId = new Regex(@"[^A-Za-z0-9_]", RegexOptions.Compiled);
        private static readonly Regex SafeKind = new Regex(@"[^a-z_]", RegexOptions.Compiled);

        private readonly IAgentTransport _transport;
        private readonly ISignBackend _sign;
        private readonly ConfigStore _configStore;
        private readonly IAgentLogger _logger;
        private readonly IStatusSink _status;
        private readonly string _version;
        private readonly Func<DateTime> _utcNow;
        private readonly Func<DateTime> _localNow;
        private readonly Action<int> _sleepMs;

        public SignWorker(
            IAgentTransport transport,
            ISignBackend sign,
            ConfigStore configStore,
            IAgentLogger logger,
            IStatusSink status,
            string version,
            Func<DateTime> utcNow = null,
            Func<DateTime> localNow = null,
            Action<int> sleepMs = null)
        {
            _transport = transport;
            _sign = sign;
            _configStore = configStore;
            _logger = logger;
            _status = status ?? new NullStatusSink();
            _version = version;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _localNow = localNow ?? (() => DateTime.Now);
            _sleepMs = sleepMs ?? Thread.Sleep;
        }

        public void Run(AgentConfig config, bool once, CancellationToken cancel)
        {
            string baseUrl = (config.Url ?? string.Empty).TrimEnd('/');
            string token = config.Token ?? string.Empty;
            int delaySeconds = 5;
            _status.SetSignActive(true);
            _logger.Info("подпись: запуск, версия " + _version);

            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    int pauseSeconds = 0;
                    try
                    {
                        var req = new SignPollRequest
                        {
                            Version = _version,
                            Csp = _sign.GetCspVersion()
                        };
                        ApiResponse resp = _transport.PostJson(baseUrl, "/agent/sign/poll", JsonCodec.Serialize(req), token, 40);
                        if (resp.StatusCode == 401 || resp.StatusCode == 404)
                        {
                            _logger.Info("подпись: опрос закрыт сайтом (" + resp.StatusCode + "), процесс завершён");
                            return;
                        }

                        if (resp.StatusCode != 200)
                        {
                            throw new InvalidOperationException("ответ сайта " + resp.StatusCode);
                        }

                        delaySeconds = 5;
                        var payload = JsonCodec.Deserialize<SignPollResponse>(resp.Body);
                        if (payload != null && payload.Job != null && !string.IsNullOrEmpty(payload.Job.Id))
                        {
                            HandleJob(baseUrl, token, payload.Job);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_transport.LastCertificateFailed)
                        {
                            _logger.Info("подпись: сертификат сайта не прошёл проверку Windows, связь отклонена");
                            pauseSeconds = 60;
                        }
                        else
                        {
                            _logger.Info("подпись: ошибка связи: " + ex.Message);
                            pauseSeconds = delaySeconds;
                            delaySeconds = Math.Min(60, delaySeconds * 2);
                        }
                    }

                    if (once)
                    {
                        return;
                    }

                    if (pauseSeconds > 0)
                    {
                        _sleepMs(pauseSeconds * 1000);
                    }
                }
            }
            finally
            {
                _status.SetSignActive(false);
            }
        }

        private void HandleJob(string baseUrl, string token, SignJobPayload job)
        {
            DateTime beganUtc = _utcNow();
            string cleanId = SafeJobId.Replace(job.Id ?? string.Empty, string.Empty);
            string cleanKind = SafeKind.Replace(job.Kind ?? string.Empty, string.Empty);
            if (cleanKind.Length > 20)
            {
                cleanKind = cleanKind.Substring(0, 20);
            }

            string rawThumb = (job.Thumbprint ?? string.Empty).Replace(" ", string.Empty).ToUpperInvariant();
            string shortThumb = rawThumb.Length >= 8 ? rawThumb.Substring(0, 8) : "-";
            DateTime deadlineUtc = beganUtc.AddSeconds(Math.Max(0, job.ExpiresIn));
            string tag = cleanId + " (" + cleanKind + ")";
            var body = new SignResultRequest { JobId = job.Id };
            string note;

            try
            {
                string cspVersion = _sign.GetCspVersion();
                if (cleanKind == "probe" && CspRules.IsTooOld(cspVersion))
                {
                    body.Ok = false;
                    body.Reason = "no_csp";
                    body.Detail = "версия КриптоПро ниже 5.0 R2";
                    note = "проба: версия КриптоПро ниже 5.0 R2";
                }
                else if (cleanKind == "probe")
                {
                    body.Ok = true;
                    body.Probe = _sign.BuildProbe(_localNow());
                    int count = body.Probe != null && body.Probe.Certs != null ? body.Probe.Certs.Length : 0;
                    note = "проба, сертификатов " + count;
                }
                else if (job.ExpiresIn < CspRules.SignMinLeftSeconds)
                {
                    body.Ok = false;
                    body.Reason = "too_late";
                    note = "отказ too_late";
                }
                else if (job.Form != "attached" && job.Form != "detached")
                {
                    body.Ok = false;
                    body.Reason = "csp_failed";
                    body.Detail = "неизвестная форма подписи";
                    note = "отказ csp_failed, отпечаток " + shortThumb;
                }
                else if (CspRules.IsTooOld(cspVersion))
                {
                    body.Ok = false;
                    body.Reason = "no_csp";
                    body.Detail = "версия КриптоПро ниже 5.0 R2";
                    note = "отказ no_csp, отпечаток " + shortThumb;
                }
                else
                {
                    byte[] data = null;
                    bool dataValid = true;
                    try
                    {
                        data = Convert.FromBase64String(job.Data ?? string.Empty);
                    }
                    catch
                    {
                        dataValid = false;
                    }

                    if (!dataValid)
                    {
                        body.Ok = false;
                        body.Reason = "csp_failed";
                        body.Detail = "данные задания не base64";
                        note = "отказ csp_failed, отпечаток " + shortThumb;
                    }
                    else
                    {
                        var pins = _configStore.ReadPins();
                        SignBytesResult res = _sign.SignBytes(
                            job.Inn,
                            rawThumb,
                            job.Form,
                            data,
                            pins,
                            deadlineUtc,
                            _localNow(),
                            _utcNow());
                        if (res.Ok)
                        {
                            body.Ok = true;
                            body.Signature = res.Signature;
                            body.Thumbprint = res.Thumbprint;
                            string resShort = !string.IsNullOrEmpty(res.Thumbprint) && res.Thumbprint.Length >= 8
                                ? res.Thumbprint.Substring(0, 8)
                                : shortThumb;
                            note = "подписано, отпечаток " + resShort;
                            if (_configStore.AddPin(job.Inn, res.Thumbprint))
                            {
                                note += ", закреплён";
                            }
                        }
                        else
                        {
                            body.Ok = false;
                            body.Reason = res.Reason ?? "csp_failed";
                            body.Detail = res.Detail;
                            note = "отказ " + body.Reason + ", отпечаток " + shortThumb;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                body = new SignResultRequest
                {
                    JobId = job.Id,
                    Ok = false,
                    Reason = "csp_failed",
                    Detail = "сбой помощника подписи"
                };
                note = "сбой " + ex.GetType().Name + ", отпечаток " + shortThumb;
            }

            int code = SendSignResult(baseUrl, token, body, tag, deadlineUtc);
            _logger.Info("подпись " + tag + ": " + note + ", ответ сайта " + code);
            _status.SetLastSign(cleanKind + ": " + (body.Ok ? "готово" : body.Reason));
        }

        private int SendSignResult(string baseUrl, string token, SignResultRequest body, string tag, DateTime deadlineUtc)
        {
            string json = JsonCodec.Serialize(body);
            int attempt = 0;
            while (true)
            {
                attempt++;
                double left = (deadlineUtc - _utcNow()).TotalSeconds;
                if (left < 1)
                {
                    _logger.Info("подпись " + tag + ": итог не доставлен до срока");
                    return 0;
                }

                try
                {
                    int timeout = (int)Math.Max(3, Math.Min(20, left));
                    ApiResponse resp = _transport.PostJson(baseUrl, "/agent/sign/result", json, token, timeout);
                    if (resp.StatusCode != 200)
                    {
                        _logger.Info("подпись " + tag + ": итог не принят, код " + resp.StatusCode);
                    }

                    // 200, 400, 401, 404, 409 и 422 не повторяем; повторяем только сбои 5xx и сети.
                    if (resp.StatusCode >= 500)
                    {
                        throw new InvalidOperationException("ответ сайта " + resp.StatusCode);
                    }

                    return resp.StatusCode;
                }
                catch
                {
                    _logger.Info("подпись " + tag + ": сеть недоступна (" + attempt + ")");
                    _sleepMs(CspRules.SignRetrySeconds * 1000);
                }
            }
        }
    }
}
