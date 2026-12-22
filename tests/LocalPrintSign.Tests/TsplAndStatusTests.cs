using System;
using System.Collections.Generic;
using System.Text;
using LocalPrintSign.Core;
using Xunit;

namespace LocalPrintSign.Tests
{
    public sealed class TsplAndStatusTests
    {
        [Fact]
        public void CountPrints_CountsPrintLinesWithMinimumOne()
        {
            Assert.Equal(1, TsplRules.CountPrints(new byte[0]));
            byte[] two = Encoding.ASCII.GetBytes("SIZE 58 mm,40 mm\nPRINT 1,1\nCLS\nPRINT 2,1\n");
            Assert.Equal(2, TsplRules.CountPrints(two));
        }

        [Theory]
        [InlineData(0x01, 1, "cover_open", "открыта крышка принтера", false)]
        [InlineData(0x05, 1, "cover_open", "открыта крышка принтера", false)]
        [InlineData(0x04, 1, "paper_out", "нет ленты этикеток - вставьте ленту", false)]
        [InlineData(0x04, 3, "paper_out", "нет ленты этикеток - вставьте ленту - часть этикеток могла выйти", true)]
        [InlineData(0x02, 1, "paper_jam", "замялась лента этикеток", false)]
        [InlineData(0x80, 1, "printer_error", "принтер сообщил об ошибке (код 80)", false)]
        public void DecodePrinterStatus_MatchesProtocolReasons(int code, int prints, string expectedReason, string expectedText, bool expectedPartial)
        {
            StatusDecision decision = TsplRules.DecodePrinterStatus(code, prints);

            Assert.True(decision.IsError);
            Assert.False(decision.IsBusy);
            Assert.Equal(expectedReason, decision.Reason);
            Assert.Equal(expectedText, decision.ErrorText);
            Assert.Equal(expectedPartial, decision.Partial);
        }

        [Theory]
        [InlineData(0x00, false)]
        [InlineData(0x08, false)]
        [InlineData(0x40, false)]
        [InlineData(0x10, true)]
        [InlineData(0x20, true)]
        public void DecodePrinterStatus_HandlesIdleRibbonAndBusyBits(int code, bool expectedBusy)
        {
            StatusDecision decision = TsplRules.DecodePrinterStatus(code, 1);
            Assert.False(decision.IsError);
            Assert.Equal(expectedBusy, decision.IsBusy);
        }

        [Fact]
        public void MapPrintException_CoversAllWireReasons()
        {
            var seen = new HashSet<string>();
            seen.Add(TsplRules.MapPrintException(new InvalidOperationException("OpenPrinter code=1801")).Reason);
            seen.Add(TsplRules.MapPrintException(new InvalidOperationException("StartDocPrinter code=5")).Reason);
            seen.Add(TsplRules.MapPrintException(new InvalidOperationException("boom")).Reason);
            seen.Add(TsplRules.DecodePrinterStatus(0x01, 1).Reason);
            seen.Add(TsplRules.DecodePrinterStatus(0x04, 1).Reason);
            seen.Add(TsplRules.DecodePrinterStatus(0x02, 1).Reason);
            seen.Add(TsplRules.DecodePrinterStatus(0x80, 1).Reason);

            Assert.Equal(new HashSet<string>
            {
                "printer_missing",
                "printer_refused",
                "cover_open",
                "paper_out",
                "paper_jam",
                "printer_error",
                "print_failed"
            }, seen);

            Assert.Equal("printer_missing", TsplRules.MapPrintException(new InvalidOperationException("OpenPrinter code=1804")).Reason);
        }
    }
}
