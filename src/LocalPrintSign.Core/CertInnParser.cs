using System.Text;
using System.Text.RegularExpressions;

namespace LocalPrintSign.Core
{
    // Разбор имени субъекта сертификата (ASN.1 DER), только ИНН:
    // OID 1.2.643.3.131.1.1 (ИП; у юрлица встречается "00" + 10 цифр) и 1.2.643.100.4 (юрлицо).
    public static class CertInnParser
    {
        private static readonly byte[] OidIp = new byte[] { 0x2A, 0x85, 0x03, 0x03, 0x81, 0x03, 0x01, 0x01 };
        private static readonly byte[] OidOrg = new byte[] { 0x2A, 0x85, 0x03, 0x64, 0x04 };
        private static readonly Regex TenDigitsWithZeros = new Regex(@"^00[0-9]{10}$", RegexOptions.Compiled);
        private static readonly Regex ValidInn = new Regex(@"^([0-9]{10}|[0-9]{12})$", RegexOptions.Compiled);

        private static bool ReadTlv(byte[] data, int pos, int end, out int tag, out int start, out int len)
        {
            tag = 0;
            start = 0;
            len = 0;
            if (pos + 2 > end)
            {
                return false;
            }

            tag = data[pos];
            int length = data[pos + 1];
            int cursor = pos + 2;
            if ((length & 0x80) != 0)
            {
                int count = length & 0x7F;
                if (count < 1 || count > 3 || cursor + count > end)
                {
                    return false;
                }

                length = 0;
                for (int i = 0; i < count; i++)
                {
                    length = (length << 8) | data[cursor + i];
                }

                cursor += count;
            }

            if (length < 0 || cursor + length > end)
            {
                return false;
            }

            start = cursor;
            len = length;
            return true;
        }

        private static bool SameBytes(byte[] data, int start, int len, byte[] expected)
        {
            if (len != expected.Length)
            {
                return false;
            }

            for (int i = 0; i < len; i++)
            {
                if (data[start + i] != expected[i])
                {
                    return false;
                }
            }

            return true;
        }

        public static string FindInn(byte[] subjectRawData)
        {
            if (subjectRawData == null)
            {
                return string.Empty;
            }

            int tag;
            int seqStart;
            int seqLen;
            if (!ReadTlv(subjectRawData, 0, subjectRawData.Length, out tag, out seqStart, out seqLen) || tag != 0x30)
            {
                return string.Empty;
            }

            int seqEnd = seqStart + seqLen;
            int pos = seqStart;
            while (pos < seqEnd)
            {
                int setTag;
                int setStart;
                int setLen;
                if (!ReadTlv(subjectRawData, pos, seqEnd, out setTag, out setStart, out setLen))
                {
                    break;
                }

                pos = setStart + setLen;
                if (setTag != 0x31)
                {
                    continue;
                }

                int attrPos = setStart;
                int setEnd = setStart + setLen;
                while (attrPos < setEnd)
                {
                    int attrTag;
                    int attrStart;
                    int attrLen;
                    if (!ReadTlv(subjectRawData, attrPos, setEnd, out attrTag, out attrStart, out attrLen))
                    {
                        break;
                    }

                    attrPos = attrStart + attrLen;
                    if (attrTag != 0x30)
                    {
                        continue;
                    }

                    int oidTag;
                    int oidStart;
                    int oidLen;
                    int valTag;
                    int valStart;
                    int valLen;
                    if (!ReadTlv(subjectRawData, attrStart, attrStart + attrLen, out oidTag, out oidStart, out oidLen) || oidTag != 0x06)
                    {
                        continue;
                    }

                    if (!ReadTlv(subjectRawData, oidStart + oidLen, attrStart + attrLen, out valTag, out valStart, out valLen))
                    {
                        continue;
                    }

                    bool isIp = SameBytes(subjectRawData, oidStart, oidLen, OidIp);
                    if (!isIp && !SameBytes(subjectRawData, oidStart, oidLen, OidOrg))
                    {
                        continue;
                    }

                    string value = Encoding.ASCII.GetString(subjectRawData, valStart, valLen).Trim();
                    if (isIp && TenDigitsWithZeros.IsMatch(value))
                    {
                        value = value.Substring(2);
                    }

                    if (ValidInn.IsMatch(value))
                    {
                        return value;
                    }
                }
            }

            return string.Empty;
        }
    }
}
