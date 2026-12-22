using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.IO;
using System.Runtime.InteropServices;
using LocalPrintSign.Core;

namespace LocalPrintSign
{
    internal static class WinRawPrinter
    {
        private const uint JobStatusPrinted = 0x00000080;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private sealed class DocInfo
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string pDocName;
            [MarshalAs(UnmanagedType.LPWStr)] public string pOutputFile;
            [MarshalAs(UnmanagedType.LPWStr)] public string pDataType;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PrinterInfo2
        {
            public IntPtr pServerName;
            public IntPtr pPrinterName;
            public IntPtr pShareName;
            public IntPtr pPortName;
            public IntPtr pDriverName;
            public IntPtr pComment;
            public IntPtr pLocation;
            public IntPtr pDevMode;
            public IntPtr pSepFile;
            public IntPtr pPrintProcessor;
            public IntPtr pDatatype;
            public IntPtr pParameters;
            public IntPtr pSecurityDescriptor;
            public uint Attributes;
            public uint Priority;
            public uint DefaultPriority;
            public uint StartTime;
            public uint UntilTime;
            public uint Status;
            public uint cJobs;
            public uint AveragePPM;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemTime
        {
            public ushort Year;
            public ushort Month;
            public ushort DayOfWeek;
            public ushort Day;
            public ushort Hour;
            public ushort Minute;
            public ushort Second;
            public ushort Milliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct JobInfo1
        {
            public uint JobId;
            public IntPtr pPrinterName;
            public IntPtr pMachineName;
            public IntPtr pUserName;
            public IntPtr pDocument;
            public IntPtr pDatatype;
            public IntPtr pStatus;
            public uint Status;
            public uint Priority;
            public uint Position;
            public uint TotalPages;
            public uint PagesPrinted;
            public SystemTime Submitted;
        }

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr handle);

        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int StartDocPrinter(IntPtr handle, int level, [In, MarshalAs(UnmanagedType.LPStruct)] DocInfo docInfo);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool EndDocPrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool StartPagePrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool EndPagePrinter(IntPtr handle);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool WritePrinter(IntPtr handle, IntPtr buffer, int count, out int written);

        [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetPrinter(IntPtr handle, uint level, IntPtr buffer, uint bufSize, out uint needed);

        [DllImport("winspool.drv", EntryPoint = "EnumJobsW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool EnumJobs(IntPtr handle, uint firstJob, uint noJobs, uint level, IntPtr buffer, uint bufSize, out uint needed, out uint returned);

        public static string[] GetInstalledPrinters()
        {
            var names = new List<string>();
            try
            {
                foreach (string printer in PrinterSettings.InstalledPrinters)
                {
                    if (!string.IsNullOrEmpty(printer))
                    {
                        names.Add(printer);
                    }
                }
            }
            catch
            {
                // Возвращаем пустой список, если спулер временно недоступен.
            }

            return names.ToArray();
        }

        public static void SendRaw(string printerName, byte[] data, string docName)
        {
            if (string.IsNullOrEmpty(printerName))
            {
                throw new InvalidOperationException("printer code=1801");
            }

            IntPtr handle;
            if (!OpenPrinter(printerName, out handle, IntPtr.Zero))
            {
                throw Fail("OpenPrinter");
            }

            IntPtr buf = IntPtr.Zero;
            bool docStarted = false;
            bool pageStarted = false;
            try
            {
                var docInfo = new DocInfo
                {
                    pDocName = docName,
                    pOutputFile = null,
                    pDataType = "RAW"
                };
                if (StartDocPrinter(handle, 1, docInfo) == 0)
                {
                    throw Fail("StartDocPrinter");
                }

                docStarted = true;
                if (!StartPagePrinter(handle))
                {
                    throw Fail("StartPagePrinter");
                }

                pageStarted = true;
                buf = Marshal.AllocCoTaskMem(data.Length);
                Marshal.Copy(data, 0, buf, data.Length);
                int written;
                if (!WritePrinter(handle, buf, data.Length, out written))
                {
                    throw Fail("WritePrinter");
                }

                if (written != data.Length)
                {
                    throw new InvalidOperationException("WritePrinter short code=0");
                }
            }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(buf);
                }

                if (pageStarted)
                {
                    EndPagePrinter(handle);
                }

                if (docStarted)
                {
                    EndDocPrinter(handle);
                }

                ClosePrinter(handle);
            }
        }

        public static string GetPortName(string printerName)
        {
            if (string.IsNullOrEmpty(printerName))
            {
                return null;
            }

            IntPtr handle;
            if (!OpenPrinter(printerName, out handle, IntPtr.Zero))
            {
                return null;
            }

            IntPtr buf = IntPtr.Zero;
            try
            {
                uint needed;
                GetPrinter(handle, 2, IntPtr.Zero, 0, out needed);
                if (needed == 0)
                {
                    return null;
                }

                buf = Marshal.AllocHGlobal((int)needed);
                if (!GetPrinter(handle, 2, buf, needed, out needed))
                {
                    return null;
                }

                var info = (PrinterInfo2)Marshal.PtrToStructure(buf, typeof(PrinterInfo2));
                return info.pPortName == IntPtr.Zero ? null : Marshal.PtrToStringUni(info.pPortName);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(buf);
                }

                ClosePrinter(handle);
            }
        }

        // Возвращает null, когда в очереди не осталось заданий, кроме уже напечатанных (Printed).
        public static string WaitForEmptySpooler(string printerName, DateTime untilUtc)
        {
            while (DateTime.UtcNow < untilUtc)
            {
                int pending;
                string err;
                if (!TryCountPendingJobs(printerName, out pending, out err))
                {
                    return "очередь спулера не читается: " + err;
                }

                if (pending == 0)
                {
                    return null;
                }

                System.Threading.Thread.Sleep(300);
            }

            return "очередь спулера не опустела вовремя";
        }

        private static bool TryCountPendingJobs(string printerName, out int pending, out string error)
        {
            pending = 0;
            error = null;
            IntPtr handle;
            if (!OpenPrinter(printerName, out handle, IntPtr.Zero))
            {
                error = "OpenPrinter code=" + Marshal.GetLastWin32Error();
                return false;
            }

            IntPtr buf = IntPtr.Zero;
            try
            {
                uint needed;
                uint returned;
                bool firstOk = EnumJobs(handle, 0, 128, 1, IntPtr.Zero, 0, out needed, out returned);
                if (firstOk && needed == 0)
                {
                    return true;
                }

                if (!firstOk)
                {
                    int last = Marshal.GetLastWin32Error();
                    if (last != 122 || needed == 0)
                    {
                        error = "EnumJobs code=" + last;
                        return false;
                    }
                }

                buf = Marshal.AllocHGlobal((int)needed);
                if (!EnumJobs(handle, 0, 128, 1, buf, needed, out needed, out returned))
                {
                    error = "EnumJobs code=" + Marshal.GetLastWin32Error();
                    return false;
                }

                int size = Marshal.SizeOf(typeof(JobInfo1));
                for (int i = 0; i < returned; i++)
                {
                    IntPtr ptr = IntPtr.Add(buf, i * size);
                    var job = (JobInfo1)Marshal.PtrToStructure(ptr, typeof(JobInfo1));
                    if ((job.Status & JobStatusPrinted) == 0)
                    {
                        pending++;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(buf);
                }

                ClosePrinter(handle);
            }
        }

        private static InvalidOperationException Fail(string step)
        {
            int code = Marshal.GetLastWin32Error();
            return new InvalidOperationException(step + " code=" + code);
        }
    }

    internal sealed class WinPrinterBackend : IPrinterBackend
    {
        private readonly string _dryRunDir;
        private readonly IAgentLogger _logger;

        public WinPrinterBackend(string dryRunDir, IAgentLogger logger)
        {
            _dryRunDir = dryRunDir;
            _logger = logger;
        }

        public string[] GetPrinters()
        {
            return WinRawPrinter.GetInstalledPrinters();
        }

        public PrintExecutionResult Print(string jobId, string printerName, byte[] tsplData)
        {
            if (!string.IsNullOrEmpty(_dryRunDir))
            {
                Directory.CreateDirectory(_dryRunDir);
                File.WriteAllBytes(Path.Combine(_dryRunDir, jobId + ".tspl"), tsplData);
                return new PrintExecutionResult { Ok = true };
            }

            WinRawPrinter.SendRaw(printerName, tsplData, "LocalPrintSign " + jobId);
            StatusDecision issue = null;
            try
            {
                issue = WinUsbPrinterStatus.WatchPrinter(jobId, printerName, tsplData, _logger);
            }
            catch (Exception ex)
            {
                _logger.Info("задание " + jobId + ": состояние принтера не читается: " + ex.Message);
            }

            if (issue != null && issue.IsError)
            {
                return new PrintExecutionResult
                {
                    Ok = false,
                    ErrorText = issue.ErrorText,
                    Reason = issue.Reason,
                    Partial = issue.Partial
                };
            }

            return new PrintExecutionResult { Ok = true };
        }
    }
}
