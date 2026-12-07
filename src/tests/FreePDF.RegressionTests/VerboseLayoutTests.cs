// The verbose writer layout (PdfDocumentOptions.Layout = Verbose) writes a statistics
// comment into the file. It wrote the user and owner passwords of an encrypted document in plain text, and it failed
// for documents whose /EmbeddedFiles name tree was read from a file. Original fixtures; MIT, see LICENSE.
using System.Text;
using FreePDF.Lab.Fixtures;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Attachments;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class VerboseLayoutTests
{
    // PdfDocumentInternals.WriteObject writes an object for a reader, with the content of a stream left out. The
    // writer leaves it out only in the verbose layout, and the helper took the document's layout, compact by default:
    // the whole stream was written.
    [Fact]
    public void Writing_an_object_leaves_out_the_content_of_its_stream()
    {
        using var document = new PdfDocument();
        var dictionary = new PdfDictionary(document);
        dictionary.CreateStream(Encoding.ASCII.GetBytes("secret stream payload"));
        document.Internals.AddObject(dictionary);

        using var output = new MemoryStream();
        document.Internals.WriteObject(output, dictionary);

        var text = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("stream content omitted", text);
        Assert.DoesNotContain("secret stream payload", text);
    }

    // A file whose bookmark has a /Title that is not text.
    static byte[] BookmarkWithANumberAsTitle() => TestPdf.Create(new[] {
        "<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 200] >>",
        "<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 1 >>",
        "<< /Title 42 /Parent 4 0 R /Dest [3 0 R /Fit] >>",
    });

    // Writing such a bookmark for reading must not throw: the dump is for looking at damaged objects.
    [Fact]
    public void Writing_a_bookmark_whose_title_is_not_text_for_reading_does_not_throw()
    {
        using var document = PdfReader.Open(new MemoryStream(BookmarkWithANumberAsTitle()), PdfDocumentOpenMode.Modify);
        var bookmark = document.Outlines[0];

        using var output = new MemoryStream();
        document.Internals.WriteObject(output, bookmark);

        Assert.Contains("/Title 42", Encoding.UTF8.GetString(output.ToArray()));
    }

    // The verbose layout writes each bookmark's title in a comment. A /Title that is not text made the save throw.
    [Fact]
    public void A_bookmark_whose_title_is_not_text_does_not_stop_a_save_in_the_verbose_layout()
    {
        using var document = PdfReader.Open(new MemoryStream(BookmarkWithANumberAsTitle()), PdfDocumentOpenMode.Modify);
        document.Options.Layout = PdfWriterLayout.Verbose;
        Assert.Single(document.Outlines);

        using var saved = new MemoryStream();
        document.Save(saved);

        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Single(reopened.Outlines);
    }

    [Fact]
    public void Verbose_layout_does_not_write_the_passwords_of_an_encrypted_document()
    {
        using var document = new PdfDocument();
        document.Options.Layout = PdfWriterLayout.Verbose;
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, 10, 10, 50, 50);
        document.SecurityHandler.SetEncryptionToV5();
        document.SecuritySettings.UserPassword = "secret-user-4711";
        document.SecuritySettings.OwnerPassword = "secret-owner-0815";

        using var saved = new MemoryStream();
        document.Save(saved);

        var text = TestPdf.Latin1.GetString(saved.ToArray());
        Assert.DoesNotContain("secret-user-4711", text);
        Assert.DoesNotContain("secret-owner-0815", text);
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), "secret-user-4711", PdfDocumentOpenMode.Import);
        Assert.Equal(1, reopened.PageCount);
    }

    [Fact]
    public void The_embedded_file_count_of_a_read_document_is_available()
    {
        using var document = PdfReader.Open(new MemoryStream(PreservationFixtures.Semantic()), PdfDocumentOpenMode.Modify);

        Assert.Equal(1, EmbeddedFilesManager.ForDocument(document).FileCount);
    }

    [Fact]
    public void A_typed_read_after_an_untyped_read_of_a_direct_dictionary_still_works()
    {
        // Debug builds read /EmbeddedFiles untyped before the verbose layout counts the files; that read marked the
        // direct dictionary as "transformation tried", and the typed read then failed with a type mismatch.
        using var document = PdfReader.Open(new MemoryStream(PreservationFixtures.Semantic()), PdfDocumentOpenMode.Modify);
        var names = document.Catalog.Elements.GetDictionary("/Names")!;
        Assert.NotNull(names.Elements.GetValue("/EmbeddedFiles"));

        Assert.Equal(1, EmbeddedFilesManager.ForDocument(document).FileCount);
    }

    [Fact]
    public void Verbose_layout_saves_a_read_document_with_embedded_files()
    {
        using var document = PdfReader.Open(new MemoryStream(PreservationFixtures.Semantic()), PdfDocumentOpenMode.Modify);
        document.Options.Layout = PdfWriterLayout.Verbose;

        using var saved = new MemoryStream();
        document.Save(saved);

        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import);
        Assert.Equal(1, reopened.PageCount);
    }
}
