// Annotations stored directly in a page's /Annots array instead of by reference. Saving such a page failed with
// "This dictionary cannot be used anymore": the typed annotation replaced the dictionary, but the array kept the
// dead one. Found by the corpus round trip (veraPDF corpus). Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class DirectAnnotationTests
{
    static byte[] PageWithDirectAnnotation(string subtype) => TestPdf.Create(new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Annots [ << /Type /Annot /Subtype /{subtype} /Rect [10 10 50 50] /F 4 /Contents (direct) >> ] >>" });

    [Theory]
    [InlineData("Circle")]
    [InlineData("Square")]
    [InlineData("Text")]
    [InlineData("Link")]
    public void A_page_with_a_direct_annotation_saves_and_keeps_it(string subtype)
    {
        using var saved = new MemoryStream();
        using (var document = PdfReader.Open(new MemoryStream(PageWithDirectAnnotation(subtype)), PdfDocumentOpenMode.Modify))
            document.Save(saved);

        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Equal(1, reopened.Pages[0].Annotations.Count);
        var annotation = reopened.Pages[0].Annotations[0];
        Assert.Equal("/" + subtype, annotation.Elements.GetName(PdfAnnotation.Keys.Subtype));
        Assert.Equal("direct", annotation.Elements.GetString(PdfAnnotation.Keys.Contents));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("(text)")]
    public void An_annots_entry_that_is_not_a_dictionary_is_dropped(string entry)
    {
        var bytes = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Annots [ {entry} << /Type /Annot /Subtype /Square /Rect [10 10 50 50] >> ] >>" });

        using var saved = new MemoryStream();
        using (var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify))
        {
            Assert.IsType<PdfSquareAnnotation>(Assert.Single(document.Pages[0].Annotations));
            document.Save(saved);
        }
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import);
        Assert.IsType<PdfSquareAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
    }

    // An /Annots array that is also the page's /MediaBox holds numbers, not annotations. Opening dropped them from the
    // array itself, so saving wrote the page box as [].
    [Fact]
    public void Saving_keeps_a_page_box_that_is_also_the_annots_array()
    {
        var bytes = TestPdf.Create(new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox 4 0 R /Annots 4 0 R >>",
            "[0 0 240 200]" });

        using var saved = new MemoryStream();
        using (var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify))
        {
            Assert.Equal(0, document.Pages[0].Annotations.Count);
            document.Save(saved);
        }

        Assert.Equal(new[] { 0.0, 0, 240, 200 }, FileMediaBox(saved.ToArray()));
    }

#if NET8_0_OR_GREATER
    // 1,000 pages share one /Annots array that holds a number and a direct annotation with 20,000 coordinates. Opening
    // must not give every page a copy of its own (found in review of the first fix, which copied it for each page).
    [Fact]
    public void Pages_that_share_an_annots_array_are_not_copied_for_each_page()
    {
        const int pages = 1000;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(4, pages).Select(number => $"{number} 0 R"))}] /Count {pages} >>",
            $"[0 << /Type /Annot /Subtype /Ink /Rect [0 0 100 100] /InkList [[{string.Join(" ", Enumerable.Repeat("1", 20_000))}]] >>]",
        };
        for (int index = 0; index < pages; index++)
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] /Annots 3 0 R >>");
        var bytes = TestPdf.Create(objects.ToArray());

        long before = GC.GetAllocatedBytesForCurrentThread();
        using var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 50_000_000, $"{allocated / 1_000_000} MB allocated");
        Assert.Equal(1, document.Pages[pages - 1].Annotations.Count);
    }
#endif

    // The first page's /MediaBox as the file has it, before anything reads it as a rectangle. A page without a usable
    // box reads as US Letter, so the fixtures use another size.
    internal static double[] FileMediaBox(byte[] pdf)
    {
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        var item = document.Pages[0].Elements["/MediaBox"];
        var array = Assert.IsType<PdfArray>(item is PdfSharp.Pdf.Advanced.PdfReference reference ? reference.Value : item);
        return Enumerable.Range(0, array.Elements.Count).Select(array.Elements.GetReal).ToArray();
    }

    [Fact]
    public void Reading_a_direct_annotation_before_saving_also_works()
    {
        using var saved = new MemoryStream();
        using (var document = PdfReader.Open(new MemoryStream(PageWithDirectAnnotation("Circle")), PdfDocumentOpenMode.Modify))
        {
            Assert.IsType<PdfCircleAnnotation>(document.Pages[0].Annotations[0]);
            document.Save(saved);
        }

        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Equal(1, reopened.Pages[0].Annotations.Count);
    }
}
