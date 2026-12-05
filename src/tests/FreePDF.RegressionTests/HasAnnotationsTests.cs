// PdfPage.HasAnnotations read /Annots as a typed annotations array. A page whose /Annots is a dictionary, which the
// file format does not allow but a file can hold, made the property throw an InvalidOperationException, while
// PdfPage.Annotations reads the same page as having no annotations. The property also kept its first answer, so a
// page read as having no annotations still had none after one was added. Found on 7.20.0.
// Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class HasAnnotationsTests
{
    static byte[] PageWithAnnots(string annots, string? object4 = null)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Annots {annots} >>",
        };
        if (object4 != null)
            objects.Add(object4);
        return TestPdf.Create(objects.ToArray());
    }

    public static TheoryData<string, string?, PdfDocumentOpenMode> NotAnArray()
    {
        var data = new TheoryData<string, string?, PdfDocumentOpenMode>();
        foreach (var mode in new[] { PdfDocumentOpenMode.Import, PdfDocumentOpenMode.Modify, PdfDocumentOpenMode.Append })
        {
            data.Add("<< /Foo 1 >>", null, mode);
            data.Add("4 0 R", "<< /Foo 1 >>", mode);
            data.Add("5", null, mode);
            data.Add("/Foo", null, mode);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(NotAnArray))]
    public void A_page_whose_annots_is_not_an_array_has_no_annotations(string annots, string? object4, PdfDocumentOpenMode mode)
    {
        using var document = PdfReader.Open(new MemoryStream(PageWithAnnots(annots, object4)), mode);
        var page = document.Pages[0];

        Assert.False(page.HasAnnotations);
        Assert.Empty(page.Annotations);
    }

    [Fact]
    public void A_page_with_an_annotation_has_annotations()
    {
        var bytes = PageWithAnnots("[<< /Type /Annot /Subtype /Square /Rect [10 10 50 50] >>]");
        using var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);

        Assert.True(document.Pages[0].HasAnnotations);
    }

    [Fact]
    public void A_page_has_annotations_once_one_is_added()
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        Assert.False(page.HasAnnotations);

        page.AddWebLink(new PdfRectangle(new PdfSharp.Drawing.XRect(10, 10, 40, 40)), "https://example.com/");

        Assert.True(page.HasAnnotations);
    }
}
