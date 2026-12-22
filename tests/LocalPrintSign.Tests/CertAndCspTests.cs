using System;
using System.Collections.Generic;
using System.Text;
using LocalPrintSign.Core;
using Xunit;

namespace LocalPrintSign.Tests
{
    public sealed class CertAndCspTests
    {
        private static readonly byte[] OidIp = new byte[] { 0x2A, 0x85, 0x03, 0x03, 0x81, 0x03, 0x01, 0x01 };
        private static readonly byte[] OidOrg = new byte[] { 0x2A, 0x85, 0x03, 0x64, 0x04 };

        private static byte[] WrapTlv(byte tag, byte[] content)
        {
            var result = new byte[content.Length + 2];
            result[0] = tag;
            result[1] = (byte)content.Length;
            Buffer.BlockCopy(content, 0, result, 2, content.Length);
            return result;
        }

        private static byte[] BuildSubjectWithOid(byte[] oid, string asciiValue)
        {
            byte[] oidTlv = WrapTlv(0x06, oid);
            byte[] valTlv = WrapTlv(0x12, Encoding.ASCII.GetBytes(asciiValue));
            byte[] pair = new byte[oidTlv.Length + valTlv.Length];
            Buffer.BlockCopy(oidTlv, 0, pair, 0, oidTlv.Length);
            Buffer.BlockCopy(valTlv, 0, pair, oidTlv.Length, valTlv.Length);
            byte[] seq = WrapTlv(0x30, pair);
            byte[] set = WrapTlv(0x31, seq);
            return WrapTlv(0x30, set);
        }

        [Fact]
        public void CertInnParser_ExtractsIpOrgAndStripsLeadingZeros()
        {
            Assert.Equal("123456789012", CertInnParser.FindInn(BuildSubjectWithOid(OidIp, "123456789012")));
            Assert.Equal("1234567890", CertInnParser.FindInn(BuildSubjectWithOid(OidIp, "001234567890")));
            Assert.Equal("7707083893", CertInnParser.FindInn(BuildSubjectWithOid(OidOrg, "7707083893")));
            Assert.Equal(string.Empty, CertInnParser.FindInn(BuildSubjectWithOid(OidIp, "12345")));
            Assert.Equal(string.Empty, CertInnParser.FindInn(null));
        }

        [Theory]
        [InlineData("5.0.11634", true)]
        [InlineData("5.0.11635", false)]
        [InlineData("5.0.13820", false)]
        [InlineData("4.0.9963", true)]
        [InlineData("", false)]
        [InlineData("unknown", false)]
        public void CspRules_IsTooOld_UsesR2Threshold(string version, bool expectedTooOld)
        {
            Assert.Equal(expectedTooOld, CspRules.IsTooOld(version));
        }

        [Fact]
        public void CspRules_ParseLicenseOutput_DropsSerialNumber()
        {
            string stdout = string.Join("\r\n", new[]
            {
                "Serial number: 5050P-XXXXX-YYYYY-ZZZZZ",
                "License type: Permanent",
                "Expires: 2027-05-01"
            });

            LicenseInfo license = CspRules.ParseLicenseOutput(stdout);
            Assert.Equal("Permanent", license.Type);
            Assert.Equal("2027-05-01", license.Expires);
        }

        [Fact]
        public void CspRules_SelectCert_EnforcesPinExpiryInnAndKey()
        {
            string t1 = new string('A', 40);
            string t2 = new string('B', 40);
            DateTime now = new DateTime(2026, 12, 22);
            var certs = new[]
            {
                new CertificateInfo(t1, "123456789012", now.AddDays(10), true),
                new CertificateInfo(t2, "123456789012", now.AddDays(-1), true)
            };

            Assert.Equal(t1, CspRules.SelectCert("123456789012", t1, new Dictionary<string, string>(), certs, now).Thumbprint);
            Assert.Equal("cert_expired", CspRules.SelectCert("123456789012", t2, new Dictionary<string, string>(), certs, now).Reason);
            Assert.Equal("no_cert", CspRules.SelectCert("123456789012", t1, new Dictionary<string, string> { { "123456789012", t2 } }, certs, now).Reason);
            Assert.Equal("no_cert", CspRules.SelectCert("999999999999", t1, new Dictionary<string, string>(), certs, now).Reason);
            Assert.Equal("no_cert", CspRules.SelectCert("123456789012", "short", new Dictionary<string, string>(), certs, now).Reason);
            Assert.Equal("no_cert", CspRules.SelectCert("123456789012", t1, null, certs, now).Reason);
        }

        [Fact]
        public void CspRules_NormalizePemSignature_JoinsValidBase64Only()
        {
            string pem = "-----BEGIN CMS-----\r\nQUJD\r\nREVG==\r\n-----END CMS-----\r\n";
            Assert.Equal("QUJDREVG==", CspRules.NormalizePemSignature(pem));
            Assert.Null(CspRules.NormalizePemSignature("not base64 !@#"));
            Assert.Null(CspRules.NormalizePemSignature(string.Empty));
        }
    }
}
