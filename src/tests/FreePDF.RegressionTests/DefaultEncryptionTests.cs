// The default encryption is AES-256: encryption version 5, revision 6, the AESV3 crypt filter, in a PDF 2.0 file
// (ISO 32000-2 7.6.4). It was AES-128 (version 4, revision 4, AESV2) in a PDF 1.7 file. PdfDefaultEncryption.V4UsingAES
// still writes that one, for readers that know PDF 1.6 only. A file opened for an update, or with
// DoNotResetEncryption, keeps its own encryption. Original test code; MIT, see LICENSE.
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Security;
using Xunit;

namespace FreePDF.RegressionTests;

public class DefaultEncryptionTests
{
    [Fact]
    public void Passwords_alone_encrypt_with_AES_256()
    {
        var pdf = Encrypted(null);

        AssertAes256(pdf);
        AssertOpens(pdf);
    }

    [Fact]
    public void The_Default_encryption_is_AES_256()
    {
        var pdf = Encrypted(PdfDefaultEncryption.Default);

        AssertAes256(pdf);
        AssertOpens(pdf);
    }

    [Fact]
    public void V4UsingAES_still_writes_AES_128_in_a_PDF_1_7_file()
    {
        var pdf = Encrypted(PdfDefaultEncryption.V4UsingAES);

        AssertAes128(pdf);
        AssertOpens(pdf);
    }

    // Opening for Modify drops the file's encryption; passwords set again encrypt with the default.
    [Fact]
    public void An_AES_128_file_encrypted_again_after_opening_gets_AES_256()
    {
        using var document = PdfReader.Open(new MemoryStream(Encrypted(PdfDefaultEncryption.V4UsingAES)), "owner", PdfDocumentOpenMode.Modify);
        document.SecuritySettings.UserPassword = "user";
        document.SecuritySettings.OwnerPassword = "owner";

        var pdf = Saved(document);

        AssertAes256(pdf);
        AssertOpens(pdf);
    }

    [Fact]
    public void An_AES_128_file_updated_in_append_mode_keeps_AES_128()
    {
        var original = Encrypted(PdfDefaultEncryption.V4UsingAES);
        using var document = PdfReader.Open(new MemoryStream(original), "owner", PdfDocumentOpenMode.Append);
        document.Info.Title = "Updated";

        var pdf = Saved(document);

        Assert.True(pdf.Length > original.Length);
        Assert.Equal(original, pdf.Take(original.Length).ToArray());
        AssertAes128(pdf);
        using var reopened = PdfReader.Open(new MemoryStream(pdf), "user", PdfDocumentOpenMode.Import);
        Assert.Equal("Updated", reopened.Info.Title);
    }

    [Fact]
    public void An_AES_128_file_saved_with_DoNotResetEncryption_keeps_AES_128()
    {
        using var document = PdfReader.Open(new MemoryStream(Encrypted(PdfDefaultEncryption.V4UsingAES)), "owner",
            PdfDocumentOpenMode.Modify, new PdfReaderOptions { DoNotResetEncryption = true });
        document.Info.Title = "Saved again";

        var pdf = Saved(document);

        AssertAes128(pdf);
        AssertOpens(pdf);
    }

    // One page, encrypted with the given choice (none: only the passwords are set), user "user", owner "owner".
    static byte[] Encrypted(PdfDefaultEncryption? encryption)
    {
        using var document = new PdfDocument();
        document.Options.Layout = PdfWriterLayout.Compact;
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, 10, 10, 50, 50);
        if (encryption is { } chosen)
            document.SecurityHandler.SetEncryption(chosen);
        document.SecuritySettings.UserPassword = "user";
        document.SecuritySettings.OwnerPassword = "owner";
        return Saved(document);
    }

    static byte[] Saved(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static void AssertAes256(byte[] pdf)
    {
        Assert.StartsWith("%PDF-2.0", TestPdf.Latin1.GetString(pdf, 0, 8));
        var encrypt = EncryptDictionary(pdf);
        Assert.Matches(@"/V\s+5\b", encrypt);
        Assert.Matches(@"/R\s+6\b", encrypt);
        Assert.Contains("/AESV3", encrypt);
    }

    static void AssertAes128(byte[] pdf)
    {
        Assert.StartsWith("%PDF-1.7", TestPdf.Latin1.GetString(pdf, 0, 8));
        var encrypt = EncryptDictionary(pdf);
        Assert.Matches(@"/V\s+4\b", encrypt);
        Assert.Matches(@"/R\s+4\b", encrypt);
        Assert.Contains("/AESV2", encrypt);
    }

    // The user password opens the file for reading and the owner password for changing it; a wrong one opens neither.
    static void AssertOpens(byte[] pdf)
    {
        using (var read = PdfReader.Open(new MemoryStream(pdf), "user", PdfDocumentOpenMode.Import))
            Assert.Equal(1, read.PageCount);
        using (var changed = PdfReader.Open(new MemoryStream(pdf), "owner", PdfDocumentOpenMode.Modify))
            Assert.Equal(1, changed.PageCount);
        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(pdf), "wrong", PdfDocumentOpenMode.Import));
    }

    // The encryption dictionary the last trailer names. It is not encrypted, so it reads as text.
    static string EncryptDictionary(byte[] pdf)
    {
        var text = TestPdf.Latin1.GetString(pdf);
        var references = Regex.Matches(text, @"/Encrypt\s+(\d+)\s+(\d+)\s+R");
        Assert.True(references.Count > 0, "Expected an indirect /Encrypt in the trailer.");
        var reference = references[references.Count - 1];
        var body = Regex.Match(text, $@"(?<!\d){reference.Groups[1].Value}\s+{reference.Groups[2].Value}\s+obj\s*(<<.*?>>)\s*endobj",
            RegexOptions.Singleline);
        Assert.True(body.Success, "Expected the encryption dictionary object.");
        return body.Groups[1].Value;
    }
}
