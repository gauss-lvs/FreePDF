// A trailer whose /Size is not a direct integer that fits an int: opening threw an InvalidOperationException ("expected
// to be of type 'PdfInteger'", or "Indirect reference without value") instead of reading the file. /Size only tells
// an Append save which object numbers the file declares, free ones included, so Import and Modify read such a file and
// Append refuses it. Original fixtures; MIT, see LICENSE.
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
