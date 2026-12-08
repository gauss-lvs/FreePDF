// Small files whose streams inflate far: page content, a form drawn from a page, attachments, the DSS. Each operation
// that decodes a stream of a document decodes at most PdfReaderOptions.MaxDecodedStreamBytes (256 MiB by default).
// Original synthetic fixtures; MIT, see LICENSE.
using System.IO.Compression;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Attachments;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class DecodeLimitTests
{
    const long MiB = 1024 * 1024;
    const long DefaultLimit = 256 * MiB;

    // zlib of count copies of one byte, written in pieces so that they are never held at once. The Adler-32 checksum is
    // left zero: no reader here checks it.
    static byte[] ZlibOf(byte value, long count)
    {
        using var output = new MemoryStream();
        output.WriteByte(0x78);
        output.WriteByte(0xDA);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
        {
            var piece = Enumerable.Repeat(value, (int)Math.Min(count, MiB)).ToArray();
            for (long left = count; left > 0; left -= piece.Length)
                deflate.Write(piece, 0, (int)Math.Min(piece.Length, left));
        }
        output.Write(new byte[4], 0, 4);
        return output.ToArray();
    }

    // Flate applied twice to count spaces (empty page content): a few hundred bytes to a few kilobytes.
    static byte[] Spaces(long count) => Zlib(ZlibOf((byte)' ', count));

    static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        output.WriteByte(0x78);
        output.WriteByte(0xDA);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
            deflate.Write(data, 0, data.Length);
        output.Write(new byte[4], 0, 4);
        return output.ToArray();
    }

    // 300 MiB of spaces, past the default limit; built once.
    static readonly Lazy<byte[]> PastDefault = new(() => Spaces(300 * MiB));

    const string TwoFlate = "/Filter [/FlateDecode /FlateDecode]";

    // A file of the given objects; each "stream\n@" in them is followed, in order, by the next data, written as it is.
    static byte[] Build(string[] objects, params byte[][] data)
    {
        int next = 0;
        var texts = objects.Select(text =>
        {
            int at = text.IndexOf("@DATA@", StringComparison.Ordinal);
            return at < 0 ? text : text.Substring(0, at) + new string('@', data[next++].Length) + text.Substring(at + "@DATA@".Length);
        }).ToArray();
        var pdf = TestPdf.Create(texts);
        var text = TestPdf.Latin1.GetString(pdf);
        int from = 0;
        foreach (var bytes in data)
        {
            int at = text.IndexOf("stream\n@", from, StringComparison.Ordinal) + "stream\n".Length;
            Array.Copy(bytes, 0, pdf, at, bytes.Length);
            from = at + bytes.Length;
        }
        return pdf;
    }

    static string Stream(string entries, byte[] data) => $"<< {entries} /Length {data.Length} >>\nstream\n@DATA@\nendstream";

    // One page whose /Contents is the given entry; object 4 holds the content data.
    static byte[] PageFile(byte[] content, string contents = "4 0 R", string filter = TwoFlate) => Build(new[]
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents {contents} /Resources << >> >>",
        Stream(filter, content),
    }, content);

    static PdfDocument Open(byte[] file, PdfDocumentOpenMode mode = PdfDocumentOpenMode.Modify, long? limit = null)
        => PdfReader.Open(new MemoryStream(file), mode, limit is { } value ? new PdfReaderOptions { MaxDecodedStreamBytes = value } : null);

    static byte[] Save(PdfDocument document)
    {
        var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    // The refusal is one for a limit, names the stream's object and the limit, and the option that raises it.
    static void AssertRefused(PdfLimitExceededException exception, string objectId, long limit)
    {
        Assert.True(exception.Data.Contains("FreePDF.LimitExceeded"), exception.ToString());
        Assert.Equal("PdfReaderOptions.MaxDecodedStreamBytes", exception.Option);
        Assert.Contains(objectId + " R", exception.Message);
        Assert.Contains(limit.ToString(), exception.Message);
    }

    // The raw bytes of object number's stream in a saved file.
    static byte[] RawStream(byte[] file, int number)
    {
        using var document = PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Import);
        return ((PdfDictionary)document.Internals.GetObject(new PdfObjectID(number))!).Stream!.Value;
    }

    [Theory]
    [InlineData(XGraphicsPdfPageOptions.Append)]
    [InlineData(XGraphicsPdfPageOptions.Prepend)]
    public void Drawing_on_a_page_whose_content_inflates_past_the_limit_is_refused(XGraphicsPdfPageOptions options)
    {
        var data = PastDefault.Value;
        var file = PageFile(data);
        Assert.True(file.Length < 64 * 1024);

        using var document = Open(file);
        var exception = Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(document.Pages[0], options));
        AssertRefused(exception, "4 0", DefaultLimit);
        // The stream alone is past the limit: the refusal says so, and does not blame what the document keeps.
        Assert.DoesNotContain("keeps decoded", exception.Message);

        // The page is as it was: its content stream is saved unchanged.
        Assert.Equal(data, RawStream(Save(document), 4));
    }

    // A page imported into a new document brings its content as it is; drawing on it there decodes it within the
    // new document's limit, the default.
    [Fact]
    public void Drawing_on_an_imported_page_is_limited_in_the_new_document()
    {
        using var source = Open(PageFile(PastDefault.Value), PdfDocumentOpenMode.Import);
        using var target = new PdfDocument();
        var page = target.AddPage(source.Pages[0]);

        var exception = Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(page));
        Assert.True(exception.Data.Contains("FreePDF.LimitExceeded"), exception.ToString());
        Assert.Contains(DefaultLimit.ToString(), exception.Message);
    }

    // Replace drops the page's content: it is not decoded first.
    [Fact]
    public void Replacing_the_content_of_a_page_does_not_decode_what_it_drops()
    {
        var file = PageFile(PastDefault.Value);

        using var document = Open(file);
#if NET8_0_OR_GREATER
        long before = GC.GetAllocatedBytesForCurrentThread();
#endif
        using (var gfx = XGraphics.FromPdfPage(document.Pages[0], XGraphicsPdfPageOptions.Replace))
            gfx.DrawRectangle(XBrushes.Black, 10, 10, 20, 20);
#if NET8_0_OR_GREATER
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 16 * MiB, $"{allocated / MiB} MiB allocated");
#endif
        using var saved = PdfReader.Open(new MemoryStream(Save(document)), PdfDocumentOpenMode.Import);
        var content = Encoding.ASCII.GetString(saved.Pages[0].Contents.CreateSingleContent().Stream!.Value);
        Assert.Contains(" re", content);
    }

    [Fact]
    public void Reading_the_content_of_a_page_that_inflates_past_the_limit_is_refused()
    {
        using var document = Open(PageFile(PastDefault.Value), PdfDocumentOpenMode.Import);

        var exception = Assert.Throws<PdfLimitExceededException>(() => ContentReader.ReadContent(document.Pages[0]));
        AssertRefused(exception, "4 0", DefaultLimit);
    }

    // Reading a page's content reads it: the page's streams stay as they are, and nothing is added to the document, so
    // that reading pages again and again keeps nothing (Codex review of 4a8aa2e).
    [Fact]
    public void Reading_content_changes_no_stream_and_adds_nothing_to_the_document()
    {
        var data = Spaces(1 * MiB);
        using var document = Open(PageFile(data), PdfDocumentOpenMode.Append);
        int objects = document.Internals.GetAllObjects().Length;

        for (int i = 0; i < 3; i++)
            Assert.Empty(ContentReader.ReadContent(document.Pages[0]));

        Assert.Equal(objects, document.Internals.GetAllObjects().Length);
        var stream = (PdfDictionary)document.Internals.GetObject(new PdfObjectID(4))!;
        Assert.NotNull(stream.Elements["/Filter"]);
        Assert.Equal(data, stream.Stream!.Value);
    }

    // A page that lists a stream twice, refused when the two are joined: the stream is left as it was (Codex review).
    [Fact]
    public void A_refused_read_leaves_the_page_s_streams_as_they_were()
    {
        var data = Spaces(600 * 1024);
        using var document = Open(PageFile(data, "[4 0 R 4 0 R]"), PdfDocumentOpenMode.Append, 1 * MiB);

        AssertRefused(Assert.Throws<PdfLimitExceededException>(() => ContentReader.ReadContent(document.Pages[0])), "4 0", 1 * MiB);

        var stream = (PdfDictionary)document.Internals.GetObject(new PdfObjectID(4))!;
        Assert.NotNull(stream.Elements["/Filter"]);
        Assert.Equal(data, stream.Stream!.Value);
    }

    // Data that filters pass on as it is (/Crypt, or filters and parameters that do not match) counts when it is joined,
    // as data without a filter does: a page that lists it three times counts it three times (Codex review of c774d51).
    [Theory]
    [InlineData("/Filter /Crypt /DecodeParms << /Name /Identity >>", 11, false)]
    [InlineData("/Filter /Crypt /DecodeParms << /Name /Identity >>", 12, true)]
    [InlineData("/Filter [/FlateDecode /FlateDecode] /DecodeParms [null]", 11, false)]
    [InlineData("/Filter [/FlateDecode /FlateDecode] /DecodeParms [null]", 12, true)]
    public void Data_that_filters_pass_on_counts_each_time_it_is_joined(string filter, long limit, bool read)
    {
        var data = Encoding.ASCII.GetBytes("q Q\n");
        using var document = Open(PageFile(data, "[4 0 R 4 0 R 4 0 R]", filter), PdfDocumentOpenMode.Import, limit);

        if (read)
            Assert.Equal(6, ContentReader.ReadContent(document.Pages[0]).Count);
        else
            AssertRefused(Assert.Throws<PdfLimitExceededException>(() => ContentReader.ReadContent(document.Pages[0])), "4 0", limit);
    }

    // The ASCIIHex filter dropped white space by moving the bytes of the stream itself (Codex review of 4a8aa2e).
    [Fact]
    public void Decoding_ASCIIHex_data_leaves_the_stream_s_bytes_as_they_are()
    {
        var data = Encoding.ASCII.GetBytes("30 20\n30>");
        using var document = Open(PageFile(data, filter: "/Filter /ASCIIHexDecode"), PdfDocumentOpenMode.Import);
        var stream = (PdfDictionary)document.Internals.GetObject(new PdfObjectID(4))!;

        Assert.Equal("0 0", Encoding.ASCII.GetString(stream.Stream!.UnfilteredValue));
        Assert.Equal(data, stream.Stream!.Value);
    }

    // ASCII data is judged by what it decodes to, also when that is exactly the limit (Codex review of 4a8aa2e).
    [Theory]
    [InlineData("/ASCIIHexDecode", "2020>", 2)]
    [InlineData("/ASCIIHexDecode", "20 20\n>", 2)]
    [InlineData("/ASCIIHexDecode", "202>", 2)]
    [InlineData("/ASCII85Decode", "z~>", 4)]
    [InlineData("/ASCII85Decode", "<~z z\n~>", 8)]
    [InlineData("/ASCII85Decode", "@:E^~>", 3)]
    public void ASCII_data_that_decodes_to_exactly_the_limit_is_decoded(string filter, string text, int length)
    {
        var data = Encoding.ASCII.GetBytes(text);
        using var document = Open(PageFile(data, filter: "/Filter " + filter), PdfDocumentOpenMode.Import, length);

        Assert.Equal(length, ((PdfDictionary)document.Internals.GetObject(new PdfObjectID(4))!).Stream!.UnfilteredValue.Length);
    }

    // One kept stream's filter stages together count against the limit, as for any other operation (Codex review).
    [Theory]
    [InlineData(6, false)]
    [InlineData(7, true)]
    public void Every_filter_stage_of_kept_content_counts(long limit, bool drawn)
    {
        // ASCIIHex of "2020>", which is ASCIIHex of two spaces: 5 bytes, then 2.
        var data = Encoding.ASCII.GetBytes("323032303e>");
        using var document = Open(PageFile(data, filter: "/Filter [/ASCIIHexDecode /ASCIIHexDecode]"), limit: limit);

        if (drawn)
            XGraphics.FromPdfPage(document.Pages[0]).Dispose();
        else
            AssertRefused(Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(document.Pages[0])), "4 0", limit);
    }

    // A page with many content streams is opened for drawing in time in proportion to them (Codex review of 4a8aa2e).
    [Fact]
    public void A_page_with_many_content_streams_is_drawn_on_in_proportionate_time()
    {
        // 120,000 streams took 8.9 s with a search through the streams before each one, and 0.09 s without (2026-12-03).
        const int count = 120_000;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents [{string.Join(" ", Enumerable.Range(4, count).Select(n => $"{n} 0 R"))}] /Resources << >> >>",
        };
        for (int i = 0; i < count; i++)
            objects.Add("<< /Length 1 >>\nstream\n \nendstream");
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(objects.ToArray())), PdfDocumentOpenMode.Modify);

        var started = System.Diagnostics.Stopwatch.StartNew();
        XGraphics.FromPdfPage(document.Pages[0]).Dispose();

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(16), $"took {started.Elapsed}");
    }

    // A page that lists one stream four times reads it four times: each time counts.
    [Fact]
    public void Each_reference_to_one_content_stream_counts()
    {
        var data = Spaces(3 * MiB);

        using (var three = Open(PageFile(data, "[4 0 R 4 0 R 4 0 R]"), PdfDocumentOpenMode.Import, 10 * MiB))
            Assert.Empty(ContentReader.ReadContent(three.Pages[0]));

        using var four = Open(PageFile(data, "[4 0 R 4 0 R 4 0 R 4 0 R]"), PdfDocumentOpenMode.Import, 10 * MiB);
        var exception = Assert.Throws<PdfLimitExceededException>(() => ContentReader.ReadContent(four.Pages[0]));
        AssertRefused(exception, "4 0", 10 * MiB);
    }

    // A document's limit can be read and set; for a new document it is the only way to change the limit for pages
    // imported into it.
    [Fact]
    public void A_new_document_s_limit_can_be_lowered_and_raised_for_the_pages_imported_into_it()
    {
        using (var source = Open(PageFile(Spaces(2 * MiB)), PdfDocumentOpenMode.Import))
        using (var lowered = new PdfDocument())
        {
            Assert.Equal(DefaultLimit, lowered.MaxDecodedStreamBytes);
            lowered.MaxDecodedStreamBytes = 1 * MiB;
            var page = lowered.AddPage(source.Pages[0]);
            var exception = Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(page));
            Assert.True(exception.Data.Contains("FreePDF.LimitExceeded"), exception.ToString());
            Assert.Contains((1 * MiB).ToString(), exception.Message);
            // The refusal names where a new document's limit is set too.
            Assert.Contains("PdfDocument.MaxDecodedStreamBytes", exception.Message);
        }

        using var far = Open(PageFile(PastDefault.Value), PdfDocumentOpenMode.Import);
        using var raised = new PdfDocument { MaxDecodedStreamBytes = 512 * MiB };
        XGraphics.FromPdfPage(raised.AddPage(far.Pages[0])).Dispose();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void A_document_s_limit_must_be_positive(long value)
    {
        using var document = new PdfDocument();
        Assert.Throws<ArgumentOutOfRangeException>(() => document.MaxDecodedStreamBytes = value);
        Assert.Equal(DefaultLimit, document.MaxDecodedStreamBytes);
    }

    // An opened document has the limit of the options it was opened with.
    [Fact]
    public void An_opened_document_has_the_limit_it_was_opened_with()
    {
        using var document = Open(PageFile(Spaces(1024)), PdfDocumentOpenMode.Import, 3 * MiB);
        Assert.Equal(3 * MiB, document.MaxDecodedStreamBytes);
    }

    // XPdfForm opens its file itself: reader options given to it set its limit, lower or higher.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_form_takes_the_limit_of_the_reader_options_it_is_given(bool fromFile)
    {
        var file = PageFile(Spaces(2 * MiB));
        var path = Path.Combine(Path.GetTempPath(), $"freepdf-decode-limit-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, file);
        try
        {
            XPdfForm Form(long limit) => fromFile
                ? XPdfForm.FromFile(path, new PdfReaderOptions { MaxDecodedStreamBytes = limit })
                : XPdfForm.FromStream(new MemoryStream(file), new PdfReaderOptions { MaxDecodedStreamBytes = limit });

            using var target = new PdfDocument();
            using var gfx = XGraphics.FromPdfPage(target.AddPage());
            using (var lowered = Form(1 * MiB))
                AssertRefused(Assert.Throws<PdfLimitExceededException>(() => gfx.DrawImage(lowered, 0, 0)), "4 0", 1 * MiB);
            using (var enough = Form(4 * MiB))
                gfx.DrawImage(enough, 0, 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_form_made_from_a_page_whose_content_inflates_past_the_limit_is_refused()
    {
        var file = PageFile(PastDefault.Value);

        using var target = new PdfDocument();
        using var gfx = XGraphics.FromPdfPage(target.AddPage());
        using var form = XPdfForm.FromStream(new MemoryStream(file));
        var exception = Assert.Throws<PdfLimitExceededException>(() => gfx.DrawImage(form, 0, 0));
        AssertRefused(exception, "4 0", DefaultLimit);
    }

    // A stream's decoded value, and the calls that decode it in place, are refused; the stream stays as it was.
    [Fact]
    public void Decoding_a_stream_past_the_limit_is_refused_and_leaves_it_as_it_was()
    {
        // One Flate filter: TryUncompress takes on no other.
        var data = ZlibOf((byte)' ', 2 * MiB);
        using var document = Open(PageFile(data, filter: "/Filter /FlateDecode"), limit: 1 * MiB);
        var stream = (PdfDictionary)document.Internals.GetObject(new PdfObjectID(4))!;

        AssertRefused(Assert.Throws<PdfLimitExceededException>(() => stream.Stream!.UnfilteredValue), "4 0", 1 * MiB);
        AssertRefused(Assert.Throws<PdfLimitExceededException>(() => stream.Stream!.TryUncompress()), "4 0", 1 * MiB);
        AssertRefused(Assert.Throws<PdfLimitExceededException>(() => stream.Stream!.ToString()), "4 0", 1 * MiB);
#pragma warning disable CS0618 // TryUnfilter is obsolete, and still public.
        AssertRefused(Assert.Throws<PdfLimitExceededException>(() => stream.Stream!.TryUnfilter()), "4 0", 1 * MiB);
#pragma warning restore CS0618

        Assert.Equal(data, stream.Stream!.Value);
        Assert.NotNull(stream.Elements["/Filter"]);
    }

    [Fact]
    public void The_limit_can_be_lowered_and_raised()
    {
        var two = Spaces(2 * MiB);
        using (var lowered = Open(PageFile(two), limit: 1 * MiB))
            Assert.Throws<PdfLimitExceededException>(() => ((PdfDictionary)lowered.Internals.GetObject(new PdfObjectID(4))!).Stream!.UnfilteredValue);
        using (var standard = Open(PageFile(two)))
            Assert.Equal(2 * MiB, ((PdfDictionary)standard.Internals.GetObject(new PdfObjectID(4))!).Stream!.UnfilteredValue.Length);

        using var raised = Open(PageFile(PastDefault.Value), limit: 512 * MiB);
        Assert.Equal(300 * MiB, ((PdfDictionary)raised.Internals.GetObject(new PdfObjectID(4))!).Stream!.UnfilteredValue.Length);
    }

    // DCT data is passed on as it is: it counts for its length, not for four times it.
    [Fact]
    public void JPEG_data_counts_for_its_length()
    {
        var jpeg = new byte[600 * 1024];
        var file = Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode", jpeg),
        }, jpeg);

        using var document = Open(file, PdfDocumentOpenMode.Import, 1 * MiB);
        Assert.Equal(jpeg.Length, ((PdfDictionary)document.Internals.GetObject(new PdfObjectID(4))!).Stream!.UnfilteredValue.Length);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void The_limit_must_be_positive(long value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new PdfReaderOptions { MaxDecodedStreamBytes = value });

    [Fact]
    public void The_default_limit_is_256_MiB()
        => Assert.Equal(DefaultLimit, new PdfReaderOptions().MaxDecodedStreamBytes);

    // Content of ordinary size is drawn on and read as before.
    [Fact]
    public void A_content_stream_of_100_MiB_is_drawn_on_and_read()
    {
        var file = PageFile(ZlibOf((byte)' ', 100 * MiB), filter: "/Filter /FlateDecode");

        using (var document = Open(file))
        {
            using (var gfx = XGraphics.FromPdfPage(document.Pages[0]))
                gfx.DrawRectangle(XBrushes.Black, 10, 10, 20, 20);
            Save(document);
        }
        using var read = Open(file, PdfDocumentOpenMode.Import);
        Assert.Empty(ContentReader.ReadContent(read.Pages[0]));
    }

    // A document keeps the content it decoded for drawing. Content that inflates far is refused once the document keeps
    // more than the limit; content that compresses as content usually does is not.
    [Fact]
    public void Content_a_document_keeps_decoded_is_limited_by_how_far_it_inflates()
    {
        static byte[] Pages(int count, Func<int, byte[]> content, string filter)
        {
            var objects = new List<string>
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                $"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, count).Select(i => $"{3 + 2 * i} 0 R"))}] /Count {count} >>",
            };
            var data = new List<byte[]>();
            for (int i = 0; i < count; i++)
            {
                var bytes = content(i);
                data.Add(bytes);
                objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents {4 + 2 * i} 0 R /Resources << >> >>");
                objects.Add(Stream(filter, bytes));
            }
            return Build(objects.ToArray(), data.ToArray());
        }

        void DrawOnEach(PdfDocument document)
        {
            foreach (var page in document.Pages)
            {
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(XBrushes.Black, 10, 10, 20, 20);
            }
        }

        // Four pages of 400 KiB of spaces each: within the limit alone, more than it together.
        var far = Pages(4, _ => Spaces(400 * 1024), TwoFlate);
        using (var document = Open(far, limit: 1 * MiB))
        {
            var exception = Assert.Throws<PdfLimitExceededException>(() => DrawOnEach(document));
            Assert.True(exception.Data.Contains("FreePDF.LimitExceeded"), exception.ToString());
            Assert.Contains("1048576", exception.Message);
        }

        // Four pages of 400 KiB of operators with varied numbers: about a fifth of that compressed.
        byte[] Ordinary(int page)
        {
            var text = new StringBuilder();
            var random = new Random(page);
            while (text.Length < 400 * 1024)
                text.Append($"{random.Next(1000)} {random.Next(1000)} m {random.Next(1000)} {random.Next(1000)} l S\n");
            return Zlib(Encoding.ASCII.GetBytes(text.ToString()));
        }
        using (var document = Open(Pages(4, Ordinary, "/Filter /FlateDecode"), limit: 1 * MiB))
            DrawOnEach(document);
    }

    // A page with two content streams, the second inflating too far: the first is left as it was too, also in ASCIIHex
    // with white space, which the filter used to drop in place (Codex review of 4a8aa2e).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refusal_leaves_every_content_stream_of_the_page_as_it_was(bool asciiHex)
    {
        var small = asciiHex ? Encoding.ASCII.GetBytes("30 20\n30>") : Zlib(Encoding.ASCII.GetBytes("0 0 m 10 10 l S\n"));
        var far = Spaces(2 * MiB);
        var file = Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents [4 0 R 5 0 R] /Resources << >> >>",
            Stream(asciiHex ? "/Filter /ASCIIHexDecode" : "/Filter /FlateDecode", small),
            Stream(TwoFlate, far),
        }, small, far);

        using var document = Open(file, limit: 1 * MiB);
        var exception = Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(document.Pages[0]));
        AssertRefused(exception, "5 0", 1 * MiB);

        var saved = Save(document);
        Assert.Equal(small, RawStream(saved, 4));
        Assert.Equal(far, RawStream(saved, 5));
    }

    static byte[] AttachmentFile(byte[] data) => Build(new[]
    {
        "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a.txt) 5 0 R] >> >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        Stream("/Type /EmbeddedFile " + TwoFlate, data),
        "<< /Type /Filespec /F (a.txt) /UF (a.txt) /EF << /F 4 0 R >> >>",
    }, data);

    [Fact]
    public void An_attachment_that_inflates_past_the_limit_is_refused()
    {
        using (var ordinary = Open(AttachmentFile(Spaces(2 * MiB)), PdfDocumentOpenMode.Import))
            Assert.Equal(2 * MiB, EmbeddedFilesManager.ForDocument(ordinary).GetEmbeddedFileInfo("a.txt")!.Data.Length);

        using var document = Open(AttachmentFile(Spaces(2 * MiB)), PdfDocumentOpenMode.Import, 1 * MiB);
        var exception = Assert.Throws<PdfLimitExceededException>(() => EmbeddedFilesManager.ForDocument(document).GetEmbeddedFileInfo("a.txt"));
        AssertRefused(exception, "4 0", 1 * MiB);
    }

    // Adding validation data reads what the DSS holds. All of it is read within one limit, before anything is added.
    [Fact]
    public void Adding_validation_data_to_a_DSS_that_inflates_past_the_limit_is_refused_and_adds_nothing()
    {
        var certificate = Zlib(new byte[] { 0x30, 0x03, 0x02, 0x01, 0x01 });
        var far = Spaces(700 * 1024);
        var file = Build(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /DSS << /Certs [4 0 R] /OCSPs [5 0 R 5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            Stream("/Filter /FlateDecode", certificate),
            Stream(TwoFlate, far),
        }, certificate, far);

        using var document = Open(file, PdfDocumentOpenMode.Append, 1 * MiB);
        var newCertificate = new byte[] { 0x30, 0x03, 0x02, 0x01, 0x02 };
        var newOcsp = new byte[] { 0x30, 0x03, 0x02, 0x01, 0x03 };
        var exception = Assert.Throws<PdfLimitExceededException>(() =>
            PdfDocumentSecurityStore.Add(document, new[] { newCertificate }, new[] { newOcsp }));
        AssertRefused(exception, "5 0", 1 * MiB);

        var dss = document.Catalog.Elements.GetDictionary("/DSS")!;
        Assert.Single(dss.Elements.GetArray("/Certs")!.Elements);
        Assert.Equal(2, dss.Elements.GetArray("/OCSPs")!.Elements.Count);
    }

#if NET8_0_OR_GREATER
    // Content within the limit takes the memory it took before there was a limit: the buffers the data grows through
    // (128 MiB for 64 MiB), and no copy of the result.
    [Fact]
    public void Drawing_on_content_within_the_limit_allocates_as_before()
    {
        using var document = Open(PageFile(Spaces(64 * MiB)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        using (XGraphics.FromPdfPage(document.Pages[0])) { }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 150 * MiB, $"{allocated / MiB} MiB allocated");
    }

    // Refusing allocates about what the limit allows, not what the stream inflates to.
    [Fact]
    public void Refusing_content_allocates_about_the_limit()
    {
        using var document = Open(PageFile(Spaces(64 * MiB)), limit: 8 * MiB);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(document.Pages[0]));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 48 * MiB, $"{allocated / MiB} MiB allocated");
    }
#endif
}
