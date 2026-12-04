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

    // Every parameter set with every digest. The certificates are issued with RSA, so a check that read the certificate's
    // own signature algorithm instead of its key would let every digest through.
    [Theory]
    [InlineData("2.16.840.1.101.3.4.3.17", 128)]    // ML-DSA-44
    [InlineData("2.16.840.1.101.3.4.3.18", 192)]    // ML-DSA-65
    [InlineData("2.16.840.1.101.3.4.3.19", 256)]    // ML-DSA-87
    [InlineData("2.16.840.1.101.3.4.3.20", 128)]    // SLH-DSA-SHA2-128s
    [InlineData("2.16.840.1.101.3.4.3.21", 128)]    // SLH-DSA-SHA2-128f
    [InlineData("2.16.840.1.101.3.4.3.22", 192)]    // SLH-DSA-SHA2-192s
    [InlineData("2.16.840.1.101.3.4.3.23", 192)]    // SLH-DSA-SHA2-192f
    [InlineData("2.16.840.1.101.3.4.3.24", 256)]    // SLH-DSA-SHA2-256s
    [InlineData("2.16.840.1.101.3.4.3.25", 256)]    // SLH-DSA-SHA2-256f
    [InlineData("2.16.840.1.101.3.4.3.26", 128)]    // SLH-DSA-SHAKE-128s
    [InlineData("2.16.840.1.101.3.4.3.27", 128)]    // SLH-DSA-SHAKE-128f
    [InlineData("2.16.840.1.101.3.4.3.28", 192)]    // SLH-DSA-SHAKE-192s
    [InlineData("2.16.840.1.101.3.4.3.29", 192)]    // SLH-DSA-SHAKE-192f
    [InlineData("2.16.840.1.101.3.4.3.30", 256)]    // SLH-DSA-SHAKE-256s
    [InlineData("2.16.840.1.101.3.4.3.31", 256)]    // SLH-DSA-SHAKE-256f
    public void A_post_quantum_key_takes_a_digest_of_twice_its_security_level_or_more(string keyOid, int level)
    {
        using var certificate = CertificateWithKey(keyOid, RsaWithSha256);

        foreach (var (digest, bits) in Digests)
        {
            if (bits >= 2 * level)
            {
                _ = new PdfSharpDefaultSigner(certificate, digest);
                continue;
            }
            var refused = Assert.Throws<ArgumentException>(() => new PdfSharpDefaultSigner(certificate, digest));
            Assert.Equal("digestType", refused.ParamName);
            Assert.Contains("SHA-512", refused.Message);
        }
    }

    // Other keys keep every digest, SHA-1 included, as before. The certificates are issued with ML-DSA-87, so a check that
    // read the certificate's own signature algorithm would refuse their weaker digests.
    [Theory]
    [InlineData("1.2.840.113549.1.1.1")]            // RSA
    [InlineData("1.2.840.10045.2.1")]               // EC
    [InlineData("2.16.840.1.101.3.4.3.16")]         // the arc before ML-DSA-44
    [InlineData("2.16.840.1.101.3.4.3.32")]         // the arc after SLH-DSA-SHAKE-256f
    public void Other_keys_take_every_digest(string keyOid)
    {
        using var certificate = CertificateWithKey(keyOid, MLDsa87);

        foreach (var (digest, _) in Digests)
            _ = new PdfSharpDefaultSigner(certificate, digest);
    }

    static readonly (PdfMessageDigestType Digest, int Bits)[] Digests =
    [
        (PdfMessageDigestType.SHA1, 160), (PdfMessageDigestType.SHA256, 256),
        (PdfMessageDigestType.SHA384, 384), (PdfMessageDigestType.SHA512, 512),
    ];

    const string RsaWithSha256 = "1.2.840.113549.1.1.11";
    const string MLDsa87 = "2.16.840.1.101.3.4.3.19";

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

    // The default format, adbe.pkcs7.detached, adds no signed attribute of its own. The signature has signed attributes
    // all the same (content-type, message-digest and the algorithm protection), so RFC 9882's rule for a digest with
    // signed attributes is the one that applies, and SHA-256 is enough for ML-DSA-44.
    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public async Task An_ML_DSA_signature_in_the_default_format_has_signed_attributes()
    {
        using var key = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa44);

        var cms = await SignedAndValid(new CertificateRequest("CN=FreePDF ML-DSA-44", key), PdfMessageDigestType.SHA256,
            PdfSignatureFormat.Pkcs7Detached);

        var attributes = cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>().Select(a => a.Oid.Value).ToArray();
        Assert.Contains("1.2.840.113549.1.9.3", attributes);    // content-type
        Assert.Contains("1.2.840.113549.1.9.4", attributes);    // message-digest
        AlgorithmsAreProtected(cms);
    }

    // A signature by a self-signed certificate for the request's key, PAdES B-B unless another format is given, checked
    // with that certificate as the trusted root. Returns the signature's CMS.
    static async Task<SignedCms> SignedAndValid(CertificateRequest request, PdfMessageDigestType digest,
        PdfSignatureFormat format = PdfSignatureFormat.Pades)
    {
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var signer = new PdfSharpDefaultSigner(certificate, digest) { Format = format };
        using var document = new PdfDocument();
        document.AddPage();
        DigitalSignatureHandler.ForDocument(document, signer, new DigitalSignatureOptions());
        using var output = new MemoryStream();
        document.Save(output);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(output.ToArray(),
            new PdfSignatureVerificationOptions { TrustedRoots = [certificate], Revocation = PdfRevocationCheck.None }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, $"{request.SubjectName.Name}: {string.Join(" | ", result.Reasons)}");
        if (format == PdfSignatureFormat.Pades)
            Assert.Equal(PdfPadesLevel.BaselineB, result.PadesLevel);
        return PadesSigningTests.ReadSignature(output.ToArray()).Cms;
    }
#endif

    // A certificate whose public key has the given algorithm, issued with another one. The key and the signature are
    // filler: the signer's constructor reads only the key's algorithm, and the certificate loads on every target, also
    // where the platform has no post-quantum algorithm.
    static X509Certificate2 CertificateWithKey(string keyOid, string issuerOid)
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
                WriteAlgorithm(writer, issuerOid);                      // signature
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
            WriteAlgorithm(writer, issuerOid);                          // signatureAlgorithm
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
