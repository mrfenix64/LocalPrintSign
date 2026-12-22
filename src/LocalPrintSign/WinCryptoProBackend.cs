using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using LocalPrintSign.Core;
using Microsoft.Win32;

namespace LocalPrintSign
{
    internal static class WinEnvDiagnostics
    {
        public const string CryptoProUrl = "https://www.cryptopro.ru/products/csp/downloads";
        public const string RutokenUrl = "https://www.rutoken.ru/support/download/windows/";
        public const string JaCartaUrl = "https://www.aladdin-rd.ru/support/downloads/jacarta_client/";

        private static readonly string[] UninstallRoots = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        public static string FindCspVersion()
        {
            return FindInstalledVersion(name =>
                name.StartsWith("КриптоПро CSP", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("CryptoPro CSP", StringComparison.OrdinalIgnoreCase));
        }

        public static DriverInfo FindRutokenDriver()
        {
            string ver = FindInstalledVersion(name =>
                name.IndexOf("Рутокен", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Rutoken", StringComparison.OrdinalIgnoreCase) >= 0);
            return new DriverInfo("Рутокен", ver != null, ver);
        }

        public static DriverInfo FindJaCartaDriver()
        {
            string ver = FindInstalledVersion(name =>
                name.IndexOf("JaCarta", StringComparison.OrdinalIgnoreCase) >= 0);
            return new DriverInfo("JaCarta", ver != null, ver);
        }

        public static EnvironmentSnapshot Collect(WinCryptoProBackend signBackend)
        {
            string cspVer = signBackend.GetCspVersion();
            var certs = signBackend.ReadCertificates();
            return new EnvironmentSnapshot
            {
                CspVersion = cspVer,
                CspVersionSupported = !string.IsNullOrEmpty(cspVer) && !CspRules.IsTooOld(cspVer),
                License = signBackend.ReadLicense(),
                Certificates = certs,
                Rutoken = FindRutokenDriver(),
                JaCarta = FindJaCartaDriver()
            };
        }

        public static void OpenInBrowser(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }

            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }

        private static string FindInstalledVersion(Func<string, bool> matches)
        {
            foreach (string rootPath in UninstallRoots)
            {
                try
                {
                    using (RegistryKey root = Registry.LocalMachine.OpenSubKey(rootPath))
                    {
                        if (root == null)
                        {
                            continue;
                        }

                        foreach (string subName in root.GetSubKeyNames())
                        {
                            using (RegistryKey item = root.OpenSubKey(subName))
                            {
                                if (item == null)
                                {
                                    continue;
                                }

                                var displayName = item.GetValue("DisplayName") as string;
                                if (string.IsNullOrEmpty(displayName) || !matches(displayName))
                                {
                                    continue;
                                }

                                var version = item.GetValue("DisplayVersion") as string;
                                if (string.IsNullOrWhiteSpace(version))
                                {
                                    return "установлен";
                                }

                                string trimmed = version.Trim();
                                return trimmed.Length > 40 ? trimmed.Substring(0, 40) : trimmed;
                            }
                        }
                    }
                }
                catch
                {
                    // Ошибки доступа к отдельному разделу реестра пропускаем.
                }
            }

            return null;
        }
    }

    internal sealed class WinCryptoProBackend : ISignBackend
    {
        private readonly string _dataDir;
        private readonly IAgentLogger _logger;
        private bool _cspVersionKnown;
        private string _cspVersion;

        public WinCryptoProBackend(string dataDir, IAgentLogger logger)
        {
            _dataDir = dataDir;
            _logger = logger;
        }

        public string GetCspVersion()
        {
            if (_cspVersionKnown)
            {
                return _cspVersion;
            }

            _cspVersionKnown = true;
            _cspVersion = WinEnvDiagnostics.FindCspVersion();
            return _cspVersion;
        }

        public void RefreshVersion()
        {
            _cspVersionKnown = false;
            GetCspVersion();
        }

        public LicenseInfo ReadLicense()
        {
            string exe = FindCspTool("cpconfig.exe");
            if (exe == null)
            {
                return new LicenseInfo();
            }

            try
            {
                ProcessRunResult run = RunProcess(exe, new[] { "-license", "-view" }, 10000);
                if (run.TimedOut)
                {
                    return new LicenseInfo();
                }

                return CspRules.ParseLicenseOutput(run.Output);
            }
            catch
            {
                return new LicenseInfo();
            }
        }

        public List<CertificateInfo> ReadCertificates()
        {
            var found = new List<CertificateInfo>();
            var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            try
            {
                store.Open(OpenFlags.ReadOnly);
                foreach (X509Certificate2 cert in store.Certificates)
                {
                    string inn = CertInnParser.FindInn(cert.SubjectName.RawData);
                    if (string.IsNullOrEmpty(inn))
                    {
                        continue;
                    }

                    bool hasKey = false;
                    try
                    {
                        hasKey = cert.HasPrivateKey;
                    }
                    catch
                    {
                        hasKey = false;
                    }

                    found.Add(new CertificateInfo(cert.Thumbprint, inn, cert.NotAfter, hasKey));
                }
            }
            catch (Exception ex)
            {
                _logger.Info("проба: хранилище сертификатов не прочитано (" + ex.GetType().Name + ")");
            }
            finally
            {
                store.Close();
            }

            return found;
        }

        public ProbePayload BuildProbe(DateTime now)
        {
            RefreshVersion();
            LicenseInfo license = ReadLicense();
            List<CertificateInfo> certs = ReadCertificates();
            return new ProbePayload
            {
                Csp = GetCspVersion() ?? string.Empty,
                LicenseType = license.Type,
                LicenseExpires = license.Expires,
                Certs = CspRules.SortAndLimitProbeCerts(certs, now)
            };
        }

        public SignBytesResult SignBytes(
            string inn,
            string thumbprint,
            string form,
            byte[] data,
            IDictionary<string, string> pins,
            DateTime deadlineUtc,
            DateTime nowLocal,
            DateTime nowUtc)
        {
            string csptest = FindCspTool("csptest.exe");
            if (csptest == null)
            {
                return new SignBytesResult { Ok = false, Reason = "no_csp", Detail = "КриптоПро CSP не найден" };
            }

            if (CspRules.IsTooOld(GetCspVersion()))
            {
                return new SignBytesResult { Ok = false, Reason = "no_csp", Detail = "версия КриптоПро ниже 5.0 R2" };
            }

            List<CertificateInfo> certs = ReadCertificates();
            CertSelection pick = CspRules.SelectCert(inn, thumbprint, pins, certs, nowLocal);
            if (pick.Reason != null)
            {
                return new SignBytesResult { Ok = false, Reason = pick.Reason };
            }

            if (!CspRules.IsThumbprint(pick.Thumbprint))
            {
                return new SignBytesResult { Ok = false, Reason = "no_cert", Detail = "отпечаток не опознан" };
            }

            Directory.CreateDirectory(_dataDir);
            string stem = Path.Combine(_dataDir, "sign-" + Guid.NewGuid().ToString("N"));
            string inFile = stem + ".in";
            string outFile = stem + ".out";
            try
            {
                File.WriteAllBytes(inFile, data);
                double left = (deadlineUtc - DateTime.UtcNow).TotalSeconds;
                if (left < CspRules.SignMinLeftSeconds)
                {
                    return new SignBytesResult { Ok = false, Reason = "too_late" };
                }

                int limitMs = (int)(Math.Min(CspRules.SignLimitSeconds, left - 0.5) * 1000);
                var args = new List<string>
                {
                    "-sfsign", "-sign",
                    "-in", inFile,
                    "-out", outFile,
                    "-my", pick.Thumbprint,
                    "-add", "-base64"
                };
                if (form == "detached")
                {
                    args.Add("-detached");
                }

                ProcessRunResult run = RunProcess(csptest, args.ToArray(), limitMs);
                if (run.TimedOut)
                {
                    return new SignBytesResult
                    {
                        Ok = false,
                        Reason = "pin_needed",
                        Detail = "csptest не ответил за " + (limitMs / 1000) + " с"
                    };
                }

                if (run.Output != null && run.Output.IndexOf("8010006e", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new SignBytesResult { Ok = false, Reason = "pin_needed", Detail = "ввод PIN отменён" };
                }

                if (run.ExitCode != 0 || !File.Exists(outFile))
                {
                    return new SignBytesResult
                    {
                        Ok = false,
                        Reason = "csp_failed",
                        Detail = "csptest, код выхода " + run.ExitCode
                    };
                }

                string rawOut = File.ReadAllText(outFile);
                string signature = CspRules.NormalizePemSignature(rawOut);
                if (signature == null)
                {
                    return new SignBytesResult { Ok = false, Reason = "csp_failed", Detail = "подпись не base64" };
                }

                return new SignBytesResult
                {
                    Ok = true,
                    Signature = signature,
                    Thumbprint = pick.Thumbprint
                };
            }
            finally
            {
                TryDelete(inFile);
                TryDelete(outFile);
            }
        }

        private static string FindCspTool(string fileName)
        {
            string[] bases = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (string baseDir in bases)
            {
                if (string.IsNullOrEmpty(baseDir))
                {
                    continue;
                }

                string path = Path.Combine(baseDir, "Crypto Pro", "CSP", fileName);
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return null;
        }

        private static ProcessRunResult RunProcess(string fileName, string[] args, int timeoutMs)
        {
            var joined = new List<string>(args.Length);
            foreach (string arg in args)
            {
                if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0)
                {
                    joined.Add("\"" + arg.Replace("\"", "\\\"") + "\"");
                }
                else
                {
                    joined.Add(arg);
                }
            }

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = string.Join(" ", joined.ToArray()),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };

            using (Process proc = Process.Start(psi))
            {
                Task<string> readTask = proc.StandardOutput.ReadToEndAsync();
                if (!proc.WaitForExit(timeoutMs))
                {
                    try
                    {
                        proc.Kill();
                    }
                    catch
                    {
                        // Процесс уже завершился.
                    }

                    proc.WaitForExit(2000);
                    return new ProcessRunResult { TimedOut = true, ExitCode = -1, Output = string.Empty };
                }

                string output = readTask.Wait(2000) ? readTask.Result : string.Empty;
                return new ProcessRunResult { TimedOut = false, ExitCode = proc.ExitCode, Output = output };
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Временный файл не удалось удалить сейчас.
            }
        }

        private sealed class ProcessRunResult
        {
            public bool TimedOut { get; set; }
            public int ExitCode { get; set; }
            public string Output { get; set; }
        }
    }
}
