// The walks over a signed file's objects that judge later changes share one budget (7.19.0): a file whose shape makes
// them walk the same objects again and again is not judged. Original fixtures, self-signed identities; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class SignatureWalkLimitTests
{
    // A signature locks every field, and every field's appearance draws one chain of form XObjects: the objects a locked
    // field protects are walked for each field, so the check costs fields x chain. Up to 7.18.1 nothing bounded the
    // total: 1,500 fields and a chain of 1,500 took tens of millions of steps for a file of 3,000 objects, and the
    // signature was Valid. Now the signature is not Valid, and a save in Append mode is refused, with the reason.
    [Fact]
    public async Task A_signed_file_whose_check_walks_too_far_is_not_valid()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(LockedFieldsDrawingOneChain(1500, 1500), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.Equal(PdfSignatureStatus.Indeterminate, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("steps", StringComparison.Ordinal));
    }

    [Fact]
    public void An_append_save_whose_check_walks_too_far_is_refused()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(LockedFieldsDrawingOneChain(1500, 1500), certificate, "approval");
        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append);
        document.Info.Title = "Later";

        var exception = Assert.Throws<PdfReaderException>(() => document.Save(new MemoryStream()));

        Assert.Contains("steps", exception.Message, StringComparison.Ordinal);
    }

    // The same shape, small: judged as before.
    [Fact]
    public async Task A_small_file_of_the_same_shape_is_judged()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(LockedFieldsDrawingOneChain(40, 40), certificate, "approval");
        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append);
        document.Info.Title = "Later";
        using var output = new MemoryStream();
        document.Save(output);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(output.ToArray(), new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.Equal(PdfSignatureStatus.Valid, result.Status);
    }

    // An empty signature field "approval" whose /Lock locks every field, and text fields whose appearance (one stream for
    // all) draws the first of a chain of form XObjects, each drawing the next.
    static byte[] LockedFieldsDrawingOneChain(int fields, int chain)
    {
        const int firstField = 6;
        int appearance = firstField + fields;
        int firstLink = appearance + 1;
        var fieldList = string.Join(" ", Enumerable.Range(firstField, fields).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R {fieldList}] /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Annots [4 0 R {fieldList}] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P 3 0 R /Lock << /Type /SigFieldLock /Action /All >> >>",
            "<< /Length 0 >>\nstream\n\nendstream",
        };
        for (int index = 0; index < fields; index++)
            objects.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (f{index}) /V (x) /Rect [300 300 400 320] /P 3 0 R /AP << /N {appearance} 0 R >> >>");
        objects.Add($"<< /Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /XObject << /L {firstLink} 0 R >> >> /Length 5 >>\nstream\n/L Do\nendstream");
        for (int index = 0; index < chain; index++)
        {
            var next = index + 1 < chain ? $" /Resources << /XObject << /L {firstLink + index + 1} 0 R >> >>" : "";
            objects.Add($"<< /Type /XObject /Subtype /Form /BBox [0 0 1 1]{next} /Length 0 >>\nstream\n\nendstream");
        }
        return TestPdf.Create(objects.ToArray());
    }

    static byte[] SignExisting(byte[] pdf, X509Certificate2 certificate, string fieldName)
    {
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Append);
        DigitalSignatureHandler.ForDocument(document, new PdfSharpDefaultSigner(certificate, PdfMessageDigestType.SHA256),
            new DigitalSignatureOptions { FieldName = fieldName });
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    // An incremental update written by hand: a new document information dictionary (ISO 32000-1 7.5.6).
    static byte[] AppendInformationUpdate(byte[] pdf, string title)
    {
        var text = TestPdf.Latin1.GetString(pdf);
        int number = int.Parse(Regex.Matches(text, @"/Size\s+(\d+)").Last().Groups[1].Value);
        var startXref = Regex.Matches(text, @"startxref\s+(\d+)").Last().Groups[1].Value;
        var root = Regex.Matches(text, @"/Root\s+(\d+\s+\d+\s+R)").Last().Groups[1].Value;
        var update = new StringBuilder("\n");
        int offset = pdf.Length + update.Length;
        update.Append($"{number} 0 obj\n<< /Title ({title}) >>\nendobj\n");
        int xref = pdf.Length + update.Length;
        update.Append($"xref\n{number} 1\n{offset:D10} 00000 n\r\n");
        update.Append($"trailer\n<< /Size {number + 1} /Root {root} /Info {number} 0 R /Prev {startXref} >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.Concat(Encoding.ASCII.GetBytes(update.ToString())).ToArray();
    }

    static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FreePDF walk limit test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
#endif
