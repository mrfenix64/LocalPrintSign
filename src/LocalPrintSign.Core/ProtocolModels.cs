using System.Collections.Generic;
using System.Runtime.Serialization;

namespace LocalPrintSign.Core
{
    [DataContract]
    public sealed class PairRequest
    {
        [DataMember(Name = "pair_key")]
        public string PairKey { get; set; }

        [DataMember(Name = "computer")]
        public string Computer { get; set; }

        [DataMember(Name = "version")]
        public string Version { get; set; }

        [DataMember(Name = "printers")]
        public string[] Printers { get; set; }
    }

    [DataContract]
    public sealed class PairResponse
    {
        [DataMember(Name = "token")]
        public string Token { get; set; }

        [DataMember(Name = "agent_id")]
        public string AgentId { get; set; }

        [DataMember(Name = "sign", EmitDefaultValue = false)]
        public bool Sign { get; set; }
    }

    [DataContract]
    public sealed class PollRequest
    {
        [DataMember(Name = "printers")]
        public string[] Printers { get; set; }

        [DataMember(Name = "error")]
        public string Error { get; set; }
    }

    [DataContract]
    public sealed class PrintJobPayload
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "printer")]
        public string Printer { get; set; }

        [DataMember(Name = "data")]
        public string Data { get; set; }
    }

    [DataContract]
    public sealed class PollResponse
    {
        [DataMember(Name = "job")]
        public PrintJobPayload Job { get; set; }

        [DataMember(Name = "sign", EmitDefaultValue = false)]
        public bool Sign { get; set; }
    }

    [DataContract]
    public sealed class PrintResultRequest
    {
        [DataMember(Name = "job_id")]
        public string JobId { get; set; }

        [DataMember(Name = "ok")]
        public bool Ok { get; set; }

        [DataMember(Name = "error")]
        public string Error { get; set; }

        [DataMember(Name = "reason", EmitDefaultValue = false)]
        public string Reason { get; set; }

        [DataMember(Name = "partial", EmitDefaultValue = false)]
        public bool Partial { get; set; }
    }

    [DataContract]
    public sealed class SignPollRequest
    {
        [DataMember(Name = "version")]
        public string Version { get; set; }

        [DataMember(Name = "csp")]
        public string Csp { get; set; }
    }

    [DataContract]
    public sealed class SignJobPayload
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "kind")]
        public string Kind { get; set; }

        [DataMember(Name = "form", EmitDefaultValue = false)]
        public string Form { get; set; }

        [DataMember(Name = "inn")]
        public string Inn { get; set; }

        [DataMember(Name = "thumbprint")]
        public string Thumbprint { get; set; }

        [DataMember(Name = "data", EmitDefaultValue = false)]
        public string Data { get; set; }

        [DataMember(Name = "expires_in")]
        public double ExpiresIn { get; set; }
    }

    [DataContract]
    public sealed class SignPollResponse
    {
        [DataMember(Name = "job")]
        public SignJobPayload Job { get; set; }
    }

    [DataContract]
    public sealed class ProbeCertPayload
    {
        [DataMember(Name = "thumbprint")]
        public string Thumbprint { get; set; }

        [DataMember(Name = "inn")]
        public string Inn { get; set; }

        [DataMember(Name = "not_after")]
        public string NotAfter { get; set; }

        [DataMember(Name = "has_key")]
        public bool HasKey { get; set; }
    }

    [DataContract]
    public sealed class ProbePayload
    {
        [DataMember(Name = "csp")]
        public string Csp { get; set; }

        [DataMember(Name = "license_type")]
        public string LicenseType { get; set; }

        [DataMember(Name = "license_expires")]
        public string LicenseExpires { get; set; }

        [DataMember(Name = "certs")]
        public ProbeCertPayload[] Certs { get; set; }
    }

    [DataContract]
    public sealed class SignResultRequest
    {
        [DataMember(Name = "job_id")]
        public string JobId { get; set; }

        [DataMember(Name = "ok")]
        public bool Ok { get; set; }

        [DataMember(Name = "signature", EmitDefaultValue = false)]
        public string Signature { get; set; }

        [DataMember(Name = "thumbprint", EmitDefaultValue = false)]
        public string Thumbprint { get; set; }

        [DataMember(Name = "probe", EmitDefaultValue = false)]
        public ProbePayload Probe { get; set; }

        [DataMember(Name = "reason", EmitDefaultValue = false)]
        public string Reason { get; set; }

        [DataMember(Name = "detail", EmitDefaultValue = false)]
        public string Detail { get; set; }
    }

    public sealed class ApiResponse
    {
        public ApiResponse(int statusCode, string body)
        {
            StatusCode = statusCode;
            Body = body ?? string.Empty;
        }

        public int StatusCode { get; }
        public string Body { get; }
    }

    public sealed class CertificateInfo
    {
        public CertificateInfo(string thumbprint, string inn, System.DateTime notAfter, bool hasKey)
        {
            Thumbprint = (thumbprint ?? string.Empty).Replace(" ", string.Empty).ToUpperInvariant();
            Inn = inn ?? string.Empty;
            NotAfter = notAfter;
            HasKey = hasKey;
        }

        public string Thumbprint { get; }
        public string Inn { get; }
        public System.DateTime NotAfter { get; }
        public bool HasKey { get; }
    }

    public sealed class LicenseInfo
    {
        public string Type { get; set; }
        public string Expires { get; set; }
    }

    public sealed class DriverInfo
    {
        public DriverInfo(string name, bool installed, string version)
        {
            Name = name;
            Installed = installed;
            Version = version;
        }

        public string Name { get; }
        public bool Installed { get; }
        public string Version { get; }
    }

    public sealed class EnvironmentSnapshot
    {
        public string CspVersion { get; set; }
        public bool CspVersionSupported { get; set; }
        public LicenseInfo License { get; set; }
        public IList<CertificateInfo> Certificates { get; set; }
        public DriverInfo Rutoken { get; set; }
        public DriverInfo JaCarta { get; set; }
    }
}
