// The verifier with ML-DSA, SLH-DSA and RSASSA-PSS: the signer's chain, its CRLs, the OCSP responses and the time-stamp
// authority all signed with one algorithm. FreePDF's own checks of certificate, CRL and OCSP signatures knew RSA with
// PKCS #1 v1.5 and ECDSA only, so revocation data signed otherwise was "cannot check" and such a B-LT signature never
// became Valid. The ML-DSA and SLH-DSA tests run where the platform has the algorithm. Original test code; MIT, see
// LICENSE.
#if NET8_0_OR_GREATER
using System.Formats.Asn1;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class PostQuantumSignatureTests
{
    public PostQuantumSignatureTests() => TestFonts.Initialize();

    // ===== B-B, B-T and B-LT, all signed with one algorithm =====

    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public Task ML_DSA_signatures_are_valid_at_B_B_B_T_and_B_LT() => LevelsAreValid(TestKeyAlgorithm.MLDsa65);

    [KeyAlgorithmFact(TestKeyAlgorithm.SlhDsaSha2_128s)]
    public Task SLH_DSA_signatures_are_valid_at_B_B_B_T_and_B_LT() => LevelsAreValid(TestKeyAlgorithm.SlhDsaSha2_128s);

    [Fact]
    public Task RSASSA_PSS_signatures_are_valid_at_B_B_B_T_and_B_LT() => LevelsAreValid(TestKeyAlgorithm.RsaPss);

    static async Task LevelsAreValid(TestKeyAlgorithm algorithm)
    {
        using var pki = new TestPki(algorithm: algorithm);
        var bb = Sign(pki, timeStamp: false);
        var bt = Sign(pki, timeStamp: true);
        var lt = await SignLt(pki);

        var b = Assert.Single(await PdfSignatureVerifier.VerifyAsync(bb, Options(pki, PdfRevocationCheck.None)));
        var t = Assert.Single(await PdfSignatureVerifier.VerifyAsync(bt, Options(pki, PdfRevocationCheck.None)));
        var l = Assert.Single(await PdfSignatureVerifier.VerifyAsync(lt, Options(pki, PdfRevocationCheck.Document)));

        Assert.True(b.Status == PdfSignatureStatus.Valid, string.Join(" | ", b.Reasons));
        Assert.Equal(PdfPadesLevel.BaselineB, b.PadesLevel);
        Assert.True(t.Status == PdfSignatureStatus.Valid, string.Join(" | ", t.Reasons));
        Assert.Equal(PdfPadesLevel.BaselineT, t.PadesLevel);
        Assert.True(l.Status == PdfSignatureStatus.Valid, string.Join(" | ", l.Reasons));
        Assert.Equal(PdfPadesLevel.BaselineLT, l.PadesLevel);
        Assert.Equal(PdfRevocationStatus.Good, l.Revocation);
    }

    // ===== One changed byte =====

    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public Task An_ML_DSA_signature_with_one_byte_changed_is_invalid() => ChangedSignatureIsInvalid(TestKeyAlgorithm.MLDsa65);

    [KeyAlgorithmFact(TestKeyAlgorithm.SlhDsaSha2_128s)]
    public Task An_SLH_DSA_signature_with_one_byte_changed_is_invalid() => ChangedSignatureIsInvalid(TestKeyAlgorithm.SlhDsaSha2_128s);

    static async Task ChangedSignatureIsInvalid(TestKeyAlgorithm algorithm)
    {
        using var pki = new TestPki(algorithm: algorithm);
        var changed = PostQuantumFixtureTests.ChangeSignatureValue(Sign(pki, timeStamp: false));

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(changed, Options(pki, PdfRevocationCheck.None)));

        Assert.Equal(PdfSignatureStatus.Invalid, result.Status);
    }

    // A CRL (for the signer) or an OCSP response (for the signer and the authority) signed with the algorithm: used when
    // its signature verifies, not used when one byte of the signature is changed. The other answers in the DSS are good.

    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public Task An_ML_DSA_CRL_is_used_only_when_its_signature_verifies() => CrlIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.MLDsa65);

    [KeyAlgorithmFact(TestKeyAlgorithm.SlhDsaSha2_128s)]
    public Task An_SLH_DSA_CRL_is_used_only_when_its_signature_verifies() => CrlIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.SlhDsaSha2_128s);

    [Fact]
    public Task An_RSASSA_PSS_CRL_is_used_only_when_its_signature_verifies() => CrlIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.RsaPss);

    static async Task CrlIsUsedOnlyWhenItVerifies(TestKeyAlgorithm algorithm)
    {
        using var pki = new TestPki(algorithm: algorithm);
        var bt = Sign(pki, timeStamp: true);
        var rootCrl = pki.Crl(pki.Root);
        var authority = pki.OcspResponseFor(pki.TimeStampAuthority, pki.Intermediate);
        var crl = pki.Crl(pki.Intermediate);

        var intact = Assert.Single(await PdfSignatureVerifier.VerifyAsync(WithDss(pki, bt, [authority], [rootCrl, crl]),
            Options(pki, PdfRevocationCheck.Document)));
        var changed = Assert.Single(await PdfSignatureVerifier.VerifyAsync(WithDss(pki, bt, [authority], [rootCrl, ChangeSignature(crl)]),
            Options(pki, PdfRevocationCheck.Document)));

        Assert.True(intact.Status == PdfSignatureStatus.Valid, string.Join(" | ", intact.Reasons));
        Assert.Equal(PdfRevocationStatus.Good, intact.Revocation);
        Assert.NotEqual(PdfRevocationStatus.Good, changed.Revocation);
        Assert.NotEqual(PdfSignatureStatus.Valid, changed.Status);
    }

    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public Task An_ML_DSA_OCSP_response_is_used_only_when_its_signature_verifies() => OcspIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.MLDsa65, delegated: false);

    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public Task An_ML_DSA_delegated_responder_is_used_only_when_its_signature_verifies() => OcspIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.MLDsa65, delegated: true);

    [KeyAlgorithmFact(TestKeyAlgorithm.SlhDsaSha2_128s)]
    public Task An_SLH_DSA_OCSP_response_is_used_only_when_its_signature_verifies() => OcspIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.SlhDsaSha2_128s, delegated: true);

    [Fact]
    public Task An_RSASSA_PSS_OCSP_response_is_used_only_when_its_signature_verifies() => OcspIsUsedOnlyWhenItVerifies(TestKeyAlgorithm.RsaPss, delegated: true);

    // delegated: a responder certificate the CA signed with the algorithm signs the responses, so FreePDF checks that
    // certificate's signature too.
    static async Task OcspIsUsedOnlyWhenItVerifies(TestKeyAlgorithm algorithm, bool delegated)
    {
        using var pki = new TestPki(algorithm: algorithm);
        if (delegated)
            pki.Responder = TestPki.OcspResponder.Delegated;
        var bt = Sign(pki, timeStamp: true);
        var rootCrl = pki.Crl(pki.Root);
        var authority = pki.OcspResponseFor(pki.TimeStampAuthority, pki.Intermediate);
        var signer = pki.OcspResponseFor(pki.Signer, pki.Intermediate);

        var intact = Assert.Single(await PdfSignatureVerifier.VerifyAsync(WithDss(pki, bt, [authority, signer], [rootCrl]),
            Options(pki, PdfRevocationCheck.Document)));
        var changed = Assert.Single(await PdfSignatureVerifier.VerifyAsync(WithDss(pki, bt, [authority, ChangeOcspSignature(signer)], [rootCrl]),
            Options(pki, PdfRevocationCheck.Document)));

        Assert.True(intact.Status == PdfSignatureStatus.Valid, string.Join(" | ", intact.Reasons));
        Assert.Equal(PdfRevocationStatus.Good, intact.Revocation);
        Assert.NotEqual(PdfRevocationStatus.Good, changed.Revocation);
        Assert.NotEqual(PdfSignatureStatus.Valid, changed.Status);
    }

    // RFC 9881: an ML-DSA public key has no parameters. Responses from a responder certificate whose key has NULL
    // parameters are not used, though the CA signed that certificate and the responses verify with the raw key.
    [KeyAlgorithmFact(TestKeyAlgorithm.MLDsa65)]
    public async Task An_OCSP_response_from_an_ML_DSA_key_with_parameters_is_not_used()
    {
        using var pki = new TestPki(algorithm: TestKeyAlgorithm.MLDsa65) { Responder = TestPki.OcspResponder.DelegatedWithKeyParameters };
        var bt = Sign(pki, timeStamp: true);
        var rootCrl = pki.Crl(pki.Root);
        var authority = pki.OcspResponseFor(pki.TimeStampAuthority, pki.Intermediate);
        var signer = pki.OcspResponseFor(pki.Signer, pki.Intermediate);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(WithDss(pki, bt, [authority, signer], [rootCrl]),
            Options(pki, PdfRevocationCheck.Document)));

        Assert.NotEqual(PdfRevocationStatus.Good, result.Revocation);
        Assert.NotEqual(PdfSignatureStatus.Valid, result.Status);
    }

    // ===== RSASSA-PSS parameters .NET does not verify =====

    // A CRL's outer signatureAlgorithm is not signed. Written again with the same RSASSA-PSS parameters the CRL is used;
    // with a value RFC 4055 does not allow after a field (in hashAlgorithm, in the MGF1 identifier, in saltLength, or
    // after the parameters), it is not.
    [Theory]
    [InlineData(PssExtra.Hash)]
    [InlineData(PssExtra.Mask)]
    [InlineData(PssExtra.Salt)]
    [InlineData(PssExtra.Identifier)]
    public async Task A_CRL_whose_RSASSA_PSS_parameters_carry_extra_data_is_not_used(PssExtra where)
    {
        using var pki = new TestPki(algorithm: TestKeyAlgorithm.RsaPss);
        var bt = Sign(pki, timeStamp: true);
        var rootCrl = pki.Crl(pki.Root);
        var authority = pki.OcspResponseFor(pki.TimeStampAuthority, pki.Intermediate);
        var crl = pki.Crl(pki.Intermediate);

        var rewritten = Assert.Single(await PdfSignatureVerifier.VerifyAsync(
            WithDss(pki, bt, [authority], [rootCrl, WithOuterAlgorithm(crl, PssSha256(PssExtra.None))]), Options(pki, PdfRevocationCheck.Document)));
        var extra = Assert.Single(await PdfSignatureVerifier.VerifyAsync(
            WithDss(pki, bt, [authority], [rootCrl, WithOuterAlgorithm(crl, PssSha256(where))]), Options(pki, PdfRevocationCheck.Document)));

        Assert.Equal(PdfRevocationStatus.Good, rewritten.Revocation);
        Assert.NotEqual(PdfRevocationStatus.Good, extra.Revocation);
        Assert.NotEqual(PdfSignatureStatus.Valid, extra.Status);
    }

    public enum PssExtra { None, Hash, Mask, Salt, Identifier }

    // RSASSA-PSS with SHA-256, MGF1 with SHA-256 and a 32-byte salt, with INTEGER 64 added where asked: after the hash
    // AlgorithmIdentifier in hashAlgorithm, after the MGF1 AlgorithmIdentifier in maskGenAlgorithm, after the 32 in
    // saltLength, or after the parameters.
    static byte[] PssSha256(PssExtra extra)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.1.10");
            using (writer.PushSequence())
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                        writer.WriteNull();
                    }
                    if (extra == PssExtra.Hash)
                        writer.WriteInteger(64);
                }
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("1.2.840.113549.1.1.8");
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                            writer.WriteNull();
                        }
                    }
                    if (extra == PssExtra.Mask)
                        writer.WriteInteger(64);
                }
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, true)))
                {
                    writer.WriteInteger(32);
                    if (extra == PssExtra.Salt)
                        writer.WriteInteger(64);
                }
            }
            if (extra == PssExtra.Identifier)
                writer.WriteInteger(64);
        }
        return writer.Encode();
    }

    // The CRL with another outer signatureAlgorithm; the signature covers tbsCertList only.
    static byte[] WithOuterAlgorithm(byte[] crl, byte[] algorithm)
    {
        var outer = new AsnReader(crl, AsnEncodingRules.DER).ReadSequence();
        var tbs = outer.ReadEncodedValue();
        outer.ReadEncodedValue();
        var signature = outer.ReadEncodedValue();
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteEncodedValue(tbs.Span);
            writer.WriteEncodedValue(algorithm);
            writer.WriteEncodedValue(signature.Span);
        }
        return writer.Encode();
    }

    // A CRL signed with RSASSA-PSS whose salt is not as long as the hash: .NET checks only that salt length, so such a
    // CRL is "cannot check", not good and not broken.
    [Fact]
    public async Task A_CRL_with_another_RSASSA_PSS_salt_length_is_not_used()
    {
        using var pki = new TestPki(algorithm: TestKeyAlgorithm.RsaPss);
        var bt = Sign(pki, timeStamp: true);
        var rootCrl = pki.Crl(pki.Root);
        var authority = pki.OcspResponseFor(pki.TimeStampAuthority, pki.Intermediate);
        pki.UnverifiablePss = true;
        var crl = pki.Crl(pki.Intermediate);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(WithDss(pki, bt, [authority], [rootCrl, crl]),
            Options(pki, PdfRevocationCheck.Document)));

        Assert.Equal(PdfRevocationStatus.Unknown, result.Revocation);
        Assert.Equal(PdfSignatureStatus.Indeterminate, result.Status);
    }

    // ===== Helpers =====

    static PdfSignatureVerificationOptions Options(TestPki pki, PdfRevocationCheck revocation) => new()
    {
        TrustedRoots = [pki.Root],
        Revocation = revocation,
        Online = new PdfValidationDataOptions { ExtraCertificates = [pki.Intermediate] },
    };

    // A PAdES signature with SHA-512 (RFC 9882 and RFC 9814 have it for ML-DSA and SLH-DSA), time-stamped by the PKI's
    // authority when asked. An SLH-DSA token (its certificate and signature, about 16 KB) needs more than the signer's
    // usual reserve.
    static byte[] Sign(TestPki pki, bool timeStamp)
    {
        using var authority = new TestTimeStampAuthority(null, pki.TimeStampAuthority);
        var signer = new PdfSharpDefaultSigner(pki.Signer, PdfMessageDigestType.SHA512)
        {
            Format = PdfSignatureFormat.Pades,
            TimeStampClient = timeStamp ? authority.RespondAsync : null,
            TimeStampReserve = 32768,
        };
        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var gfx = XGraphics.FromPdfPage(page))
            gfx.DrawString("Post-quantum verifier test", new XFont("FreePDF Synthetic", 12), XBrushes.Black, 36, 100);
        DigitalSignatureHandler.ForDocument(document, signer,
            new DigitalSignatureOptions { Rectangle = new XRect(36, 36, 160, 40), Reason = "Test" });
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    // B-T with the DSS from AddValidationDataAsync: B-LT.
    static async Task<byte[]> SignLt(TestPki pki)
    {
        var bt = Sign(pki, timeStamp: true);
        using var client = pki.CreateClient();
        using var document = PdfReader.Open(new MemoryStream(bt), PdfDocumentOpenMode.Append);
        await PdfDocumentSecurityStore.AddValidationDataAsync(document,
            new PdfValidationDataOptions { HttpClient = client, ExtraCertificates = [pki.Root, pki.Intermediate] });
        using var output = new MemoryStream();
        await document.SaveAsync(output);
        return output.ToArray();
    }

    // The signed file with a DSS: the intermediate and root certificates, the responder's when there is one, and the given
    // OCSP responses and CRLs.
    static byte[] WithDss(TestPki pki, byte[] signed, byte[][] ocspResponses, byte[][] crls)
    {
        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append);
        PdfDocumentSecurityStore.Add(document, [pki.Intermediate.RawData, pki.Root.RawData], ocspResponses: ocspResponses, crls: crls);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    // A CRL (or a certificate) with one byte of its signature value changed: the last field of the outer SEQUENCE.
    static byte[] ChangeSignature(byte[] signed)
    {
        var copy = (byte[])signed.Clone();
        copy[^5] ^= 0x01;
        return copy;
    }

    // An OCSP response with one byte of its BasicOCSPResponse signature changed.
    static byte[] ChangeOcspSignature(byte[] response)
    {
        var outer = new AsnReader(response, AsnEncodingRules.DER).ReadSequence();
        outer.ReadEnumeratedBytes();
        var bytes = outer.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
        bytes.ReadObjectIdentifier();
        var basic = new AsnReader(bytes.ReadOctetString(), AsnEncodingRules.DER).ReadSequence();
        basic.ReadEncodedValue();                                       // tbsResponseData
        basic.ReadEncodedValue();                                       // signatureAlgorithm
        var signature = basic.ReadEncodedValue();                       // signature BIT STRING
        // The BIT STRING's last byte, found in the whole response by its content.
        int at = IndexOf(response, signature.ToArray()) + signature.Length - 1;
        var copy = (byte[])response.Clone();
        copy[at] ^= 0x01;
        return copy;
    }

    static int IndexOf(byte[] data, byte[] part)
    {
        for (int i = 0; i + part.Length <= data.Length; i++)
        {
            if (data.AsSpan(i, part.Length).SequenceEqual(part))
                return i;
        }
        throw new InvalidOperationException("Not found.");
    }

    // A B-B signature for Assets/PostQuantum, with the intermediate, the root and their CRLs in the DSS. The CRLs are
    // current until the CAs expire (2036), like the certificates, so the file checks the same for years.
    // A document time-stamp by the PKI's authority, with the intermediate and the root in the DSS, for Assets/PostQuantum.
    internal static byte[] DocumentTimeStampForFixture(TestPki pki)
    {
        using var authority = new TestTimeStampAuthority(null, pki.TimeStampAuthority);
        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var gfx = XGraphics.FromPdfPage(page))
            gfx.DrawString("Post-quantum document time-stamp", new XFont("FreePDF Synthetic", 12), XBrushes.Black, 36, 100);
        DigitalSignatureHandler.ForDocument(document,
            new PdfTimeStampSigner(authority.RespondAsync, PdfMessageDigestType.SHA512) { TimeStampReserve = 32768 }, new DigitalSignatureOptions());
        using var output = new MemoryStream();
        document.Save(output);
        return WithDss(pki, output.ToArray(), [], []);
    }

    internal static byte[] SignForFixture(TestPki pki)
    {
        pki.CrlValidUntil = new DateTimeOffset(2036, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var signed = Sign(pki, timeStamp: false);
        return WithDss(pki, signed, [], [pki.Crl(pki.Root), pki.Crl(pki.Intermediate)]);
    }
}
#endif
