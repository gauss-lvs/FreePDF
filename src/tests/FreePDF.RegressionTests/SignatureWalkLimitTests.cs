// The walks over a signed file's objects that judge later changes share one budget (7.19.0): a file whose shape makes
// them walk the same objects again and again is not judged, and a large ordinary form is. Original fixtures, self-signed
// identities; MIT, see LICENSE.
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
    // A signed file whose page tree is one chain of 1,000 nodes with 1,000 pages below the last, and no node but the root
    // gives the attributes a page inherits: each page looks each of them up through the whole chain, so the check costs
    // pages x depth, about 8 million steps for a file of 2,000 objects. Up to 7.18.1 each page looked up at most 1,000
    // nodes and nothing bounded the total. Now the signature is not Valid, and a save in Append mode is refused, with the
    // reason. Page trees that producers write are a few levels deep.
    [Fact]
    public async Task A_signed_file_whose_check_walks_too_far_is_not_valid()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(PagesUnderOneChain(1000, 1000), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.Equal(PdfSignatureStatus.Indeterminate, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("steps", StringComparison.Ordinal));
    }

    [Fact]
    public void An_append_save_whose_check_walks_too_far_is_refused()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(PagesUnderOneChain(1000, 1000), certificate, "approval");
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
        var signed = SignExisting(PagesUnderOneChain(40, 40), certificate, "approval");
        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append);
        document.Info.Title = "Later";
        using var output = new MemoryStream();
        document.Save(output);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(output.ToArray(), new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.Equal(PdfSignatureStatus.Valid, result.Status);
    }

    // A signature locks every field of a form whose 400 fields each draw their value with one font, a Type0 font whose /W
    // lists 30,000 widths, as a fully embedded CJK font may. What a locked field protects reaches the font; walked again
    // for each field, that is 12 million steps, more than the budget. Each object is walked once for all the fields.
    [Fact]
    public async Task A_large_locked_form_whose_fields_share_one_large_font_is_judged()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(LockedFieldsSharingOneFont(400, 30_000), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    [Fact]
    public void An_append_save_of_a_large_locked_form_whose_fields_share_one_large_font_is_written()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(LockedFieldsSharingOneFont(400, 30_000), certificate, "approval");
        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append);
        document.Info.Title = "Later";
        using var output = new MemoryStream();

        document.Save(output);

        Assert.True(output.Length > signed.Length);
    }

    // The empty signature field "approval" whose /Lock locks every field, and text fields that each have an appearance of
    // their own drawing with one Type0 font; its CIDFont lists `widths` widths in /W, one for each CID.
    static byte[] LockedFieldsSharingOneFont(int fields, int widths)
    {
        const int firstField = 9;
        int firstAppearance = firstField + fields;
        var fieldList = string.Join(" ", Enumerable.Range(firstField, fields).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R {fieldList}] /DA (/F1 10 Tf 0 g) /DR << /Font << /F1 6 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Annots [4 0 R {fieldList}] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P 3 0 R /Lock << /Type /SigFieldLock /Action /All >> >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            "<< /Type /Font /Subtype /Type0 /BaseFont /Wide /Encoding /Identity-H /DescendantFonts [7 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Wide /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/FontDescriptor 8 0 R /DW 1000 /W [0 [{string.Join(" ", Enumerable.Repeat("1000", widths))}]] >>",
            "<< /Type /FontDescriptor /FontName /Wide /Flags 4 /FontBBox [0 -200 1000 800] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>",
        };
        for (int index = 0; index < fields; index++)
        {
            objects.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (f{index}) /V (x) /DA (/F1 10 Tf 0 g) /Rect [300 300 400 320] /P 3 0 R " +
                $"/AP << /N {firstAppearance + index} 0 R >> >>");
        }
        const string content = "/Tx BMC BT /F1 10 Tf 2 5 Td <0001> Tj ET EMC";
        for (int index = 0; index < fields; index++)
        {
            objects.Add($"<< /Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /Font << /F1 6 0 R >> >> /Length {content.Length} >>\n" +
                $"stream\n{content}\nendstream");
        }
        return TestPdf.Create(objects.ToArray());
    }

    // The empty signature field "approval" on the first page, whose /Lock locks every field (so that an Append save is
    // checked too), and a page tree whose root has one kid, the first of a chain of `depth` nodes, each the only kid of
    // the one above, with `pages` pages below the last. Only the root gives a /MediaBox.
    static byte[] PagesUnderOneChain(int depth, int pages)
    {
        const int firstNode = 5;
        int lastNode = firstNode + depth - 1, firstPage = lastNode + 1;
        var pageList = string.Join(" ", Enumerable.Range(firstPage, pages).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/Helv 0 Tf 0 g) >> >>",
            $"<< /Type /Pages /Kids [{firstNode} 0 R] /Count {pages} /MediaBox [0 0 612 792] >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P {firstPage} 0 R /Lock << /Type /SigFieldLock /Action /All >> >>",
        };
        for (int number = firstNode; number <= lastNode; number++)
        {
            var parent = number == firstNode ? 2 : number - 1;
            var kids = number < lastNode ? $"{number + 1} 0 R" : pageList;
            objects.Add($"<< /Type /Pages /Parent {parent} 0 R /Kids [{kids}] /Count {pages} >>");
        }
        for (int index = 0; index < pages; index++)
        {
            var annotations = index == 0 ? " /Annots [4 0 R]" : "";
            objects.Add($"<< /Type /Page /Parent {lastNode} 0 R /Contents 3 0 R{annotations} >>");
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
