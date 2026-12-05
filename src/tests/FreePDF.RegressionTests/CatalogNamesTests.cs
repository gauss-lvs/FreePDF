// PdfCatalog.GetNames read the catalog's /Metadata, not its /Names. Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class CatalogNamesTests
{
    static PdfDocument Open(string catalogEntries) => PdfReader.Open(new MemoryStream(TestPdf.Create(new[] {
        $"<< /Type /Catalog /Pages 2 0 R {catalogEntries} /Metadata 5 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        "<< /Dests << /Names [(chapter) [3 0 R /Fit]] >> >>",
        "<< /Type /Metadata /Subtype /XML /Length 7 >>\nstream\n<x:xmp>\nendstream",
    })), PdfDocumentOpenMode.Modify);

    [Fact]
    public void GetNames_gives_the_names_dictionary()
    {
        using var document = Open("/Names 4 0 R");

        var names = document.Catalog.GetNames();

        Assert.NotNull(names);
        Assert.NotNull(names.Elements.GetDictionary("/Dests"));
    }

    [Fact]
    public void GetNames_gives_null_for_a_document_without_one()
    {
        using var document = Open("");

        Assert.Null(document.Catalog.GetNames());
        Assert.Null(document.Catalog.Elements["/Names"]);
    }
}
