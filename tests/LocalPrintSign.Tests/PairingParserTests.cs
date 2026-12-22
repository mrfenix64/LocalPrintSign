using LocalPrintSign.Core;
using Xunit;

namespace LocalPrintSign.Tests
{
    public sealed class PairingParserTests
    {
        [Fact]
        public void ParseExecutablePath_PreservesDoubleDashInsideToken()
        {
            PairingInfo info = PairingParser.ParseExecutablePath(
                @"C:\Users\Worker\Downloads\LocalPrintSign--printer.example.ru--t.shop.abc--def.exe");

            Assert.NotNull(info);
            Assert.Equal("LocalPrintSign", info.Prefix);
            Assert.Equal("printer.example.ru", info.Host);
            Assert.Equal("https://printer.example.ru", info.ServerUrl);
            Assert.Equal("t.shop.abc--def", info.PairKey);
        }

        [Theory]
        [InlineData(@"C:\Downloads\LocalPrintSign--app.example.ru--ABCDEF1234 (1).exe", "app.example.ru", "ABCDEF1234")]
        [InlineData(@"/tmp/LocalPrintSign--app.example.ru--ABCDEF1234 (2).exe", "app.example.ru", "ABCDEF1234")]
        [InlineData(@"LocalPrintSign--127.0.0.1:8080--key_123456.exe", "127.0.0.1:8080", "key_123456")]
        public void ParseExecutablePath_StripsDuplicateDownloadSuffix(string path, string expectedHost, string expectedKey)
        {
            PairingInfo info = PairingParser.ParseExecutablePath(path);

            Assert.NotNull(info);
            Assert.Equal(expectedHost, info.Host);
            Assert.Equal(expectedKey, info.PairKey);
        }

        [Fact]
        public void ParseExecutablePath_ReturnsNullForPlainExecutable()
        {
            Assert.Null(PairingParser.ParseExecutablePath(@"C:\Program Files\LocalPrintSign.exe"));
            Assert.Null(PairingParser.ParseExecutablePath(@"LocalPrintSign--bad host--123456.exe"));
            Assert.Null(PairingParser.ParseExecutablePath(@"LocalPrintSign--app.example.ru--12.exe"));
        }

        [Theory]
        [InlineData("app.example.ru", "https://app.example.ru")]
        [InlineData("https://app.example.ru/", "https://app.example.ru")]
        [InlineData("localhost:8000", "http://localhost:8000")]
        [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080")]
        [InlineData("https://127.0.0.1:8443", "https://127.0.0.1:8443")]
        public void BuildServerUrl_AcceptsValidHosts(string raw, string expected)
        {
            Assert.Equal(expected, PairingParser.BuildServerUrl(raw));
        }

        [Theory]
        [InlineData("http://app.example.ru")]
        [InlineData("https://user@app.example.ru")]
        [InlineData("https://app.example.ru/path")]
        [InlineData("https://app.example.ru?a=1")]
        [InlineData("ftp://app.example.ru")]
        [InlineData("app.example.ru:99999")]
        [InlineData(".example.ru")]
        [InlineData("")]
        public void BuildServerUrl_RejectsUnsafeOrHttpExternalHosts(string raw)
        {
            Assert.Null(PairingParser.BuildServerUrl(raw));
        }

        [Theory]
        [InlineData("123 456", "123456")]
        [InlineData("123-456", "123456")]
        [InlineData(" AB - 12 CD ", "AB12CD")]
        [InlineData("t.shop.ab-cd_ef123", "t.shop.ab-cd_ef123")]
        public void NormalizeManualCode_HandlesCompactCodesAndLongTokens(string raw, string expected)
        {
            Assert.Equal(expected, PairingParser.NormalizeManualCode(raw));
        }

        [Theory]
        [InlineData("12345")]
        [InlineData("abc def$")]
        [InlineData("bad/key")]
        [InlineData("")]
        public void NormalizeManualCode_RejectsInvalidValues(string raw)
        {
            Assert.Null(PairingParser.NormalizeManualCode(raw));
        }
    }
}
