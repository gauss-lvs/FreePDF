// The signer with ML-DSA and SLH-DSA keys. With signed attributes, which .NET always writes, RFC 9882 (ML-DSA) and
// RFC 9814 (SLH-DSA) need a digest with at least twice as many bits as the key's security level: SHA-256 for level 128,
// SHA-384 for 192, SHA-512 for 256. .NET signs with a weaker digest without a word, so the signer refuses it when it is
// created. Original test code; MIT, see LICENSE.
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
#if NET10_0_OR_GREATER
using System.Security.Cryptography.Pkcs;
#endif
using PdfSharp.Pdf;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class PostQuantumSignerTests
{
    public PostQuantumSignerTests() => TestFonts.Initialize();

    [Theory]
    [InlineData("2.16.840.1.101.3.4.3.17", PdfMessageDigestType.SHA1)]    // ML-DSA-44
    [InlineData("2.16.840.1.101.3.4.3.18", PdfMessageDigestType.SHA256)]  // ML-DSA-65
    [InlineData("2.16.840.1.101.3.4.3.19", PdfMessageDigestType.SHA384)]  // ML-DSA-87
    [InlineData("2.16.840.1.101.3.4.3.20", PdfMessageDigestType.SHA1)]    // SLH-DSA-SHA2-128s
    [InlineData("2.16.840.1.101.3.4.3.23", PdfMessageDigestType.SHA256)]  // SLH-DSA-SHA2-192f
    [InlineData("2.16.840.1.101.3.4.3.24", PdfMessageDigestType.SHA384)]  // SLH-DSA-SHA2-256s
    [InlineData("2.16.840.1.101.3.4.3.27", PdfMessageDigestType.SHA1)]    // SLH-DSA-SHAKE-128f
    [InlineData("2.16.840.1.101.3.4.3.28", PdfMessageDigestType.SHA256)]  // SLH-DSA-SHAKE-192s
    [InlineData("2.16.840.1.101.3.4.3.31", PdfMessageDigestType.SHA384)]  // SLH-DSA-SHAKE-256f
    public void A_digest_too_weak_for_a_post_quantum_key_is_refused(string keyOid, PdfMessageDigestType digest)
    {
        using var certificate = CertificateWithKey(keyOid);

        var refused = Assert.Throws<ArgumentException>(() => new PdfSharpDefaultSigner(certificate, digest));

        Assert.Equal("digestType", refused.ParamName);
        Assert.Contains("SHA-512", refused.Message);
    }

    [Theory]
    [InlineData("2.16.840.1.101.3.4.3.17", PdfMessageDigestType.SHA256)]  // ML-DSA-44
    [InlineData("2.16.840.1.101.3.4.3.18", PdfMessageDigestType.SHA384)]  // ML-DSA-65
    [InlineData("2.16.840.1.101.3.4.3.19", PdfMessageDigestType.SHA512)]  // ML-DSA-87
    [InlineData("2.16.840.1.101.3.4.3.21", PdfMessageDigestType.SHA256)]  // SLH-DSA-SHA2-128f
    [InlineData("2.16.840.1.101.3.4.3.22", PdfMessageDigestType.SHA384)]  // SLH-DSA-SHA2-192s
    [InlineData("2.16.840.1.101.3.4.3.25", PdfMessageDigestType.SHA512)]  // SLH-DSA-SHA2-256f
    [InlineData("2.16.840.1.101.3.4.3.26", PdfMessageDigestType.SHA256)]  // SLH-DSA-SHAKE-128s
    [InlineData("2.16.840.1.101.3.4.3.29", PdfMessageDigestType.SHA384)]  // SLH-DSA-SHAKE-192f
    [InlineData("2.16.840.1.101.3.4.3.30", PdfMessageDigestType.SHA512)]  // SLH-DSA-SHAKE-256s
    // Other keys keep every digest, SHA-1 included, as before.
    [InlineData("1.2.840.113549.1.1.1", PdfMessageDigestType.SHA1)]       // RSA
    [InlineData("1.2.840.10045.2.1", PdfMessageDigestType.SHA1)]          // EC
    [InlineData("2.16.840.1.101.3.4.3.16", PdfMessageDigestType.SHA1)]    // the arc before ML-DSA-44
    [InlineData("2.16.840.1.101.3.4.3.32", PdfMessageDigestType.SHA1)]    // the arc after SLH-DSA-SHAKE-256f
    public void The_weakest_digest_a_key_allows_is_accepted(string keyOid, PdfMessageDigestType digest)
    {
        using var certificate = CertificateWithKey(keyOid);

        _ = new PdfSharpDefaultSigner(certificate, digest);
    }

#if NET10_0_OR_GREATER
    // ML-DSA-44 with SHA-256, the weakest digest it allows, and ML-DSA-87 with SHA-512: each signature fits the space the
    // signer reserved for it, the verifier finds it valid, and its algorithms are protected.
    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public async Task ML_DSA_44_and_ML_DSA_87_signatures_are_valid()
    {
        using var small = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa44);
        using var large = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa87);

        AlgorithmsAreProtected(await SignedAndValid(new CertificateRequest("CN=FreePDF ML-DSA-44", small), PdfMessageDigestType.SHA256));
        AlgorithmsAreProtected(await SignedAndValid(new CertificateRequest("CN=FreePDF ML-DSA-87", large), PdfMessageDigestType.SHA512));
    }

    // SLH-DSA-SHA2-256f has the largest signature of all parameter sets, 49,856 bytes.
    [KeyAlgorithmFact(TestKeyAlgorithm.SlhDsaSha2_128s)]
    public async Task An_SLH_DSA_SHA2_256f_signature_is_valid()
    {
        using var key = SlhDsa.GenerateKey(SlhDsaAlgorithm.SlhDsaSha2_256f);

        AlgorithmsAreProtected(await SignedAndValid(new CertificateRequest("CN=FreePDF SLH-DSA-SHA2-256f", key), PdfMessageDigestType.SHA512));
    }

    // The attribute goes with post-quantum keys only, so other signatures stay as they were.
    [Fact]
    public async Task An_RSA_signature_has_no_algorithm_protection_attribute()
    {
        using var key = RSA.Create(2048);

        var cms = await SignedAndValid(new CertificateRequest("CN=FreePDF RSA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            PdfMessageDigestType.SHA256);

        Assert.DoesNotContain(cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>(), a => a.Oid.Value == AlgorithmProtectionOid);
    }

    const string AlgorithmProtectionOid = "1.2.840.113549.1.9.52";

    // RFC 9882 says the CMSAlgorithmProtection attribute (RFC 6211) SHOULD be signed with ML-DSA: one signed attribute
    // with one value, a copy of the SignerInfo's digestAlgorithm and, tagged [1] IMPLICIT, of its signatureAlgorithm.
    // .NET and OpenSSL 3.5 do not check it, so the test compares the bytes.
    static void AlgorithmsAreProtected(SignedCms cms)
    {
        var signerInfo = new AsnReader(cms.Encode(), AsnEncodingRules.BER).ReadSequence();     // ContentInfo
        signerInfo.ReadObjectIdentifier();
        var signedData = signerInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
        signedData.ReadInteger();                                                               // version
        signedData.ReadSetOf();                                                                 // digestAlgorithms
        signedData.ReadSequence();                                                              // encapContentInfo
        while (signedData.PeekTag().TagClass == TagClass.ContextSpecific)
            signedData.ReadEncodedValue();                                                      // certificates, crls
        var info = signedData.ReadSetOf().ReadSequence();
        info.ReadInteger();                                                                     // version
        info.ReadEncodedValue();                                                                // sid
        var digestAlgorithm = info.ReadEncodedValue().ToArray();
        info.ReadEncodedValue();                                                                // signedAttrs
        var signatureAlgorithm = new AsnReader(info.ReadEncodedValue(), AsnEncodingRules.DER).ReadSequence();

        var expected = new AsnWriter(AsnEncodingRules.DER);
        using (expected.PushSequence())
        {
            expected.WriteEncodedValue(digestAlgorithm);
            using (expected.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                while (signatureAlgorithm.HasData)
                    expected.WriteEncodedValue(signatureAlgorithm.ReadEncodedValue().Span);
            }
        }
        var attribute = Assert.Single(cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>(), a => a.Oid.Value == AlgorithmProtectionOid);
        Assert.Equal(expected.Encode(), Assert.Single(attribute.Values.Cast<AsnEncodedData>()).RawData);
    }

    // A PAdES B-B signature by a self-signed certificate for the request's key, checked with that certificate as the
    // trusted root. Returns the signature's CMS.
    static async Task<SignedCms> SignedAndValid(CertificateRequest request, PdfMessageDigestType digest)
    {
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var signer = new PdfSharpDefaultSigner(certificate, digest) { Format = PdfSignatureFormat.Pades };
        using var document = new PdfDocument();
        document.AddPage();
        DigitalSignatureHandler.ForDocument(document, signer, new DigitalSignatureOptions());
        using var output = new MemoryStream();
        document.Save(output);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(output.ToArray(),
            new PdfSignatureVerificationOptions { TrustedRoots = [certificate], Revocation = PdfRevocationCheck.None }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, $"{request.SubjectName.Name}: {string.Join(" | ", result.Reasons)}");
        Assert.Equal(PdfPadesLevel.BaselineB, result.PadesLevel);
        return PadesSigningTests.ReadSignature(output.ToArray()).Cms;
    }
#endif

    // A certificate whose public key has the given algorithm. The key and the signature are filler: the signer's
    // constructor reads only the algorithm, and the certificate loads on every target, also where the platform has no
    // post-quantum algorithm.
    static X509Certificate2 CertificateWithKey(string keyOid)
    {
        var name = new X500DistinguishedName("CN=FreePDF test").RawData;
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())                                   // Certificate
        {
            using (writer.PushSequence())                               // TBSCertificate
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                    writer.WriteInteger(2);                             // version v3
                writer.WriteInteger(1);                                 // serialNumber
                WriteAlgorithm(writer, keyOid);                         // signature
                writer.WriteEncodedValue(name);                         // issuer
                using (writer.PushSequence())                           // validity
                {
                    writer.WriteUtcTime(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
                    writer.WriteUtcTime(new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero));
                }
                writer.WriteEncodedValue(name);                         // subject
                using (writer.PushSequence())                           // subjectPublicKeyInfo
                {
                    WriteAlgorithm(writer, keyOid);
                    writer.WriteBitString(new byte[32]);
                }
            }
            WriteAlgorithm(writer, keyOid);                             // signatureAlgorithm
            writer.WriteBitString(new byte[32]);                        // signatureValue
        }
#if NET10_0_OR_GREATER
        return X509CertificateLoader.LoadCertificate(writer.Encode());
#else
        return new X509Certificate2(writer.Encode());
#endif
    }

    static void WriteAlgorithm(AsnWriter writer, string oid)
    {
        using (writer.PushSequence())
            writer.WriteObjectIdentifier(oid);
    }
}
