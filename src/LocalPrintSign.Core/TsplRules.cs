using System;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalPrintSign.Core
{
    public sealed class StatusDecision
    {
        public StatusDecision(bool isError, bool isBusy, string errorText, string reason, bool partial)
        {
            IsError = isError;
            IsBusy = isBusy;
            ErrorText = errorText;
            Reason = reason;
            Partial = partial;
        }

        public bool IsError { get; }
        public bool IsBusy { get; }
        public string ErrorText { get; }
        public string Reason { get; }
        public bool Partial { get; }
    }

    public sealed class PrintFailure
    {
        public PrintFailure(string errorText, string reason)
        {
            ErrorText = errorText;
            Reason = reason;
        }

        public string ErrorText { get; }
        public string Reason { get; }
    }

    public static class TsplRules
    {
        public const int BitCoverOpen = 0x01;
        public const int BitPaperJam = 0x02;
        public const int BitPaperOut = 0x04;
        public const int BitRibbonOut = 0x08;
        public const int BitPause = 0x10;
        public const int BitPrinting = 0x20;
        public const int BitOtherError = 0x80;

        public const int StatusBadMask = BitCoverOpen | BitPaperJam | BitPaperOut | BitOtherError;
        public const int StatusBusyMask = BitPause | BitPrinting;
        public const string PartialSuffix = " - часть этикеток могла выйти";

        private static readonly Regex PrintLine = new Regex(@"(?m)^PRINT \d", RegexOptions.Compiled);
        private static readonly Regex SpoolCode = new Regex(@"code=(\d+)", RegexOptions.Compiled);
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static int CountPrints(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return 1;
            }

            string text = Latin1.GetString(data);
            return Math.Max(1, PrintLine.Matches(text).Count);
        }

        public static StatusDecision DecodePrinterStatus(int code, int prints)
        {
            if ((code & StatusBadMask) != 0)
            {
                string text;
                string reason;
                // Крышка проверяется раньше бумаги: код 0x05 сначала требует закрыть крышку.
                if ((code & BitCoverOpen) != 0)
                {
                    text = "открыта крышка принтера";
                    reason = "cover_open";
                }
                else if ((code & BitPaperOut) != 0)
                {
                    text = "нет ленты этикеток - вставьте ленту";
                    reason = "paper_out";
                }
                else if ((code & BitPaperJam) != 0)
                {
                    text = "замялась лента этикеток";
                    reason = "paper_jam";
                }
                else
                {
                    text = string.Format("принтер сообщил об ошибке (код {0:X2})", code);
                    reason = "printer_error";
                }

                bool partial = prints > 1;
                if (partial)
                {
                    text += PartialSuffix;
                }

                return new StatusDecision(true, false, text, reason, partial);
            }

            bool busy = (code & StatusBusyMask) != 0;
            return new StatusDecision(false, busy, null, null, false);
        }

        public static PrintFailure MapPrintException(Exception ex)
        {
            string message = ex == null ? string.Empty : (ex.Message ?? string.Empty);
            if (message.IndexOf("code=1801", StringComparison.Ordinal) >= 0
                || message.IndexOf("code=1804", StringComparison.Ordinal) >= 0)
            {
                return new PrintFailure("принтер не найден", "printer_missing");
            }

            Match match = SpoolCode.Match(message);
            if (match.Success)
            {
                return new PrintFailure("принтер не принял задание (код " + match.Groups[1].Value + ")", "printer_refused");
            }

            return new PrintFailure("не удалось напечатать", "print_failed");
        }
    }
}
