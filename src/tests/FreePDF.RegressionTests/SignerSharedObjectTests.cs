// What FreePDF's signer keeps of a file whose objects have two roles, or whose form has an odd /SigFlags (7.19.1).
// Original fixtures, self-signed identities; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class SignerSharedObjectTests
{
    static string Stream(string entries, string data) => $"<< {entries}/Length {data.Length} >>\nstream\n{data}\nendstream";

    // An array that is the page's /MediaBox and also its /Annots: a viewer reads the box from it and finds no
    // annotation in it. Opening dropped the numbers from the page's annotations, in the array itself, and signing then
    // wrote that array as [sig 0 R], so the page lost its box.
    [Fact]
    public async Task Signing_keeps_a_page_box_that_is_also_the_annots_array()
    {
        var pdf = TestPdf.Create(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox 4 0 R /Annots 4 0 R >>",
            "[0 0 240 200]",
        ]);

        var signed = Sign(pdf, null);

        Assert.Equal([0.0, 0, 240, 200], DirectAnnotationTests.FileMediaBox(signed));
        using (var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Import))
        {
            Assert.Equal(1, document.Pages[0].Annotations.Count);
            Assert.Equal("/Widget", document.Pages[0].Annotations[0].Elements.GetName("/Subtype"));
        }
        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(signed, new PdfSignatureVerificationOptions { TrustedRoots = [Certificate.Value] }));
        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    // A bookmark that a text widget also lists as an appearance (/AP /R). Certifying the file gave the catalog a new,
    // empty /Outlines, so the bookmarks were gone.
    [Fact]
    public async Task Certifying_keeps_a_bookmark_that_is_also_a_widget_appearance()
    {
        var pdf = TestPdf.Create(
        [
            "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R /AcroForm << /Fields [7 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [7 0 R] >>",
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 100 50] ", ""),
            "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>",
            "<< /Title (Chapter) /Parent 5 0 R /Dest [3 0 R /Fit] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /Rect [300 300 400 350] /P 3 0 R /AP << /N 4 0 R /R 6 0 R >> >>",
        ]);

        var signed = Sign(pdf, PdfCertificationLevel.FormFilling);

        using (var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Import))
        {
            var outlines = document.Catalog.Elements.GetDictionary("/Outlines");
            var first = outlines?.Elements.GetDictionary("/First");
            Assert.Equal("Chapter", first?.Elements.GetString("/Title"));
        }
        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(signed, new PdfSignatureVerificationOptions { TrustedRoots = [Certificate.Value] }));
        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    // A form whose /SigFlags is null, or not a number: signing threw while it read the flags. Such a value counts as 0.
    // A number that lacks SignaturesExist or AppendOnly (4, 5) kept it missing, because only values below 3 were raised.
    [Theory]
    [InlineData("null", 3)]
    [InlineData("(3)", 3)]
    [InlineData("/Three", 3)]
    [InlineData("1", 3)]
    [InlineData("4", 7)]
    [InlineData("5", 7)]
    public void Signing_sets_both_signature_flags(string flags, int expected)
    {
        var pdf = TestPdf.Create(
        [
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /SigFlags {flags} >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ]);

        var signed = Sign(pdf, null);

        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Import);
        Assert.Equal(expected, document.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetInteger("/SigFlags"));
    }

    // A /SigFlags that refers to a number is read as that number: 7 stays 7 and 5 gains AppendOnly. Taking only direct
    // numbers set it to 3, which clears a flag, and a later signature check refuses a cleared flag.
    [Theory]
    [InlineData("7", 7)]
    [InlineData("5", 7)]
    [InlineData("null", 3)]
    public void Signing_reads_signature_flags_that_are_an_object_of_their_own(string flags, int expected)
    {
        var pdf = TestPdf.Create(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /SigFlags 4 0 R >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            flags,
        ]);

        var signed = Sign(pdf, null);

        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Import);
        Assert.Equal(expected, document.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetInteger("/SigFlags"));
    }

    static byte[] Sign(byte[] pdf, PdfCertificationLevel? certification)
    {
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Append);
        DigitalSignatureHandler.ForDocument(document, new PdfSharpDefaultSigner(Certificate.Value, PdfMessageDigestType.SHA256),
            new DigitalSignatureOptions { Rectangle = new XRect(36, 36, 160, 40), Certification = certification });
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static readonly Lazy<X509Certificate2> Certificate = new(() =>
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FreePDF signer shared objects", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    });
}
#endif
