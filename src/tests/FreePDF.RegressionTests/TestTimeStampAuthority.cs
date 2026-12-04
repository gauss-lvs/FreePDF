// An offline RFC 3161 time-stamp authority for tests: it answers a TimeStampReq with a granted TimeStampResp whose
// token (a SignedData over a TSTInfo) is signed by a self-signed certificate with the timeStamping extended key usage.
// Built from RFC 3161 and RFC 5035 with .NET's own types. Original test code; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace FreePDF.RegressionTests;

sealed class TestTimeStampAuthority : IDisposable
{
    static readonly Oid TstInfoContentType = new("1.2.840.113549.1.9.16.1.4");
    static readonly Oid Policy = new("1.3.6.1.4.1.99999.1");
    long _serial = 1;

    /// <param name="time">The time in the tokens; now when null.</param>
    /// <param name="certificate">The authority's certificate with its key, for example from a TestPki; a self-signed
    /// one when null.</param>
    public TestTimeStampAuthority(DateTimeOffset? time = null, X509Certificate2? certificate = null)
    {
        Time = time;
        if (certificate != null)
        {
            Certificate = certificate;
            _ownsCertificate = false;
            return;
        }
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FreePDF test time-stamp authority", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.8") }, true));
        // A fixed validity that spans the fixed token times of the tests: a token dated outside it is refused.
        Certificate = request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>The time the authority puts in its tokens; now when null.</summary>
    public DateTimeOffset? Time { get; set; }

    public int Requests { get; private set; }

    /// <summary>The CMSAlgorithmProtection attribute the tokens carry (see CmsAlgorithmProtectionTests); none when null.</summary>
    public AlgorithmProtection? AlgorithmProtection { get; set; }

    public Task<byte[]> RespondAsync(byte[] requestDer)
    {
        Requests++;
        if (!Rfc3161TimestampRequest.TryDecode(requestDer, out var request, out _))
            throw new CryptographicException("Not a TimeStampReq.");
        // A small positive serial number in one byte: DER integers have no redundant leading bytes.
        var serial = new[] { (byte)(_serial++ % 127 + 1) };
        var info = new Rfc3161TimestampTokenInfo(Policy, request.HashAlgorithmId, request.GetMessageHash(), serial,
            Time ?? DateTimeOffset.UtcNow, nonce: request.GetNonce());

        var signed = new SignedCms(new ContentInfo(TstInfoContentType, info.Encode()));
        // SHA-256 for RSA; SHA-512 for ML-DSA and SLH-DSA (RFC 9882, RFC 9814).
        bool rsa = Certificate.PublicKey.Oid.Value == "1.2.840.113549.1.1.1";
        var signer = new CmsSigner(Certificate)
        {
            IncludeOption = X509IncludeOption.EndCertOnly,
            DigestAlgorithm = new Oid(rsa ? "2.16.840.1.101.3.4.2.1" : "2.16.840.1.101.3.4.2.3"),
        };
        signer.SignedAttributes.Add(SigningCertificateV2(Certificate));
        if (AlgorithmProtection is { } protection)
            CmsAlgorithmProtectionTests.Sign(signed, signer, protection);
        else
            signed.ComputeSignature(signer);

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())           // TimeStampResp
        {
            using (writer.PushSequence())       // PKIStatusInfo
                writer.WriteInteger(0);         // granted
            writer.WriteEncodedValue(signed.Encode());
        }
        return Task.FromResult(writer.Encode());
    }

    // RFC 5035 signing-certificate-v2 with the SHA-256 hash of the certificate (the default algorithm).
    static AsnEncodedData SigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
        return new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), writer.Encode());
    }

    readonly bool _ownsCertificate = true;

    public void Dispose()
    {
        if (_ownsCertificate)
            Certificate.Dispose();
    }
}
#endif
