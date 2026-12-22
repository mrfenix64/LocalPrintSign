using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LocalPrintSign.Core;

namespace LocalPrintSign
{
    internal sealed class HttpAgentTransport : IAgentTransport
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object InitLock = new object();
        private static bool _tlsInitialized;

        [ThreadStatic]
        private static bool _certFailedOnThread;

        private readonly string _userAgent;

        public HttpAgentTransport(string version)
        {
            _userAgent = "LocalPrintSign/" + (version ?? "1.0.0");
            EnsureTlsConfigured();
        }

        public bool LastCertificateFailed
        {
            get { return _certFailedOnThread; }
        }

        private static void EnsureTlsConfigured()
        {
            lock (InitLock)
            {
                if (_tlsInitialized)
                {
                    return;
                }

                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                ServicePointManager.ServerCertificateValidationCallback = ValidateServerCertificate;
                _tlsInitialized = true;
            }
        }

        private static bool ValidateServerCertificate(
            object sender,
            X509Certificate cert,
            X509Chain chain,
            SslPolicyErrors errors)
        {
            bool ok = cert != null && errors == SslPolicyErrors.None;
            if (!ok)
            {
                _certFailedOnThread = true;
            }

            return ok;
        }

        public ApiResponse PostJson(string baseUrl, string path, string jsonBody, string bearerToken, int timeoutSeconds)
        {
            _certFailedOnThread = false;
            string url = (baseUrl ?? string.Empty).TrimEnd('/') + path;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = timeoutSeconds * 1000;
            req.ReadWriteTimeout = timeoutSeconds * 1000;
            req.Proxy = null;
            req.KeepAlive = false;
            req.UserAgent = _userAgent;
            if (!string.IsNullOrEmpty(bearerToken))
            {
                req.Headers.Add("Authorization", "Bearer " + bearerToken);
            }

            byte[] payload = Utf8NoBom.GetBytes(jsonBody ?? "{}");
            req.ContentLength = payload.Length;
            try
            {
                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(payload, 0, payload.Length);
                }

                HttpWebResponse resp;
                try
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }
                catch (WebException ex)
                {
                    if (ex.Status == WebExceptionStatus.TrustFailure)
                    {
                        _certFailedOnThread = true;
                    }

                    if (ex.Response is HttpWebResponse errResp)
                    {
                        resp = errResp;
                    }
                    else
                    {
                        throw;
                    }
                }

                using (resp)
                using (Stream respStream = resp.GetResponseStream())
                {
                    string body = string.Empty;
                    if (respStream != null)
                    {
                        using (var reader = new StreamReader(respStream, Utf8NoBom))
                        {
                            body = reader.ReadToEnd();
                        }
                    }

                    return new ApiResponse((int)resp.StatusCode, body);
                }
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    _certFailedOnThread = true;
                }

                throw;
            }
        }
    }
}
