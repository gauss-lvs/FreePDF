// The walks over a signed file's objects that judge later changes share one budget (7.19.0): a file whose shape makes
// them walk the same objects again and again is not judged, and a large ordinary form is. Original fixtures, self-signed
// identities; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Diagnostics;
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

        var exception = Assert.Throws<PdfLimitExceededException>(() => document.Save(new MemoryStream()));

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

    // 1,000 pages inherit one direct /Resources dictionary from their page-tree node, whose /Font map names 2,000 fonts,
    // as a template-made document may. Each page draws the same resources; walked again for each page, the map alone is
    // 2 million steps in each revision. Each direct dictionary a page inherits is walked once.
    [Fact]
    public async Task A_signed_file_whose_pages_inherit_large_resources_is_judged()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(PagesInheritingLargeResources(1000, 2000), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    [Fact]
    public void An_append_save_of_a_file_whose_pages_inherit_large_resources_is_written()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(PagesInheritingLargeResources(1000, 2000), certificate, "approval");
        using var document = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append);
        document.Info.Title = "Later";
        using var output = new MemoryStream();

        document.Save(output);

        Assert.True(output.Length > signed.Length);
    }

    // 4,000 check boxes whose /AP /N is one dictionary of 50,000 appearance states. Up to now every widget listed every
    // state again, outside the budget: 200 million steps in each revision, for a file of 1 MB. Each dictionary of states
    // is listed once.
    [Fact]
    public async Task A_form_whose_widgets_share_one_large_dictionary_of_states_is_judged_quickly()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(WidgetsSharingOneStateDictionary(4000, 50_000), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var watch = Stopwatch.StartNew();
        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"The check took {watch.Elapsed}.");
    }

    // The same form, opened: the reader typed the states of a dictionary of states again for each widget that lists it,
    // 200 million lookups (PDFsharp 6.2.4 too). Each dictionary of states is typed once.
    [Fact]
    public void A_form_whose_widgets_share_one_large_dictionary_of_states_opens_quickly()
    {
        var pdf = WidgetsSharingOneStateDictionary(4000, 50_000);

        var watch = Stopwatch.StartNew();
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);

        Assert.Equal(4001, document.Catalog.GetAcroForm()!.Fields.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), $"Opening took {watch.Elapsed}.");
    }

    // 30,000 fields, and a signature field whose /Lock includes 30,000 names none of them has. Up to now each field was
    // matched against every name, outside the budget: 900 million comparisons. The names are looked up.
    [Fact]
    public async Task A_form_with_a_long_list_of_locked_names_is_judged_quickly()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(FieldsAndALongLock(30_000, 30_000), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var watch = Stopwatch.StartNew();
        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"The check took {watch.Elapsed}.");
    }

    // A /Lock whose /Fields lists one string object of 500,000 characters 20,000 times. Each listing hashed the whole
    // string again while the file was opened: 10 billion characters for a file of 640 KB. A name longer than any field
    // name can be is left out, and an object listed again is taken once.
    [Fact]
    public async Task A_lock_that_lists_one_long_name_many_times_is_judged_quickly()
    {
        using var certificate = SelfSigned();
        var signed = SignExisting(ALockListingOneLongName(20_000, 500_000), certificate, "approval");
        var updated = AppendInformationUpdate(signed, "Later");

        var watch = Stopwatch.StartNew();
        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"The check took {watch.Elapsed}.");
    }

    // Signing the field "approval" whose /Lock lists object 5, a string of 100,000 characters, 2,000 times. The signer
    // copied each listing as a string into the signature's FieldMDP reference: 200 MB for a file of 112 KB (from 7.6.0).
    // A name listed by reference stays a reference.
    [Fact]
    public void Signing_a_field_whose_lock_lists_one_long_name_many_times_keeps_the_references()
    {
        using var certificate = SelfSigned();
        var pdf = ALockListingOneLongName(2_000, 100_000);

        var signed = SignExisting(pdf, certificate, "approval");

        Assert.True(signed.Length < pdf.Length + 100_000, $"The signed file has {signed.Length:N0} bytes.");
        var verified = Assert.Single(PdfSignatureVerifier.VerifyAsync(signed, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }).GetAwaiter().GetResult());
        Assert.True(verified.Status == PdfSignatureStatus.Valid, string.Join("; ", verified.Reasons));
    }

    // A text field "f", and the empty signature field "approval" whose /Lock includes object 5, a string of `length`
    // characters, `listed` times.
    static byte[] ALockListingOneLongName(int listed, int length)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 6 0 R] /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P 3 0 R " +
                $"/Lock << /Type /SigFieldLock /Action /Include /Fields [{string.Join(" ", Enumerable.Repeat("5 0 R", listed))}] >> >>",
            $"({new string('n', length)})",
            "<< /FT /Tx /T (f) /V (x) >>",
        };
        return TestPdf.Create(objects.ToArray());
    }

    // The empty signature field "approval" whose /Lock locks every field; `pages` pages below one page-tree node whose
    // direct /Resources has a /Font map of `fonts` fonts.
    static byte[] PagesInheritingLargeResources(int pages, int fonts)
    {
        const int firstFont = 5;
        int firstPage = firstFont + fonts;
        var fontMap = string.Join(" ", Enumerable.Range(0, fonts).Select(n => $"/F{n} {firstFont + n} 0 R"));
        var pageList = string.Join(" ", Enumerable.Range(firstPage, pages).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/Helv 0 Tf 0 g) >> >>",
            $"<< /Type /Pages /Kids [{pageList}] /Count {pages} /MediaBox [0 0 612 792] /Resources << /Font << {fontMap} >> >> >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P {firstPage} 0 R /Lock << /Type /SigFieldLock /Action /All >> >>",
        };
        for (int index = 0; index < fonts; index++)
            objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (int index = 0; index < pages; index++)
        {
            var annotations = index == 0 ? " /Annots [4 0 R]" : "";
            objects.Add($"<< /Type /Page /Parent 2 0 R /Contents 3 0 R{annotations} >>");
        }
        return TestPdf.Create(objects.ToArray());
    }

    // The empty signature field "approval", and `widgets` check boxes on the page whose /AP /N is one indirect dictionary
    // of `states` states, each the same form XObject.
    static byte[] WidgetsSharingOneStateDictionary(int widgets, int states)
    {
        const int firstWidget = 7;
        var widgetList = string.Join(" ", Enumerable.Range(firstWidget, widgets).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R {widgetList}] /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R {widgetList}] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P 3 0 R >>",
            $"<< {string.Join(" ", Enumerable.Range(0, states).Select(n => $"/s{n} 6 0 R"))} >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Length 14 >>\nstream\n0 0 10 10 re f\nendstream",
        };
        for (int index = 0; index < widgets; index++)
        {
            objects.Add($"<< /Type /Annot /Subtype /Widget /FT /Btn /T (b{index}) /Rect [300 300 310 310] /P 3 0 R /AS /s0 " +
                "/AP << /N 5 0 R >> >>");
        }
        return TestPdf.Create(objects.ToArray());
    }

    // `fields` text fields without widgets, and the empty signature field "approval" whose /Lock includes `names` names
    // that no field has.
    static byte[] FieldsAndALongLock(int fields, int names)
    {
        const int firstField = 5;
        var fieldList = string.Join(" ", Enumerable.Range(firstField, fields).Select(n => $"{n} 0 R"));
        var lockNames = string.Join(" ", Enumerable.Range(0, names).Select(n => $"(g{n})"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R {fieldList}] /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Sig /T (approval) /Rect [36 36 196 76] /P 3 0 R " +
                $"/Lock << /Type /SigFieldLock /Action /Include /Fields [{lockNames}] >> >>",
        };
        for (int index = 0; index < fields; index++)
            objects.Add($"<< /FT /Tx /T (f{index}) /V (x) >>");
        return TestPdf.Create(objects.ToArray());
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
