// PdfCatalog.GetNames and GetOrCreateNames read the catalog's /Metadata, not its /Names. Original fixtures; MIT, see
// LICENSE.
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

    // GetOrCreateNames replaced the metadata with an empty name dictionary when the metadata had been read before.
    [Fact]
    public void GetOrCreateNames_creates_the_names_dictionary_and_keeps_the_metadata()
    {
        using var document = Open("");
        var metadata = document.Catalog.GetMetadata();

        var names = document.Catalog.GetOrCreateNames();

        Assert.NotNull(metadata);
        Assert.Same(metadata, document.Catalog.GetMetadata());
        Assert.Same(names, document.Catalog.GetNames());
        using var reopened = SaveAndReopen(document);
        Assert.Equal("/Metadata", reopened.Catalog.Elements.GetDictionary("/Metadata")!.Elements.GetName("/Type"));
        Assert.NotNull(reopened.Catalog.Elements.GetDictionary("/Names"));
    }

    // A /Dests dictionary held directly in /Names, read through the untyped elements first: reading the name
    // dictionary then left a dead dictionary in /Names, and the save threw.
    [Theory]
    [InlineData("GetNames")]
    [InlineData("HasNames")]
    [InlineData("Names")]
    public void A_direct_destination_tree_read_before_the_name_dictionary_is_saved(string read)
    {
        using var document = Open("/Names 4 0 R");
        _ = ((PdfDictionary)document.Catalog.Elements.GetReference("/Names")!.Value).Elements.GetDictionary("/Dests");

        switch (read)
        {
            case "GetNames": _ = document.Catalog.GetNames(); break;
            case "HasNames": _ = document.Catalog.HasNames; break;
            default: _ = document.Catalog.Names; break;
        }

        using var reopened = SaveAndReopen(document);
        var dests = reopened.Catalog.Elements.GetDictionary("/Names")!.Elements.GetDictionary("/Dests")!;
        Assert.Equal("chapter", dests.Elements.GetArray("/Names")!.Elements.GetString(0));
    }

    static PdfDocument SaveAndReopen(PdfDocument document)
    {
        using var saved = new MemoryStream();
        document.Save(saved);
        return PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Modify);
    }

    [Fact]
    public void GetNames_gives_null_for_a_document_without_one()
    {
        using var document = Open("");

        Assert.Null(document.Catalog.GetNames());
        Assert.Null(document.Catalog.Elements["/Names"]);
    }
}
