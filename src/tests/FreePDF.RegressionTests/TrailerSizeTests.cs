// A trailer whose /Size is not an integer that fits an int: opening threw an InvalidOperationException ("expected to be
// of type 'PdfInteger'") instead of reading the file. /Size only tells an Append save which object numbers the file
// declares; the cross-reference table tells that as well. Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class TrailerSizeTests
{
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

    [Theory]
    [InlineData("99999999999", PdfDocumentOpenMode.Import)]
    [InlineData("99999999999", PdfDocumentOpenMode.Modify)]
    [InlineData("99999999999", PdfDocumentOpenMode.Append)]
    [InlineData("-1", PdfDocumentOpenMode.Append)]
    [InlineData("4.5", PdfDocumentOpenMode.Modify)]
    [InlineData("4.5", PdfDocumentOpenMode.Append)]
    [InlineData("/Four", PdfDocumentOpenMode.Modify)]
    [InlineData("/Four", PdfDocumentOpenMode.Append)]
    public void A_file_whose_trailer_size_is_invalid_opens(string size, PdfDocumentOpenMode mode)
    {
        using var document = PdfReader.Open(new MemoryStream(WithSize(size)), mode);

        Assert.Equal(1, document.PageCount);
    }

    // The page an Append save adds gets a number after the file's own objects.
    [Theory]
    [InlineData("99999999999")]
    [InlineData("-1")]
    [InlineData("4.5")]
    [InlineData("/Four")]
    public void An_append_save_of_a_file_whose_trailer_size_is_invalid_reopens(string size)
    {
        byte[] saved;
        using (var document = PdfReader.Open(new MemoryStream(WithSize(size)), PdfDocumentOpenMode.Append))
        {
            document.AddPage();
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        using var reopened = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Import);
        Assert.Equal(2, reopened.PageCount);
        Assert.Equal(new[] { 200.0, 200.0 }, new[] { reopened.Pages[0].Width.Point, reopened.Pages[0].Height.Point });
    }
}
