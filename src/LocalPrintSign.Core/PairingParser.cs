using System;
using System.IO;
using System.Text.RegularExpressions;

namespace LocalPrintSign.Core
{
    public sealed class PairingInfo
    {
        public PairingInfo(string prefix, string host, string serverUrl, string pairKey)
        {
            Prefix = prefix;
            Host = host;
            ServerUrl = serverUrl;
            PairKey = pairKey;
        }

        public string Prefix { get; }
        public string Host { get; }
        public string ServerUrl { get; }
        public string PairKey { get; }
    }

    public static class PairingParser
    {
        private static readonly Regex CopySuffix = new Regex(@"\s*\(\d+\)$", RegexOptions.Compiled);
        private static readonly Regex SafeHost = new Regex(@"^[A-Za-z0-9.-]+(:[0-9]{1,5})?$", RegexOptions.Compiled);
        private static readonly Regex SafeCode = new Regex(@"^[A-Za-z0-9_.-]{6,128}$", RegexOptions.Compiled);
        private static readonly Regex CompactCode = new Regex(@"^[A-Za-z0-9]{6}$", RegexOptions.Compiled);
        private static readonly Regex SafePrefix = new Regex(@"^[A-Za-z0-9._-]+$", RegexOptions.Compiled);

        // Разбор имени файла вида "<Prefix>--<host>--<pair_key>.exe" с учётом суффикса " (1)".
        // Разделение выполняется на максимум 3 части, чтобы символ "--" внутри токена не обрезался.
        public static PairingInfo ParseExecutablePath(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return null;
            }

            int sep = exePath.LastIndexOfAny(new[] { '/', '\\' });
            string fileName = sep >= 0 ? exePath.Substring(sep + 1) : exePath;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrWhiteSpace(stem))
            {
                return null;
            }

            stem = CopySuffix.Replace(stem, string.Empty).Trim();
            string[] parts = stem.Split(new[] { "--" }, 3, StringSplitOptions.None);
            if (parts.Length != 3)
            {
                return null;
            }

            string prefix = parts[0].Trim();
            string host = parts[1].Trim();
            string key = NormalizeManualCode(parts[2]);
            if (string.IsNullOrEmpty(prefix) || !SafePrefix.IsMatch(prefix))
            {
                return null;
            }

            string url = BuildServerUrl(host);
            if (url == null || key == null)
            {
                return null;
            }

            return new PairingInfo(prefix, host, url, key);
        }

        public static string BuildServerUrl(string rawHostOrUrl)
        {
            if (string.IsNullOrWhiteSpace(rawHostOrUrl))
            {
                return null;
            }

            string value = rawHostOrUrl.Trim();
            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsControl(value[i]) || char.IsWhiteSpace(value[i]))
                {
                    return null;
                }
            }

            string scheme = null;
            string hostPart = value;
            if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                scheme = "https";
                hostPart = value.Substring("https://".Length);
            }
            else if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                scheme = "http";
                hostPart = value.Substring("http://".Length);
            }
            else if (value.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                return null;
            }

            if (hostPart.EndsWith("/", StringComparison.Ordinal))
            {
                hostPart = hostPart.Substring(0, hostPart.Length - 1);
            }

            if (hostPart.Length == 0 || hostPart.IndexOfAny(new[] { '@', '/', '\\', '?', '#' }) >= 0)
            {
                return null;
            }

            if (!SafeHost.IsMatch(hostPart))
            {
                return null;
            }

            string hostname = hostPart;
            int colon = hostPart.IndexOf(':');
            if (colon >= 0)
            {
                hostname = hostPart.Substring(0, colon);
                int port;
                if (!int.TryParse(hostPart.Substring(colon + 1), out port) || port < 1 || port > 65535)
                {
                    return null;
                }
            }

            if (hostname.Length == 0 || hostname.StartsWith(".", StringComparison.Ordinal) || hostname.EndsWith(".", StringComparison.Ordinal))
            {
                return null;
            }

            bool isLocal = IsLocalHost(hostname);
            if (scheme == null)
            {
                scheme = isLocal ? "http" : "https";
            }
            else if (scheme == "http" && !isLocal)
            {
                return null;
            }

            return scheme + "://" + hostPart.ToLowerInvariant();
        }

        public static string NormalizeManualCode(string rawCode)
        {
            if (string.IsNullOrWhiteSpace(rawCode))
            {
                return null;
            }

            string noSpaces = Regex.Replace(rawCode.Trim(), @"\s+", string.Empty);
            string withoutDashes = noSpaces.Replace("-", string.Empty);
            // Для короткого кода из 6 знаков допускаем разделители-дефисы (например "123-456").
            // У длинных ключей привязки дефис может быть частью случайной строки и сохраняется.
            if (CompactCode.IsMatch(withoutDashes) && noSpaces.IndexOf('_') < 0 && noSpaces.IndexOf('.') < 0)
            {
                return withoutDashes;
            }

            return SafeCode.IsMatch(noSpaces) ? noSpaces : null;
        }

        public static string ExtractHost(string url)
        {
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed))
            {
                return url ?? string.Empty;
            }

            return parsed.IsDefaultPort ? parsed.Host : parsed.Authority;
        }

        private static bool IsLocalHost(string hostname)
        {
            return string.Equals(hostname, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(hostname, "127.0.0.1", StringComparison.Ordinal);
        }
    }
}
