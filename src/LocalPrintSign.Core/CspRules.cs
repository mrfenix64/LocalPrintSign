using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LocalPrintSign.Core
{
    public sealed class CertSelection
    {
        public CertSelection(string thumbprint, string reason)
        {
            Thumbprint = thumbprint;
            Reason = reason;
        }

        public string Thumbprint { get; }
        public string Reason { get; }
    }

    public static class CspRules
    {
        // Нижняя граница версии КриптоПро CSP 5.0 R2 (первая сборка R2 - 5.0.11635).
        public static readonly Version MinVersion = new Version(5, 0, 11635);
        public const int SignLimitSeconds = 20;
        public const int SignMinLeftSeconds = 2;
        public const int SignRetrySeconds = 5;
        public const int MaxProbeCertificates = 20;

        private static readonly Regex ThumbprintRegex = new Regex(@"^[0-9A-F]{40}$", RegexOptions.Compiled);
        private static readonly Regex Base64Regex = new Regex(@"^[A-Za-z0-9+/=]+$", RegexOptions.Compiled);
        private static readonly Regex ExpiresLine = new Regex(@"^\s*expires\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TypeLine = new Regex(@"^\s*license\s+type\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsThumbprint(string value)
        {
            return !string.IsNullOrEmpty(value) && ThumbprintRegex.IsMatch(value);
        }

        // Пустая или нечитаемая строка не считается устаревшей, чтобы не отказывать рабочему окружению.
        public static bool IsTooOld(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return false;
            }

            string cleaned = Regex.Replace(version, @"[^0-9.]", string.Empty);
            Version parsed;
            if (!Version.TryParse(cleaned, out parsed))
            {
                return false;
            }

            return parsed < MinVersion;
        }

        // Извлекаются только поля expires и license type (до 40 символов).
        // Серийный номер и остальные строки вывода cpconfig отбрасываются сразу.
        public static LicenseInfo ParseLicenseOutput(string stdout)
        {
            var info = new LicenseInfo();
            if (string.IsNullOrEmpty(stdout))
            {
                return info;
            }

            string[] lines = stdout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            foreach (string line in lines)
            {
                Match expires = ExpiresLine.Match(line);
                if (expires.Success)
                {
                    info.Expires = Truncate(expires.Groups[1].Value, 40);
                    continue;
                }

                Match type = TypeLine.Match(line);
                if (type.Success)
                {
                    info.Type = Truncate(type.Groups[1].Value, 40);
                }
            }

            return info;
        }

        public static CertSelection SelectCert(
            string inn,
            string thumbprint,
            IDictionary<string, string> pins,
            IEnumerable<CertificateInfo> certs,
            DateTime now)
        {
            string normalizedThumb = (thumbprint ?? string.Empty).Replace(" ", string.Empty).ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(inn) || !IsThumbprint(normalizedThumb))
            {
                return new CertSelection(null, "no_cert");
            }

            if (pins == null)
            {
                return new CertSelection(null, "no_cert");
            }

            string pinned;
            if (pins.TryGetValue(inn, out pinned) && !string.Equals(pinned, normalizedThumb, StringComparison.OrdinalIgnoreCase))
            {
                return new CertSelection(null, "no_cert");
            }

            CertificateInfo found = (certs ?? Enumerable.Empty<CertificateInfo>())
                .FirstOrDefault(c => c != null && string.Equals(c.Thumbprint, normalizedThumb, StringComparison.OrdinalIgnoreCase));
            if (found == null || !string.Equals(found.Inn, inn, StringComparison.Ordinal) || !found.HasKey)
            {
                return new CertSelection(null, "no_cert");
            }

            if (found.NotAfter <= now)
            {
                return new CertSelection(null, "cert_expired");
            }

            return new CertSelection(found.Thumbprint, null);
        }

        public static string NormalizePemSignature(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var joined = string.Concat(raw
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0 && line.IndexOf("-----", StringComparison.Ordinal) < 0));
            return Base64Regex.IsMatch(joined) ? joined : null;
        }

        public static ProbeCertPayload[] SortAndLimitProbeCerts(IEnumerable<CertificateInfo> certs, DateTime now)
        {
            return (certs ?? Enumerable.Empty<CertificateInfo>())
                .Where(c => c != null)
                .OrderByDescending(c => c.HasKey)
                .ThenByDescending(c => c.NotAfter > now)
                .ThenByDescending(c => c.NotAfter)
                .Take(MaxProbeCertificates)
                .Select(c => new ProbeCertPayload
                {
                    Thumbprint = c.Thumbprint,
                    Inn = c.Inn,
                    NotAfter = c.NotAfter.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    HasKey = c.HasKey
                })
                .ToArray();
        }

        private static string Truncate(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            string trimmed = text.Trim();
            return trimmed.Length > maxLength ? trimmed.Substring(0, maxLength) : trimmed;
        }
    }
}
