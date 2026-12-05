// A trailer whose /Size is not a direct integer that fits an int: opening threw an InvalidOperationException ("expected
// to be of type 'PdfInteger'", or "Indirect reference without value") instead of reading the file. /Size only tells
// an Append save which object numbers the file declares, free ones included, so Import and Modify read such a file and
// Append refuses it. Original fixtures; MIT, see LICENSE.
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class TrailerSizeTests
{
    // Objects 1 to 3, with the trailer's /Size replaced.
    static byte[] WithSize(string size)
    {
        var file = TestPdf.Latin1.GetString(TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        }));
        Assert.Contains("/Size 4 ", file);
        return TestPdf.Latin1.GetBytes(file.Replace("/Size 4 ", $"/Size {size} "));
    }

    // Objects 1 to 4 (4 is the document information, which an update changes in place), with the trailer's /Size
    // replaced. Without /Info an update adds one, a new object.
    static byte[] WithInformation(int size)
    {
        var file = TestPdf.Latin1.GetString(TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            "<< /Producer (Test) >>",
        }, _ => "/Info 4 0 R"));
        Assert.Contains("/Size 5 ", file);
        return TestPdf.Latin1.GetBytes(file.Replace("/Size 5 ", $"/Size {size} "));
    }

    // Objects 1 to 4 as above and the cross-reference stream 5, which declares /Size. With extra, the file also has
    // that object number, an empty dictionary.
    static byte[] WithCrossReferenceStream(int size, int? extra = null)
    {
        var pdf = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) { var bytes = Encoding.ASCII.GetBytes(text); pdf.Write(bytes, 0, bytes.Length); }
        Write("%PDF-1.7\n");
        foreach (var body in new[] {
                     "<< /Type /Catalog /Pages 2 0 R >>",
                     "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                     "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
                     "<< /Producer (Test) >>" })
        {
            offsets.Add(pdf.Position);
            Write($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        long? extraAt = null;
        if (extra != null)
        {
            extraAt = pdf.Position;
            Write($"{extra} 0 obj\n<< >>\nendobj\n");
        }
        var start = pdf.Position;
        offsets.Add(start);
        if (extraAt != null)
            offsets.Add(extraAt.Value);
        var data = offsets.SelectMany(offset => new[] { (byte)1, (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset, (byte)0, (byte)0 }).ToArray();
        var index = extra == null ? "1 5" : $"1 5 {extra} 1";
        Write($"5 0 obj\n<< /Type /XRef /Size {size} /W [1 4 2] /Index [{index}] /Root 1 0 R /Info 4 0 R /Length {data.Length} >>\nstream\n");
        pdf.Write(data, 0, data.Length);
        Write($"\nendstream\nendobj\nstartxref\n{start}\n%%EOF\n");
        return pdf.ToArray();
    }

    // The largest object number is 8,388,607 (ISO 32000-1 Annex C), so /Size 8388608 declares every number.
    const int NoNumberLeft = 8_388_608;

    static void SaveAppended(byte[] original, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Append);
        change(document);
        document.Save(new MemoryStream());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_update_that_needs_a_new_object_number_where_none_is_left_is_refused(bool crossReferenceStream)
    {
        var original = crossReferenceStream ? WithCrossReferenceStream(NoNumberLeft) : WithInformation(NoNumberLeft);

        var exception = Assert.Throws<NotSupportedException>(() => SaveAppended(original, document => document.AddPage()));

        Assert.Contains("8388607", exception.Message.Replace(",", ""));
    }

    // A cross-reference stream is an object of its own, so an update of such a file needs a number even when it only
    // changes objects the file has. A cross-reference table does not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_update_that_only_changes_objects_needs_a_number_only_for_its_cross_reference_stream(bool crossReferenceStream)
    {
        var original = crossReferenceStream ? WithCrossReferenceStream(NoNumberLeft) : WithInformation(NoNumberLeft);
        void Change(PdfDocument document) => document.Pages[0].Elements.SetInteger("/Rotate", 90);

        if (crossReferenceStream)
        {
            Assert.Throws<NotSupportedException>(() => SaveAppended(original, Change));
            return;
        }
        byte[] saved;
        using (var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Append))
        {
            Change(document);
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }
        using var reopened = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Append);
        Assert.Equal(90, reopened.Pages[0].Elements.GetInteger("/Rotate"));
    }

    // The cross-reference stream's number is one more than the highest, which overflowed for int.MaxValue.
    [Fact]
    public void An_update_of_a_file_with_the_largest_int_as_an_object_number_is_refused()
    {
        var original = WithCrossReferenceStream(6, int.MaxValue);

        Assert.Throws<NotSupportedException>(() => SaveAppended(original, document => document.Pages[0].Elements.SetInteger("/Rotate", 90)));
    }

    // A number given to an object that the update does not write leaves the file's numbers as they were.
    [Fact]
    public void An_update_without_the_page_it_added_and_removed_again_needs_no_new_number()
    {
        byte[] saved;
        using (var document = PdfReader.Open(new MemoryStream(WithInformation(NoNumberLeft)), PdfDocumentOpenMode.Append))
        {
            var added = document.AddPage();
            document.Pages.Remove(added);
            document.Pages[0].Elements.SetInteger("/Rotate", 90);
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        Assert.Contains($"/Size {NoNumberLeft} ", TestPdf.Latin1.GetString(saved).Substring(TestPdf.Latin1.GetString(saved).LastIndexOf("trailer", StringComparison.Ordinal)));
        using var reopened = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Append);
        Assert.Equal(1, reopened.PageCount);
        Assert.Equal(90, reopened.Pages[0].Elements.GetInteger("/Rotate"));
    }

    [Fact]
    public void A_cross_reference_stream_file_with_numbers_left_is_updated()
    {
        byte[] saved;
        using (var document = PdfReader.Open(new MemoryStream(WithCrossReferenceStream(6)), PdfDocumentOpenMode.Append))
        {
            document.AddPage();
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        using var reopened = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Append);
        Assert.Equal(2, reopened.PageCount);
    }

    public static TheoryData<string> InvalidSizes => new() { "99999999999", "-1", "4.5", "/Four", "99 0 R", "2147483647" };

    [Theory]
    [MemberData(nameof(InvalidSizes))]
    public void A_file_whose_trailer_size_is_invalid_opens_for_import_and_modification(string size)
    {
        foreach (var mode in new[] { PdfDocumentOpenMode.Import, PdfDocumentOpenMode.Modify })
        {
            using var document = PdfReader.Open(new MemoryStream(WithSize(size)), mode);
            Assert.Equal(1, document.PageCount);
        }
    }

    // An update must not reuse the numbers the file declares, and without a /Size it cannot know them; a /Size beyond the
    // largest object number overflowed the numbers of new objects.
    [Theory]
    [MemberData(nameof(InvalidSizes))]
    public void A_file_whose_trailer_size_is_invalid_is_refused_for_an_update(string size)
    {
        var exception = Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(WithSize(size)), PdfDocumentOpenMode.Append));

        Assert.Contains("/Size", exception.Message);
    }

    [Theory]
    [MemberData(nameof(InvalidSizes))]
    public void A_modified_file_whose_trailer_size_was_invalid_can_be_updated(string size)
    {
        byte[] saved;
        using (var document = PdfReader.Open(new MemoryStream(WithSize(size)), PdfDocumentOpenMode.Modify))
        {
            document.AddPage();
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        using var reopened = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Append);
        Assert.Equal(2, reopened.PageCount);
    }
}
