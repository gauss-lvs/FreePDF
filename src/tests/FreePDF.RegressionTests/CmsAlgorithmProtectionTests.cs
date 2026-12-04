// The verifier and the CMSAlgorithmProtection attribute (RFC 6211). When a SignerInfo signs one, its digestAlgorithm
// and signatureAlgorithm must be the ones the attribute names, or validation fails (RFC 6211 3.1). Neither .NET nor
// OpenSSL 3.5 checks this, so FreePDF does, for signatures, signature time-stamps and document time-stamps. Absent and
// NULL parameters count as the same (RFC 6211 3 leaves that to the implementer), and so do an RSASSA-PSS field left at
// its default and the same field written out (RFC 6211 3). The signature cases run on every target; RSASSA-PSS signing
// and time-stamps need .NET 8. Original test code; MIT, see LICENSE.
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public enum AlgorithmProtection
{
    /// <summary>A copy of the SignerInfo's two algorithm identifiers.</summary>
    Copy,
    /// <summary>The copy, with NULL digest parameters where the SignerInfo has none, or none where it has NULL.</summary>
    NullDigestParameters,
    /// <summary>SHA-512 as the digest.</summary>
    OtherDigest,
    /// <summary>sha512WithRSAEncryption as the signature algorithm.</summary>
    OtherSignatureAlgorithm,
    /// <summary>The SignerInfo's signature algorithm with a BOOLEAN as its parameters.</summary>
    OtherSignatureParameters,
    /// <summary>A MAC algorithm, [2], in place of the signature algorithm.</summary>
    MacAlgorithm,
    /// <summary>Two values, both copies.</summary>
    TwoValues,
    /// <summary>An OCTET STRING in place of the SEQUENCE.</summary>
    Unreadable,
    /// <summary>The copy, with RSASSA-PSS trailerField 1, its default, written out.</summary>
    PssExplicitTrailer,
    /// <summary>The copy, with an RSASSA-PSS salt of 20 bytes in place of the SignerInfo's.</summary>
    PssOtherSalt,
}

public class CmsAlgorithmProtectionTests
{
    public const string Oid = "1.2.840.113549.1.9.52";

    [Theory]
    [InlineData(AlgorithmProtection.Copy, true)]
    [InlineData(AlgorithmProtection.NullDigestParameters, true)]
    [InlineData(AlgorithmProtection.OtherDigest, false)]
    [InlineData(AlgorithmProtection.OtherSignatureAlgorithm, false)]
    [InlineData(AlgorithmProtection.OtherSignatureParameters, false)]
    [InlineData(AlgorithmProtection.MacAlgorithm, false)]
    [InlineData(AlgorithmProtection.TwoValues, false)]
    [InlineData(AlgorithmProtection.Unreadable, false)]
    public async Task A_signature_is_valid_only_when_its_algorithm_protection_matches(AlgorithmProtection protection, bool valid)
    {
        using var certificate = SelfSigned("CN=FreePDF algorithm protection");
        var pdf = Signed(new ProtectedSigner(certificate, protection));

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(pdf,
            new PdfSignatureVerificationOptions { TrustedRoots = [certificate], Revocation = PdfRevocationCheck.None }));

        if (valid)
        {
            Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join(" | ", result.Reasons));
            return;
        }
        Assert.Equal(PdfSignatureStatus.Invalid, result.Status);
        Assert.False(result.Intact);
        Assert.Contains(result.Reasons, r => r.Contains("CMSAlgorithmProtection"));
    }

#if NET8_0_OR_GREATER
    // A field left at its default and the same field written out compare as identical (RFC 6211 3).
    [Theory]
    [InlineData(AlgorithmProtection.Copy, true)]
    [InlineData(AlgorithmProtection.PssExplicitTrailer, true)]
    [InlineData(AlgorithmProtection.PssOtherSalt, false)]
    public async Task An_RSASSA_PSS_signature_compares_its_parameters_with_their_defaults(AlgorithmProtection protection, bool valid)
    {
        using var certificate = SelfSigned("CN=FreePDF algorithm protection");
        var pdf = Signed(new ProtectedSigner(certificate, protection, RSASignaturePadding.Pss));

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(pdf,
            new PdfSignatureVerificationOptions { TrustedRoots = [certificate], Revocation = PdfRevocationCheck.None }));

        if (valid)
        {
            Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join(" | ", result.Reasons));
            return;
        }
        Assert.Equal(PdfSignatureStatus.Invalid, result.Status);
        Assert.Contains(result.Reasons, r => r.Contains("CMSAlgorithmProtection"));
    }

    // A signature time-stamp whose token's attribute does not match gives no time. Like any time-stamp that is there but
    // cannot be used, it leaves the signature Indeterminate.
    [Theory]
    [InlineData(AlgorithmProtection.Copy, true)]
    [InlineData(AlgorithmProtection.OtherDigest, false)]
    public async Task A_signature_time_stamp_counts_only_when_its_algorithm_protection_matches(AlgorithmProtection protection, bool counts)
    {
        using var certificate = SelfSigned("CN=FreePDF algorithm protection");
        using var authority = new TestTimeStampAuthority { AlgorithmProtection = protection };
        var signer = new PdfSharpDefaultSigner(certificate, PdfMessageDigestType.SHA256)
        {
            Format = PdfSignatureFormat.Pades,
            TimeStampClient = authority.RespondAsync,
        };

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(Signed(signer),
            new PdfSignatureVerificationOptions { TrustedRoots = [certificate, authority.Certificate], Revocation = PdfRevocationCheck.None }));

        if (counts)
        {
            Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join(" | ", result.Reasons));
            Assert.Equal(PdfPadesLevel.BaselineT, result.PadesLevel);
            return;
        }
        Assert.Equal(PdfSignatureStatus.Indeterminate, result.Status);
        Assert.True(result.Intact);
        Assert.Null(result.TimeStampTime);
        Assert.Contains(result.Reasons, r => r.Contains("signature time-stamp") && r.Contains("CMSAlgorithmProtection"));
    }

    [Theory]
    [InlineData(AlgorithmProtection.Copy, true)]
    [InlineData(AlgorithmProtection.OtherDigest, false)]
    public async Task A_document_time_stamp_is_valid_only_when_its_algorithm_protection_matches(AlgorithmProtection protection, bool valid)
    {
        using var authority = new TestTimeStampAuthority { AlgorithmProtection = protection };

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(Signed(new PdfTimeStampSigner(authority.RespondAsync)),
            new PdfSignatureVerificationOptions { TrustedRoots = [authority.Certificate], Revocation = PdfRevocationCheck.None }));

        if (valid)
        {
            Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join(" | ", result.Reasons));
            return;
        }
        Assert.Equal(PdfSignatureStatus.Invalid, result.Status);
        Assert.Contains(result.Reasons, r => r.Contains("document time-stamp") && r.Contains("CMSAlgorithmProtection"));
    }
#endif

    /// <summary>
    /// Signs with the attribute the case asks for. .NET chooses the SignerInfo's algorithm identifiers itself, so a
    /// first signature reads them and the second one carries the attribute built from them.
    /// </summary>
    public static void Sign(SignedCms cms, CmsSigner signer, AlgorithmProtection protection)
    {
        var trial = new SignedCms(cms.ContentInfo, cms.Detached);
        trial.ComputeSignature(signer, silent: true);
        var (digest, signature) = SignerAlgorithms(trial.Encode());
        signer.SignedAttributes.Add(new CryptographicAttributeObject(new Oid(Oid), Values(protection, digest, signature)));
        cms.ComputeSignature(signer, silent: true);
    }

    static AsnEncodedDataCollection Values(AlgorithmProtection protection, byte[] digest, byte[] signature)
    {
        var values = new AsnEncodedDataCollection();
        switch (protection)
        {
            case AlgorithmProtection.Copy:
                values.Add(Value(digest, Contents(signature)));
                break;
            case AlgorithmProtection.NullDigestParameters:
                var (digestOid, digestParameters) = Split(digest);
                values.Add(Value(Identifier(digestOid, digestParameters == null ? [0x05, 0x00] : null), Contents(signature)));
                break;
            case AlgorithmProtection.OtherDigest:
                values.Add(Value(Identifier("2.16.840.1.101.3.4.2.3", null), Contents(signature)));
                break;
            case AlgorithmProtection.OtherSignatureAlgorithm:
                values.Add(Value(digest, Contents(Identifier("1.2.840.113549.1.1.13", [0x05, 0x00]))));
                break;
            case AlgorithmProtection.OtherSignatureParameters:
                values.Add(Value(digest, Contents(Identifier(Split(signature).Oid, [0x01, 0x01, 0xFF]))));
                break;
            case AlgorithmProtection.MacAlgorithm:
                var mac = new AsnWriter(AsnEncodingRules.DER);
                using (mac.PushSequence())
                {
                    mac.WriteEncodedValue(digest);
                    using (mac.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true)))
                        mac.WriteObjectIdentifier("1.2.840.113549.2.9");        // hmacWithSHA256
                }
                values.Add(new AsnEncodedData(Oid, mac.Encode()));
                break;
            case AlgorithmProtection.TwoValues:
                values.Add(Value(digest, Contents(signature)));
                values.Add(Value(digest, Contents(signature)));
                break;
            case AlgorithmProtection.PssExplicitTrailer:
                values.Add(Value(digest, Contents(Pss(signature, salt: null, trailer: true))));
                break;
            case AlgorithmProtection.PssOtherSalt:
                values.Add(Value(digest, Contents(Pss(signature, salt: 20, trailer: false))));
                break;
            default:
                values.Add(new AsnEncodedData(Oid, [0x04, 0x02, 0x01, 0x02]));
                break;
        }
        return values;
    }

    // CMSAlgorithmProtection ::= SEQUENCE { digestAlgorithm, signatureAlgorithm [1] IMPLICIT, ... } (RFC 6211 2).
    static AsnEncodedData Value(byte[] digest, byte[][] signatureContents)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteEncodedValue(digest);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                foreach (var part in signatureContents)
                    writer.WriteEncodedValue(part);
            }
        }
        return new AsnEncodedData(Oid, writer.Encode());
    }

    // The OID and the parameters of an AlgorithmIdentifier, as encoded values.
    static byte[][] Contents(byte[] identifier)
    {
        var reader = new AsnReader(identifier, AsnEncodingRules.DER).ReadSequence();
        var parts = new List<byte[]>();
        while (reader.HasData)
            parts.Add(reader.ReadEncodedValue().ToArray());
        return parts.ToArray();
    }

    // An RSASSA-PSS AlgorithmIdentifier (RFC 4055 3.1) with its saltLength [2] replaced, or trailerField [3] 1 added.
    static byte[] Pss(byte[] identifier, int? salt, bool trailer)
    {
        var (oid, parameters) = Split(identifier);
        Assert.Equal("1.2.840.113549.1.1.10", oid);
        var fields = new AsnReader(parameters, AsnEncodingRules.DER).ReadSequence();
        var saltTag = new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            using (writer.PushSequence())
            {
                while (fields.HasData)
                {
                    bool replace = salt != null && fields.PeekTag() == saltTag;
                    var field = fields.ReadEncodedValue();
                    if (!replace)
                    {
                        writer.WriteEncodedValue(field.Span);
                        continue;
                    }
                    using (writer.PushSequence(saltTag))
                        writer.WriteInteger(salt!.Value);
                }
                if (trailer)
                {
                    using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 3, isConstructed: true)))
                        writer.WriteInteger(1);
                }
            }
        }
        return writer.Encode();
    }

    static (string Oid, byte[]? Parameters) Split(byte[] identifier)
    {
        var reader = new AsnReader(identifier, AsnEncodingRules.DER).ReadSequence();
        var oid = reader.ReadObjectIdentifier();
        return (oid, reader.HasData ? reader.ReadEncodedValue().ToArray() : null);
    }

    static byte[] Identifier(string oid, byte[]? parameters)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            if (parameters != null)
                writer.WriteEncodedValue(parameters);
        }
        return writer.Encode();
    }

    // The encoded digestAlgorithm and signatureAlgorithm of the first SignerInfo (RFC 5652 5.1, 5.3).
    static (byte[] Digest, byte[] Signature) SignerAlgorithms(byte[] contentInfo)
    {
        var outer = new AsnReader(contentInfo, AsnEncodingRules.BER).ReadSequence();
        outer.ReadObjectIdentifier();
        var signedData = outer.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadSetOf();
        signedData.ReadSequence();
        while (signedData.PeekTag().TagClass == TagClass.ContextSpecific)
            signedData.ReadEncodedValue();
        var signerInfo = signedData.ReadSetOf().ReadSequence();
        signerInfo.ReadInteger();
        signerInfo.ReadEncodedValue();
        var digest = signerInfo.ReadEncodedValue().ToArray();
        if (signerInfo.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
            signerInfo.ReadEncodedValue();
        return (digest, signerInfo.ReadEncodedValue().ToArray());
    }

    static X509Certificate2 SelfSigned(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    static byte[] Signed(IDigitalSigner signer)
    {
        using var document = new PdfDocument();
        document.AddPage();
        DigitalSignatureHandler.ForDocument(document, signer, new DigitalSignatureOptions());
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    // An adbe.pkcs7.detached signature with SHA-256 and the attribute the case asks for; PKCS #1 v1.5 unless a padding
    // is given.
    sealed class ProtectedSigner(X509Certificate2 certificate, AlgorithmProtection protection, RSASignaturePadding? padding = null)
        : IDigitalSigner
    {
        public string CertificateName => certificate.Subject;

        public async Task<int> GetSignatureSizeAsync() => (await GetSignatureAsync(new MemoryStream([0]))).Length + 64;

        public Task<byte[]> GetSignatureAsync(Stream stream)
        {
            // Stream.ReadExactly is .NET 7 and later; CopyTo asks the signer's stream whether it can seek, which it refuses.
            var content = new byte[stream.Length];
            stream.Position = 0;
            for (int read = 0, count; read < content.Length; read += count)
            {
                count = stream.Read(content, read, content.Length - read);
                Assert.True(count > 0, "The stream ended early.");
            }
            var cms = new SignedCms(new ContentInfo(content), detached: true);
#if NET8_0_OR_GREATER
            using var key = certificate.GetRSAPrivateKey();
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate, key, padding ?? RSASignaturePadding.Pkcs1);
#else
            Assert.Null(padding);
            var signer = new CmsSigner(certificate);
#endif
            signer.DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1");
            Sign(cms, signer, protection);
            return Task.FromResult(cms.Encode());
        }
    }
}
