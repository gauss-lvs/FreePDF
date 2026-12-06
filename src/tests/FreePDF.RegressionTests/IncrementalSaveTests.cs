// Saving in Append mode: the original bytes stay unchanged and one incremental update holds the changes, so
// existing signatures stay valid. Original fixtures and a self-signed test identity; MIT, see LICENSE.
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using FreePDF.Lab.Fixtures;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Security;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class IncrementalSaveTests
{
    const string Id = "/ID [<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>]";

    static byte[] Classic() => TestPdf.Create(new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Contents 4 0 R >>",
        "<< /Length 25 >>\nstream\n0 1 0 rg 20 20 80 60 re f\nendstream",
        "<< /Title (Original title) /Producer (Original producer) >>",
    }, _ => "/Info 5 0 R " + Id);

    static byte[] Save(byte[] original, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Append);
        change(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static string Update(byte[] original, byte[] result)
    {
        Assert.True(result.Length > original.Length);
        Assert.Equal(original, result.Take(original.Length).ToArray());
        return TestPdf.Latin1.GetString(result, original.Length, result.Length - original.Length);
    }

    static int[] WrittenObjects(string update)
        => Regex.Matches(update, @"(?m)^(\d+) \d+ obj\b").Cast<Match>().Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();

    static long StartXRef(byte[] file)
    {
        var text = TestPdf.Latin1.GetString(file);
        var match = Regex.Match(text.Substring(text.LastIndexOf("startxref", StringComparison.Ordinal)), @"startxref\s+(\d+)");
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Changes_are_appended_after_the_unchanged_original()
    {
        var original = Classic();
        var result = Save(original, document => document.Pages[0].Elements.SetName("/Marker", "/Changed"));

        var update = Update(original, result);
        Assert.Equal(new[] { 3, 5 }, WrittenObjects(update));
        Assert.Contains("\nxref\n", update);
        Assert.Contains($"/Prev {StartXRef(original)}", update);
        Assert.DoesNotContain("%PDF-", update);
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal("/Changed", reopened.Pages[0].Elements.GetName("/Marker"));
        Assert.Equal(3, reopened.Pages[0].Reference!.ObjectNumber);
        Assert.Equal("Original title", reopened.Info.Title);
        Assert.NotNull(reopened.Info.ModificationDate);
    }

    [Fact]
    public void An_unchanged_document_is_saved_as_it_was()
    {
        var original = Classic();
        Assert.Equal(original, Save(original, _ => { }));
    }

    public static IEnumerable<object[]> Fixtures => ReadFixtures.Names;

    // Reading a file through the classes for pages, annotations and bookmarks changes no object either, whatever kinds
    // of objects it has: each fixture is saved as it was.
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void A_file_that_is_only_read_is_saved_as_it_was(string name)
    {
        var original = ReadFixtures.Get(name);
        var result = Save(original, document =>
        {
            foreach (var page in document.Pages)
            {
                _ = page.MediaBox;
                _ = page.Rotate;
                if (!page.HasAnnotations)
                    continue;
                for (int index = 0; index < page.Annotations.Count; index++)
                {
                    var annotation = page.Annotations[index];
                    _ = annotation.Rectangle;
                }
            }
            if (document.Internals.Catalog.Elements.ContainsKey("/Outlines"))
                ReadTitles(document.Outlines);
        });

        if (result.Length > original.Length)
            Assert.Fail("Reading the file made the save write objects " + string.Join(", ", WrittenObjects(Update(original, result))) + ":\n" + Update(original, result));
        Assert.Equal(original, result);

        static void ReadTitles(PdfOutlineCollection outlines)
        {
            foreach (var outline in outlines)
            {
                _ = outline.Title;
                ReadTitles(outline.Outlines);
            }
        }
    }

    // Reading what a file may not have is no change either: the bookmarks, the viewer preferences, the form and each
    // field's kids, a page's annotations and an annotation's text. Each getter created the entry it read (an empty
    // /Outlines, /ViewerPreferences, /AcroForm, /Kids, /Annots or /Contents), so the save wrote the objects that
    // hold them; on a signed file the update then changed the catalog or the signature field.
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Reading_what_a_file_may_not_have_is_no_change(string name)
    {
        var original = ReadFixtures.Get(name);
        var result = Save(original, ReadEverything);

        if (result.Length > original.Length)
            Assert.Fail("Reading the file made the save write objects " + string.Join(", ", WrittenObjects(Update(original, result))) + ":\n" + Update(original, result));
        Assert.Equal(original, result);
    }

    // A page whose content stream has a filter: reading PdfPage.Contents decoded the stream in place and removed its
    // /Filter, so the save wrote the stream again, decoded. On a certified file the save refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reading_the_content_of_a_page_with_a_filtered_stream_is_no_change(bool array)
    {
        var original = FilteredContent(array);

        var result = Save(original, document => _ = document.Pages[0].Contents.Elements.Count);

        if (result.Length > original.Length)
            Assert.Fail("Reading the content made the save write objects " + string.Join(", ", WrittenObjects(Update(original, result))));
        Assert.Equal(original, result);
    }

    const string FilteredText = "0 1 0 rg 20 20 80 60 re f";

    static byte[] FilteredContent(bool array = false, string filter = "/ASCIIHexDecode")
    {
        return FilteredContent(array, $"/Filter {filter}", FilteredHex);
    }

    static byte[] FilteredContent(bool array, string filterEntries, string data, params string[] more) => TestPdf.Create(new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Contents {(array ? "[4 0 R]" : "4 0 R")} >>",
        $"<< {filterEntries} /Length {data.Length} >>\nstream\n{data}\nendstream",
    }.Concat(more).ToArray());

    static byte[] SaveModified(byte[] original, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Modify);
        change(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static PdfDictionary ReadContent(PdfDocument document)
        => (PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)document.Pages[0].Contents.Elements[0]).Value;

    static PdfDictionary ContentStream(PdfDocument document)
        => (PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)document.Pages[0].Elements["/Contents"]!).Value;

    static string SavedContent(byte[] file)
    {
        using var reopened = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Import);
        return TestPdf.Latin1.GetString(ContentStream(reopened).Stream!.UnfilteredValue);
    }

    static readonly string FilteredHex = string.Concat(TestPdf.Latin1.GetBytes(FilteredText).Select(b => b.ToString("X2"))) + ">";

    // The text, PNG Up predictor with 5 columns, zlib, as hexadecimal: the predictor bytes are not content.
    const string PredictedText = "789C63325030543060FA1064C6C0C424B0EEB4C03B260E81776C024C2F9C5C5F9901006F370888>";

    // A caller that changes the dictionary of a filtered content stream after reading it gets the stream written as it
    // left it, decoded and with the caller's entry: the encoding is put back only on a stream nobody changed.
    [Fact]
    public void A_filtered_content_stream_whose_dictionary_changed_after_reading_is_written_as_changed()
    {
        var original = FilteredContent(false, "/Filter [/ASCIIHexDecode /FlateDecode] /DecodeParms [null << /Predictor 12 /Columns 5 >>]", PredictedText);

        var result = Save(original, document =>
        {
            var content = ReadContent(document);
            Assert.Equal(FilteredText, TestPdf.Latin1.GetString(content.Stream!.Value));
            content.Elements.SetInteger("/FreePDFTest", 1);
        });

        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        var saved = ContentStream(reopened);
        Assert.Null(saved.Elements["/Filter"]);
        Assert.Null(saved.Elements["/DecodeParms"]);
        Assert.Equal(1, saved.Elements.GetInteger("/FreePDFTest"));
        Assert.Equal(FilteredText, TestPdf.Latin1.GetString(saved.Stream!.Value));
    }

    // A content stream that leads to a large value keeps nothing to put back: each stream that referred to the same large
    // string kept its own text of it.
    [Fact]
    public void A_content_stream_that_leads_to_a_large_value_keeps_nothing_to_put_back()
    {
        var original = FilteredContent(false, "/Filter /ASCIIHexDecode /ZZPrivate 5 0 R", FilteredHex, "(" + new string('a', 70_000) + ")");
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Modify);

        var content = ReadContent(document);

        var asRead = typeof(PdfSharp.Pdf.Advanced.PdfContent).GetField("_asRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.Null(asRead.GetValue(content));
    }

    // Pages whose filtered content streams lead to one value that they share.
    static byte[] PagesSharingAValue(int pages, string value)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(3, pages).Select(number => $"{number} 0 R"))}] /Count {pages} >>",
        };
        for (int index = 0; index < pages; index++)
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Contents {3 + pages + index} 0 R >>");
        for (int index = 0; index < pages; index++)
            objects.Add($"<< /Filter /ASCIIHexDecode /ZZPrivate {3 + 2 * pages} 0 R /Length {FilteredHex.Length} >>\nstream\n{FilteredHex}\nendstream");
        objects.Add(value);
        return TestPdf.Create(objects.ToArray());
    }

#if NET8_0_OR_GREATER
    // Each content stream wrote the whole shared value out as text before the limit stopped it, so reading many pages
    // cost the value's size many times over.
    [Fact]
    public void Content_streams_that_lead_to_one_large_value_do_not_each_write_it_out()
    {
        const int pages = 40;
        var original = PagesSharingAValue(pages, "(" + new string('a', 2_000_000) + ")");
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Modify);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < pages; index++)
            _ = ((PdfSharp.Pdf.Advanced.PdfReference)document.Pages[index].Contents.Elements[0]).Value;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 50_000_000, $"{allocated / 1_000_000} MB allocated");
    }
#endif

    // An array element adds one character only when it is an empty literal, so the check before walking an array must
    // not count more; an array that fits under the limit still lets the stream be put back.
    [Fact]
    public void A_content_stream_that_leads_to_an_array_of_empty_literals_under_the_limit_keeps_what_to_put_back()
    {
        var original = FilteredContent(false, "/Filter /ASCIIHexDecode /ZZPrivate 5 0 R", FilteredHex, "[]");
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Modify);
        var array = (PdfArray)document.Internals.GetObject(new PdfObjectID(5))!;
        for (int index = 0; index < 40_000; index++)
            array.Elements.Add(new PdfLiteral(""));

        var content = ReadContent(document);

        var asRead = typeof(PdfSharp.Pdf.Advanced.PdfContent).GetField("_asRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.NotNull(asRead.GetValue(content));
    }

    // A content stream kept the text it compares until the save, so many streams that lead to one value just under
    // the limit held that value many times over. It keeps a digest, and is still put back.
    [Fact]
    public void A_content_stream_keeps_a_digest_of_what_it_leads_to_and_not_its_text()
    {
        var original = FilteredContent(false, "/Filter /ASCIIHexDecode /ZZPrivate 5 0 R", FilteredHex, "(" + new string('a', 60_000) + ")");

        var result = Save(original, document =>
        {
            var content = ReadContent(document);
            var asRead = typeof(PdfSharp.Pdf.Advanced.PdfContent).GetField("_asRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(content);
            Assert.NotNull(asRead);
            foreach (var property in asRead!.GetType().GetProperties().Where(property => property.PropertyType == typeof(string)))
                Assert.True(((string?)property.GetValue(asRead) ?? "").Length < 1_000, $"{property.Name} keeps a long text");
        });

        Assert.Equal(original, result);
    }

    // A document opened for import cannot be saved: it has nothing to put back, and kept what its getters created.
    [Fact]
    public void A_document_opened_for_import_keeps_nothing_to_put_back()
    {
        using var document = PdfReader.Open(new MemoryStream(Classic()), PdfDocumentOpenMode.Import);

        _ = document.Pages[0].Annotations;
        _ = document.Outlines;

        var createdOnRead = typeof(PdfDocument).GetField("_createdOnRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.Null(createdOnRead.GetValue(document));
    }

    // Parameters held in another object, and a filter array the caller kept, changed after reading the content: the
    // encoding was put back with the changed parameters or filter, so the page's content was the predictor's bytes, or
    // hexadecimal digits read as Flate data.
    [Theory]
    [InlineData("parameters")]
    [InlineData("kept filter")]
    [InlineData("indirect filter")]
    public void A_filter_or_its_parameters_changed_elsewhere_after_reading_the_content_is_not_put_back(string change)
    {
        var original = change switch
        {
            "parameters" => FilteredContent(false, "/Filter [/ASCIIHexDecode /FlateDecode] /DecodeParms [null 5 0 R]", PredictedText, "<< /Predictor 12 /Columns 5 >>"),
            "kept filter" => FilteredContent(filter: "[/ASCIIHexDecode]"),
            _ => FilteredContent(false, "/Filter 5 0 R", FilteredHex, "[/ASCIIHexDecode]"),
        };

        var result = Save(original, document =>
        {
            var filter = change == "kept filter" ? (PdfArray)ContentStream(document).Elements["/Filter"]! : null;
            Assert.Equal(FilteredText, TestPdf.Latin1.GetString(ReadContent(document).Stream!.Value));
            var other = change == "kept filter" ? null : (PdfObject)document.Internals.GetObject(new PdfObjectID(5));
            if (change == "parameters")
                ((PdfDictionary)other!).Elements.SetInteger("/Predictor", 1);
            else
                (filter ?? (PdfArray)other!).Elements[0] = new PdfName("/FlateDecode");
        });

        Assert.Equal(FilteredText, SavedContent(result));
    }

    // A crypt filter that the caller resets after reading the content stays reset: reading had already removed /Filter
    // and /DecodeParms, so the reset found nothing to change and the put-back brought /Crypt back, which leaves the
    // stream unencrypted in an encrypted file.
    [Fact]
    public void A_crypt_filter_reset_after_reading_the_content_is_not_put_back()
    {
        var original = FilteredContent(false, "/Filter [/Crypt /ASCIIHexDecode] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Identity >> null]", FilteredHex);

        // Modify mode: an Append save of an unencrypted file writes the /Encrypt that reading SecurityHandler creates.
        var result = SaveModified(original, document => document.SecurityHandler.ResetCryptFilter(ReadContent(document)));

        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.DoesNotContain("/Crypt", ContentStream(reopened).Elements["/Filter"]?.ToString() ?? "");
        Assert.Equal(FilteredText, SavedContent(result));
    }

    // A Flate stream with a predictor whose put-back is refused, saved in Modify mode, which compresses content again:
    // the stream was compressed without a predictor and kept the predictor's /DecodeParms, so the content was garbage.
    [Fact]
    public void A_predicted_content_stream_compressed_again_has_no_predictor_parameters()
    {
        const string text = "0 1 0 rg 20 20 80 60 re f 0 0 1 rg 30 30 40 40 re f    ";
        const string predicted = "789C63325030543060FA1064C6C0C424B0EEB4C03B260E81776C024C2F9C5C5F993131ECDB2DB08B49F043903958FA8C00D35B1681B72C4C026F9C5CDF309931ACDBCD0000702613FD>";
        var original = FilteredContent(false, "/Filter [/ASCIIHexDecode /FlateDecode] /DecodeParms [null << /Predictor 12 /Columns 5 >>]", predicted);

        var result = SaveModified(original, document =>
        {
            document.Options.CompressContentStreams = true;
            var content = ReadContent(document);
            Assert.Equal(text, TestPdf.Latin1.GetString(content.Stream!.Value));
            content.Elements.SetInteger("/FreePDFTest", 1);
        });

        Assert.Equal(text, SavedContent(result));
    }

    // A filter array that the caller took from the stream and used elsewhere after reading the content, and encoded data
    // that the caller changed after reading the content: the save neither threw nor wrote the changed data.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_a_caller_did_with_the_encoding_after_reading_the_content_is_not_put_back(bool encodedData)
    {
        var original = FilteredContent(filter: "[/ASCIIHexDecode]");

        var result = Save(original, document =>
        {
            var stream = ContentStream(document);
            var filter = (PdfArray)stream.Elements["/Filter"]!;
            var encoded = stream.Stream!.Value;
            _ = document.Pages[0].Contents.Elements.Count;
            if (encodedData)
            {
                encoded[1] = (byte)'1';
            }
            else
            {
                var holder = new PdfDictionary(document);
                holder.Elements["/Filter"] = filter;
                document.Catalog.Elements["/FreePDFTest"] = holder;
            }
        });

        Assert.Equal(FilteredText, SavedContent(result));
    }

    // Content read from a document that cannot be saved (opened for import), and a copy of content read from one that
    // can, keep no encoded data to put back: a merge kept the encoded data of every source page it read.
    [Theory]
    [InlineData(PdfDocumentOpenMode.Import)]
    [InlineData(PdfDocumentOpenMode.Modify)]
    public void Content_that_is_never_saved_as_read_keeps_nothing_to_put_back(PdfDocumentOpenMode mode)
    {
        using var source = PdfReader.Open(new MemoryStream(FilteredContent()), mode);
        var content = (PdfSharp.Pdf.Advanced.PdfContent)((PdfSharp.Pdf.Advanced.PdfReference)source.Pages[0].Contents.Elements[0]).Value;

        var kept = mode == PdfDocumentOpenMode.Import ? content : content.Clone();

        var asRead = typeof(PdfSharp.Pdf.Advanced.PdfContent).GetField("_asRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.Null(asRead.GetValue(kept));
    }

    // The data of a filtered content stream that the caller changed after reading it, as a new array or in place, is
    // written: only a stream whose data is unchanged gets its encoding back.
    [Theory]
    [InlineData(false, "1 0 0 rg 0 0 10 10 re f")]
    [InlineData(true, "1 1 0 rg 20 20 80 60 re f")]
    public void A_filtered_content_stream_changed_after_reading_is_written_with_the_change(bool inPlace, string expected)
    {
        var original = FilteredContent();

        var result = Save(original, document =>
        {
            var content = (PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)document.Pages[0].Contents.Elements[0]).Value;
            if (inPlace)
                content.Stream!.Value[0] = (byte)'1';
            else
                content.Stream!.Value = TestPdf.Latin1.GetBytes(expected);
        });

        Assert.Equal(new[] { 4 }, WrittenObjects(Update(original, result)).Where(number => number == 4));
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        var saved = (PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)reopened.Pages[0].Elements["/Contents"]!).Value;
        Assert.Contains(expected, TestPdf.Latin1.GetString(saved.Stream!.UnfilteredValue));
    }

    [Fact]
    public void Reading_what_a_page_without_anything_lacks_is_no_change()
    {
        var original = Classic();
        Assert.Equal(original, Save(original, ReadEverything));
    }

    // A link read from a file keeps its border when it is saved again. Writing any link added /BS << /W 0 >> and
    // /Border [0 0 0] when they were missing, which hides a border that /Border gives (the border style dictionary
    // overrides it) or that the default draws, so every Modify save changed how the file's links look. A link that
    // FreePDF creates still gets no border.
    [Theory]
    [InlineData("/Border [0 0 2] /C [1 0 0]", null, "[0 0 2]")]
    [InlineData("", null, null)]
    [InlineData("/BS << /W 3 >>", "3", null)]
    public void A_link_read_from_a_file_keeps_its_border(string border, string? width, string? borderArray)
    {
        var original = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Annots [4 0 R] >>",
            $"<< /Type /Annot /Subtype /Link /Rect [10 10 100 30] {border} /A << /S /URI /URI (https://example.com/) >> >>",
        });
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Modify);
        document.Pages[0].AddWebLink(new PdfRectangle(new XRect(10, 50, 90, 20)), "https://example.org/");
        using var output = new MemoryStream();
        document.Save(output);

        using var saved = PdfReader.Open(new MemoryStream(output.ToArray()), PdfDocumentOpenMode.Import);
        var annots = saved.Pages[0].Elements.GetArray("/Annots")!;
        var read = annots.Elements.GetDictionary(0)!;
        Assert.Equal(width, read.Elements.GetDictionary("/BS")?.Elements["/W"]?.ToString());
        Assert.Equal(borderArray, read.Elements["/Border"]?.ToString());
        var created = annots.Elements.GetDictionary(1)!;
        Assert.Equal("0", created.Elements.GetDictionary("/BS")!.Elements["/W"]!.ToString());
        Assert.Equal("[0 0 0]", created.Elements["/Border"]!.ToString());
    }

    static void ReadEverything(PdfDocument document)
    {
        _ = document.Outlines.Count;
        _ = document.ViewerPreferences.HideToolbar;
        _ = document.Catalog.Names.Elements.Count;
#pragma warning disable CS0618 // The obsolete getter is read too.
        _ = document.Catalog.Destinations.Elements.Count;
#pragma warning restore CS0618
        foreach (var field in document.AcroForm.Fields)
            _ = field.Kids.Count;
        foreach (var page in document.Pages)
        {
            for (int index = 0; index < page.Annotations.Count; index++)
                _ = page.Annotations[index].Contents;
            _ = page.Contents.Elements.Count;
            _ = page.Resources.Elements.Count;
        }
    }

    [Fact]
    public void Reading_the_document_information_is_no_change()
    {
        var original = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] >>",
        });
        Assert.Equal(original, Save(original, document => _ = document.Info.Title));
    }

    [Fact]
    public void Changing_only_the_document_information_writes_it()
    {
        var original = Classic();
        var result = Save(original, document => document.Info.Title = "New title");

        Assert.Equal(new[] { 5 }, WrittenObjects(Update(original, result)));
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal("New title", reopened.Info.Title);
    }

    [Fact]
    public void The_first_file_identifier_is_kept_and_the_second_changes()
    {
        var original = Classic();
        var result = Save(original, document => document.Pages[0].Elements.SetName("/Marker", "/Changed"));

        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal(new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF },
            Bytes(reopened.Internals.FirstDocumentID));
        Assert.NotEqual(Bytes(reopened.Internals.FirstDocumentID), Bytes(reopened.Internals.SecondDocumentID));
        Assert.Equal(16, reopened.Internals.SecondDocumentID.Length);
    }

    static byte[] Bytes(string value) => value.Select(character => (byte)character).ToArray();

    [Fact]
    public void New_objects_are_numbered_after_the_original_ones()
    {
        var original = Classic();
        var result = Save(original, document => {
            var marker = new PdfDictionary(document);
            document.Internals.AddObject(marker);
            marker.Elements.SetString("/Note", "added");
            document.Catalog.Elements["/Marker"] = marker.Reference;
        });

        var written = WrittenObjects(Update(original, result));
        Assert.Contains(1, written);
        Assert.Contains(6, written);
        Assert.DoesNotContain(2, written);
        Assert.DoesNotContain(3, written);
        Assert.DoesNotContain(4, written);
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal("added", reopened.Catalog.Elements.GetDictionary("/Marker")!.Elements.GetString("/Note"));
    }

    [Fact]
    public void A_file_with_cross_reference_streams_gets_a_cross_reference_stream_update()
    {
        var original = PreservationFixtures.Incremental();
        var result = Save(original, document => document.Catalog.Elements.SetBoolean("/Changed", true));

        var update = Update(original, result);
        Assert.Contains("/Type /XRef", update);
        Assert.DoesNotContain("\nxref\n", update);
        Assert.Contains($"/Prev {StartXRef(original)}", update);
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.True(reopened.Catalog.Elements.GetBoolean("/Changed"));
        Assert.Equal("current marker", reopened.Catalog.Elements.GetString("/Marker"));
    }

    [Fact]
    public void Saving_to_the_file_it_was_opened_from_appends_to_it()
    {
        var original = Classic();
        var path = Path.Combine(Path.GetTempPath(), "freepdf-append-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            File.WriteAllBytes(path, original);
            using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Append))
            {
                document.Pages[0].Elements.SetName("/Marker", "/Changed");
                document.Save(path);
            }
            var update = Update(original, File.ReadAllBytes(path));
            Assert.Contains("3 0 obj", update);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_page_can_be_added_to_a_flat_page_tree()
    {
        var original = Classic();
        var result = Save(original, document => document.AddPage());

        Update(original, result);
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal(2, reopened.PageCount);
    }

    [Fact]
    public void A_nested_page_tree_is_kept()
    {
        var original = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Pages /Parent 2 0 R /Kids [4 0 R] /Count 1 /MediaBox [0 0 240 200] >>",
            "<< /Type /Page /Parent 3 0 R >>",
        });
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Append);

        Assert.Equal(1, document.PageCount);
        Assert.Equal(4, document.Pages[0].Reference!.ObjectNumber);
        document.Pages[0].Elements.SetName("/Marker", "/Changed");
        using var output = new MemoryStream();
        document.Save(output);
        var written = WrittenObjects(Update(original, output.ToArray()));
        Assert.Contains(4, written);
        Assert.DoesNotContain(2, written);
        Assert.DoesNotContain(3, written);
    }

    static byte[] DirectInformation() => TestPdf.Create(new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] >>",
    }, _ => "/Info << /Title (Old title) >> /Custom (kept) " + Id);

    [Fact]
    public void Document_information_held_directly_in_the_trailer_is_updated()
    {
        var original = DirectInformation();
        var result = Save(original, document => document.Info.Title = "New title");

        var update = Update(original, result);
        Assert.Contains("/Prev ", update);
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal("New title", reopened.Info.Title);
    }

    [Fact]
    public void The_update_trailer_carries_the_previous_entries_forward()
    {
        var original = DirectInformation();
        var result = Save(original, document => document.Pages[0].Elements.SetName("/Marker", "/Changed"));

        var trailer = Update(original, result);
        trailer = trailer.Substring(trailer.LastIndexOf("trailer", StringComparison.Ordinal));
        Assert.Matches(@"/Custom\s*\(kept\)", trailer);
        Assert.Matches(@"/Info\s*<<\s*/Title\s*\(Old title\)", trailer);
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal("Old title", reopened.Info.Title);
    }

    [Fact]
    public void An_object_that_cannot_be_written_fails_the_save_instead_of_losing_the_change()
    {
        using var document = PdfReader.Open(new MemoryStream(Classic()), PdfDocumentOpenMode.Append);
        document.Pages[0].Elements.SetName("/Marker", "/Changed");
        var invalid = new PdfDictionary(document);
        invalid.CreateStream(new byte[] { 1, 2, 3 });
        document.Pages[0].Elements["/Invalid"] = invalid; // A direct dictionary cannot have a stream.

        Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream()));
    }

    [Fact]
    public void A_modification_date_set_by_the_application_is_kept()
    {
        var original = Classic();
        var date = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var result = Save(original, document => {
            document.Pages[0].Elements.SetName("/Marker", "/Changed");
            document.Info.ModificationDate = date;
        });

        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal(date, reopened.Info.ModificationDate);
    }

    [Fact]
    public void Drawing_keeps_a_long_original_content_stream_as_it_is()
    {
        const string content = "0 0 1 rg 20 20 80 60 re f 1 0 0 rg 120 20 80 60 re f";
        var original = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        });
        var result = Save(original, document => {
            using var gfx = XGraphics.FromPdfPage(document.Pages[0], XGraphicsPdfPageOptions.Append);
            gfx.DrawRectangle(XBrushes.Green, 100, 100, 40, 40);
        });

        Assert.DoesNotContain(4, WrittenObjects(Update(original, result)));
    }

    [Fact]
    public void Drawing_on_a_page_appends_a_content_stream_and_keeps_the_old_one()
    {
        var original = Classic();
        var result = Save(original, document => {
            using var gfx = XGraphics.FromPdfPage(document.Pages[0], XGraphicsPdfPageOptions.Append);
            gfx.DrawRectangle(XBrushes.Red, 100, 100, 40, 40);
        });

        var written = WrittenObjects(Update(original, result));
        Assert.Contains(3, written);
        Assert.DoesNotContain(4, written);
        // The original stream stays in place between the q and Q streams that isolate its graphics state.
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        var contents = reopened.Pages[0].Contents.Elements;
        Assert.Equal(4, contents.Count);
        Assert.Equal(4, ((PdfSharp.Pdf.Advanced.PdfReference)contents[1]).ObjectNumber);
    }

    [Fact]
    public void Encryption_cannot_be_added_in_an_update()
    {
        using var document = PdfReader.Open(new MemoryStream(Classic()), PdfDocumentOpenMode.Append);
        document.SecuritySettings.UserPassword = "user";
        Assert.Throws<NotSupportedException>(() => document.Save(new MemoryStream()));
    }

    [Fact]
    public void A_cross_reference_table_the_reader_had_to_repair_is_refused()
    {
        // The entry for object 4 points at an object that says it is object 3.
        var text = TestPdf.Latin1.GetString(Classic()).Replace("\n4 0 obj", "\n3 0 obj");
        var damaged = TestPdf.Latin1.GetBytes(text);

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(damaged), PdfDocumentOpenMode.Append));
    }

    [Fact]
    public void Filling_a_field_writes_that_field_without_touching_the_others()
    {
        var original = FormFixture.Create();
        var result = Save(original, document =>
            ((PdfFormTextField)document.Catalog.GetAcroForm()!.Fields["name"]!).Text = "Ada");

        var update = Update(original, result);
        var written = WrittenObjects(update);
        Assert.Contains(5, written);
        foreach (var untouched in new[] { 2, 3, 6, 7, 8, 9, 10, 11, 12, 13, 16, 17 })
            Assert.DoesNotContain(untouched, written);
        // Signature validators accept a new value and appearance; a new modification date (/M) counts as an
        // unexplained change to the field.
        var field = Regex.Match(update, @"(?s)(?:^|\n)5 0 obj\n(.*?)endobj").Groups[1].Value;
        Assert.Contains("(Ada)", field);
        Assert.DoesNotMatch(@"/M\s*\(", field);
    }

    // A file whose widget names the outline root as its appearance: the form gives that object another type, so the
    // save's own read of the outline treated /Outlines as missing and put a new, empty outline root in its place. The
    // bookmarks were gone after signing, in Append and in Modify mode.
    [Theory]
    [InlineData(PdfDocumentOpenMode.Append)]
    [InlineData(PdfDocumentOpenMode.Modify)]
    public async Task Signing_keeps_an_outline_root_that_a_widget_also_names(PdfDocumentOpenMode mode)
    {
        var original = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R /AcroForm << /Fields [6 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Annots [6 0 R] >>",
            "<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 1 >>",
            "<< /Title (Chapter) /Parent 4 0 R /Dest [3 0 R /Fit] >>",
            "<< /FT /Tx /T (name) /Type /Annot /Subtype /Widget /Rect [10 10 90 30] /P 3 0 R /AP 4 0 R >>",
        });
        using var rsa = RSA.Create(2048);
        using var certificate = Certificate(rsa, "CN=FreePDF outline signer");

        var signed = await SignAsync(original, mode, certificate);

        using var reopened = PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Import);
        // Read through the reference: the form gives the object another type on opening again.
        var outlines = (PdfDictionary)reopened.Catalog.Elements.GetReference("/Outlines")!.Value;
        var first = (PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)outlines.Elements["/First"]!).Value;
        Assert.Equal("Chapter", first.Elements.GetString("/Title"));
    }

    // A read replaces an entry of another type (here /ViewerPreferences as an array). When the caller then puts that
    // array into another dictionary, or also reads it there as the page's annotations, it is in use: the save put it
    // back and threw "A direct object can only be added once" or "Is Dead".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_entry_that_a_read_replaced_is_not_put_back_once_it_is_used_elsewhere(bool readAgain)
    {
        var original = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R /ViewerPreferences [] >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        });

        var saved = Save(original, document =>
        {
            var replaced = (PdfArray)document.Catalog.Elements["/ViewerPreferences"]!;
            _ = document.ViewerPreferences.HideToolbar;
            document.Pages[0].Elements["/Annots"] = replaced;
            if (readAgain)
                _ = document.Pages[0].Annotations.Count;
        });

        using var reopened = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Import);
        Assert.NotNull(reopened.Pages[0].Elements.GetArray("/Annots"));
    }

    [Fact]
    public async Task A_form_filled_after_signing_keeps_the_signature_valid()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = Certificate(rsa, "CN=FreePDF first signer");
        var signed = await SignAsync(FormFixture.Create(), PdfDocumentOpenMode.Modify, certificate);

        var filled = Save(signed, document =>
            ((PdfFormTextField)document.Catalog.GetAcroForm()!.Fields["name"]!).Text = "Ada Lovelace");

        var update = Update(signed, filled);
        Assert.DoesNotContain("/ByteRange", update);
        Assert.DoesNotContain("/Contents <", update);
        var signature = Assert.Single(Signatures(filled));
        Assert.Equal(signed.Length, signature.CoveredEnd);
        Verify(filled, signature);
        using var reopened = PdfReader.Open(new MemoryStream(filled), PdfDocumentOpenMode.Import);
        Assert.Equal("Ada Lovelace", ((PdfFormTextField)reopened.Catalog.GetAcroForm()!.Fields["name"]!).Text);
    }

    [Fact]
    public async Task A_second_signature_covers_the_first_and_both_stay_valid()
    {
        using var firstKey = RSA.Create(2048);
        using var first = Certificate(firstKey, "CN=FreePDF first signer");
        using var secondKey = RSA.Create(2048);
        using var second = Certificate(secondKey, "CN=FreePDF second signer");
        var signedOnce = await SignAsync(FormFixture.Create(), PdfDocumentOpenMode.Modify, first);

        var signedTwice = await SignAsync(signedOnce, PdfDocumentOpenMode.Append, second);

        var update = Update(signedOnce, signedTwice);
        Assert.Single(Regex.Matches(update, "/ByteRange").Cast<Match>());
        var signatures = Signatures(signedTwice);
        Assert.Equal(2, signatures.Count);
        Assert.Equal(signedOnce.Length, signatures[0].CoveredEnd);
        Assert.Equal(signedTwice.Length, signatures[1].CoveredEnd);
        foreach (var signature in signatures)
            Verify(signedTwice, signature);
        using var reopened = PdfReader.Open(new MemoryStream(signedTwice), PdfDocumentOpenMode.Import);
        var names = reopened.Catalog.GetAcroForm()!.Fields.Elements
            .Select(item => ((PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)item).Value).Elements.GetString("/T")).ToArray();
        Assert.Contains("Signature1", names);
        Assert.Contains("Signature2", names);
    }

    static async Task<byte[]> SignAsync(byte[] source, PdfDocumentOpenMode mode, X509Certificate2 certificate)
    {
        using var document = PdfReader.Open(new MemoryStream(source), mode);
        DigitalSignatureHandler.ForDocument(document, new PdfSharpDefaultSigner(certificate, PdfMessageDigestType.SHA256),
            new DigitalSignatureOptions { Rectangle = new XRect(20, 20, 120, 40), AppearanceHandler = new EmptyAppearance() });
        using var output = new MemoryStream();
        await document.SaveAsync(output);
        return output.ToArray();
    }

    // A class, not a record: records need IsExternalInit, which .NET Framework 4.7.2 lacks.
    sealed class SignatureRange(long[] range)
    {
        public long[] Range { get; } = range;
        public long CoveredEnd => Range[2] + Range[3];
    }

    // Signature dictionaries in file order, read from the raw bytes as a validator would.
    static List<SignatureRange> Signatures(byte[] file)
    {
        var text = TestPdf.Latin1.GetString(file);
        return Regex.Matches(text, @"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]").Cast<Match>()
            .Select(match => new SignatureRange(Enumerable.Range(1, 4)
                .Select(group => long.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture)).ToArray()))
            .ToList();
    }

    static void Verify(byte[] file, SignatureRange signature)
    {
        var range = signature.Range;
        Assert.Equal(0, range[0]);
        var signedBytes = file.Take((int)range[1]).Concat(file.Skip((int)range[2]).Take((int)range[3])).ToArray();
        var hex = TestPdf.Latin1.GetString(file, (int)range[1] + 1, (int)(range[2] - range[1] - 2));
        var der = Enumerable.Range(0, hex.Length / 2).Select(index => Convert.ToByte(hex.Substring(2 * index, 2), 16)).ToArray();
        var cms = new SignedCms(new ContentInfo(signedBytes), true);
        cms.Decode(der.Take(DerLength(der)).ToArray());
        cms.CheckSignature(true);
    }

    // The signature is padded with zeros up to the reserved size; DER states its own length.
    static int DerLength(byte[] der)
    {
        Assert.Equal(0x30, der[0]);
        if (der[1] < 0x80)
            return 2 + der[1];
        var lengthBytes = der[1] & 0x7F;
        var length = 0;
        for (var index = 0; index < lengthBytes; index++)
            length = (length << 8) | der[2 + index];
        return 2 + lengthBytes + length;
    }

    static X509Certificate2 Certificate(RSA key, string subject)
    {
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    sealed class EmptyAppearance : IAnnotationAppearanceHandler
    {
        public void DrawAppearance(XGraphics gfx, XRect rect) { }
    }
}
