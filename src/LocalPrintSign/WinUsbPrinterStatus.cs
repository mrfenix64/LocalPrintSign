using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LocalPrintSign.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LocalPrintSign
{
    // Чтение состояния принтера TSPL ESC ! ? (1B 21 3F) напрямую из USB-устройства.
    internal static class WinUsbPrinterStatus
    {
        private const string UsbPrintClass = "{28d78fad-5a12-11d1-ae5b-0000f803a8c2}";
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint ShareRead = 1;
        private const uint ShareWrite = 2;
        private const uint OpenExisting = 3;
        private const uint FileFlagOverlapped = 0x40000000;
        private const int StatusPollMs = 500;
        private const int WatchAfterSpoolSeconds = 45;

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(
            string name,
            uint access,
            uint share,
            IntPtr security,
            uint mode,
            uint flags,
            IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);

        public static string FindDevicePath(string port)
        {
            if (string.IsNullOrEmpty(port))
            {
                return null;
            }

            string fallback = null;
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceClasses\" + UsbPrintClass))
            {
                if (root == null)
                {
                    return null;
                }

                foreach (string iface in root.GetSubKeyNames())
                {
                    if (!iface.StartsWith("##?#", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    using (RegistryKey prm = root.OpenSubKey(iface + @"\#\Device Parameters"))
                    {
                        if (prm == null)
                        {
                            continue;
                        }

                        var baseName = prm.GetValue("Base Name") as string;
                        object numberObj = prm.GetValue("Port Number");
                        if (baseName == null || !(numberObj is int))
                        {
                            continue;
                        }

                        string portName = baseName + ((int)numberObj).ToString("D3");
                        if (!string.Equals(portName, port, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    string path = @"\\?\" + iface.Substring(4);
                    using (RegistryKey ctl = root.OpenSubKey(iface + @"\#\Control"))
                    {
                        object linked = ctl == null ? null : ctl.GetValue("Linked");
                        if (linked is int && (int)linked == 1)
                        {
                            return path;
                        }
                    }

                    if (fallback == null)
                    {
                        fallback = path;
                    }
                }
            }

            return fallback;
        }

        public static int QueryStatusByte(string devicePath, int timeoutMs, out string error)
        {
            error = string.Empty;
            SafeFileHandle handle = CreateFile(
                devicePath,
                GenericRead | GenericWrite,
                ShareRead | ShareWrite,
                IntPtr.Zero,
                OpenExisting,
                FileFlagOverlapped,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                error = "CreateFile code=" + Marshal.GetLastWin32Error();
                handle.Dispose();
                return -1;
            }

            FileStream stream = null;
            try
            {
                stream = new FileStream(handle, FileAccess.ReadWrite, 1, true);
                Task writeTask = stream.WriteAsync(new byte[] { 0x1B, 0x21, 0x3F }, 0, 3);
                if (!writeTask.Wait(timeoutMs))
                {
                    error = "запрос не ушёл за " + timeoutMs + " мс";
                    return -1;
                }

                byte[] buf = new byte[1];
                Task<int> readTask = stream.ReadAsync(buf, 0, 1);
                if (!readTask.Wait(timeoutMs))
                {
                    error = "нет ответа за " + timeoutMs + " мс";
                    return -1;
                }

                if (readTask.Result != 1)
                {
                    error = "пустой ответ";
                    return -1;
                }

                return buf[0];
            }
            catch (Exception ex)
            {
                error = ex.GetBaseException().Message;
                return -1;
            }
            finally
            {
                if (!handle.IsClosed)
                {
                    CancelIoEx(handle, IntPtr.Zero);
                }

                if (stream != null)
                {
                    stream.Dispose();
                }
                else
                {
                    handle.Dispose();
                }
            }
        }

        public static StatusDecision WatchPrinter(string jobId, string printerName, byte[] data, IAgentLogger logger)
        {
            int prints = TsplRules.CountPrints(data);
            int limitSeconds = Math.Min(100, 15 + 3 * prints);
            DateTime untilUtc = DateTime.UtcNow.AddSeconds(limitSeconds);
            string port = WinRawPrinter.GetPortName(printerName);
            string devicePath = FindDevicePath(port);
            if (devicePath == null)
            {
                logger.Info("задание " + jobId + ": состояние принтера не читается: нет USB-устройства для порта '" + port + "'");
                return null;
            }

            string spoolErr = WinRawPrinter.WaitForEmptySpooler(printerName, untilUtc);
            if (spoolErr != null)
            {
                logger.Info("задание " + jobId + ": состояние принтера не читается: " + spoolErr);
                return null;
            }

            DateTime afterSpool = DateTime.UtcNow.AddSeconds(WatchAfterSpoolSeconds);
            if (afterSpool < untilUtc)
            {
                untilUtc = afterSpool;
            }

            int idleCount = 0;
            while (true)
            {
                string queryErr;
                int code = QueryStatusByte(devicePath, 2000, out queryErr);
                if (code < 0)
                {
                    logger.Info("задание " + jobId + ": состояние принтера не читается: " + queryErr);
                    return null;
                }

                StatusDecision decision = TsplRules.DecodePrinterStatus(code, prints);
                if (decision.IsError)
                {
                    logger.Info(string.Format("задание {0}: принтер ответил {1:X2}", jobId, code));
                    return decision;
                }

                if (decision.IsBusy)
                {
                    idleCount = 0;
                }
                else
                {
                    idleCount++;
                    if (idleCount >= 2)
                    {
                        return null;
                    }
                }

                if (DateTime.UtcNow >= untilUtc)
                {
                    logger.Info(string.Format("задание {0}: принтер ещё печатает ({1:X2}), слежка кончилась - считаем напечатанным", jobId, code));
                    return null;
                }

                Thread.Sleep(StatusPollMs);
            }
        }
    }
}
