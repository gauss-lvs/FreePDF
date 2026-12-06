// Reading PdfDocument.SecurityHandler, or a permission that reads it, on a file without encryption put an empty /Encrypt
// dictionary in the trailer. An Append save wrote it, and the saved file no longer opened ("protected with an
// encryption not supported"). Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class SecurityHandlerReadTests
{
    static byte[] Plain() => TestPdf.Create(new[] {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
    });

    static void Read(PdfDocument document, string what)
    {
        if (what == "SecurityHandler")
            _ = document.SecurityHandler;
        else
            _ = document.SecuritySettings.PermitPrint;
    }

    static byte[] Save(byte[] original, PdfDocumentOpenMode mode, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(original), mode);
        change(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    [Theory]
    [InlineData("SecurityHandler")]
    [InlineData("PermitPrint")]
    public void Reading_the_security_of_a_file_without_encryption_is_no_change(string what)
    {
        var original = Plain();

        var result = Save(original, PdfDocumentOpenMode.Append, document => Read(document, what));

        Assert.Equal(original, result);
    }

    [Theory]
    [InlineData("SecurityHandler", PdfDocumentOpenMode.Append)]
    [InlineData("SecurityHandler", PdfDocumentOpenMode.Modify)]
    [InlineData("PermitPrint", PdfDocumentOpenMode.Append)]
    [InlineData("PermitPrint", PdfDocumentOpenMode.Modify)]
    public void A_file_without_encryption_whose_security_was_read_saves_without_encryption(string what, PdfDocumentOpenMode mode)
    {
        var result = Save(Plain(), mode, document =>
        {
            Read(document, what);
            document.AddPage();
        });

        Assert.DoesNotContain("/Encrypt", TestPdf.Latin1.GetString(result));
        using var reopened = PdfReader.Open(new MemoryStream(result), PdfDocumentOpenMode.Import);
        Assert.Equal(2, reopened.PageCount);
    }

    // A new document that reads its security first and then sets a password is still encrypted.
    [Fact]
    public void A_new_document_whose_security_was_read_before_a_password_is_set_is_encrypted()
    {
        using var document = new PdfDocument();
        document.AddPage();
        _ = document.SecuritySettings.PermitPrint;
        document.SecuritySettings.UserPassword = "user";
        using var output = new MemoryStream();
        document.Save(output);

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(output.ToArray()), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(output.ToArray()), "user", PdfDocumentOpenMode.Import);
        Assert.Equal(1, reopened.PageCount);
    }
}
