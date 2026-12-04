// The default encryption is AES-256: encryption version 5, revision 6, the AESV3 crypt filter, in a PDF 2.0 file
// (ISO 32000-2 7.6.4). It was AES-128 (version 4, revision 4, AESV2) in a PDF 1.7 file. PdfDefaultEncryption.V4UsingAES
// still writes that one, for readers without AES-256. A file opened for an update, or with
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

    // Encryption version 5 has one crypt filter method, AESV3 (ISO 32000-2 7.6.5), so a crypt filter of the file's
    // earlier encryption moves to it too, not only StdCF.
    [Fact]
    public void An_AES_128_file_with_its_own_crypt_filter_encrypted_again_gets_AES_256()
    {
        var original = WithOwnCryptFilter();
        AssertAes128(original);
        using var document = PdfReader.Open(new MemoryStream(original), "owner", PdfDocumentOpenMode.Modify);
        document.SecuritySettings.UserPassword = "user";
        document.SecuritySettings.OwnerPassword = "owner";

        var pdf = Saved(document);

        AssertAes256(pdf);
        AssertOpens(pdf);
        using var reopened = PdfReader.Open(new MemoryStream(pdf), "user", PdfDocumentOpenMode.Import);
        Assert.Equal("Own crypt filter", reopened.Info.Title);
        var filters = reopened.SecurityHandler.Elements.GetDictionary("/CF")!;
        Assert.Equal("/AESV3", filters.Elements.GetDictionary("/MyCF")!.Elements.GetName("/CFM"));
        Assert.Equal("/MyCF", reopened.SecurityHandler.Elements.GetName("/StmF"));
    }

    // SASLprep reads a character outside the Basic Multilingual Plane as a surrogate pair.
    [Fact]
    public void A_password_with_a_character_outside_the_BMP_opens_the_file()
    {
        const string password = "user\U0001F600";

        var pdf = Encrypted(null, password);

        AssertAes256(pdf);
        using (var read = PdfReader.Open(new MemoryStream(pdf), password, PdfDocumentOpenMode.Import))
            Assert.Equal(1, read.PageCount);
        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(pdf), "user", PdfDocumentOpenMode.Import));
    }

    // Half a surrogate pair is no character. The Unicode normalization before SASLprep refuses it.
    [Fact]
    public void A_password_ending_in_half_a_surrogate_pair_is_refused()
    {
        var exception = Record.Exception(() => Encrypted(null, "user\uD83D"));

        Assert.IsType<ArgumentException>(exception);
        Assert.Contains("password", exception!.Message);
    }

    // The version an encryption needs wins over a lower one the caller sets after choosing the encryption.
    [Theory]
    [InlineData(null, 16, "%PDF-2.0")]
    [InlineData(PdfDefaultEncryption.V4UsingAES, 14, "%PDF-1.6")]
    public void A_lower_version_set_after_the_password_is_raised_to_what_the_encryption_needs(
        PdfDefaultEncryption? encryption, int version, string header)
    {
        var pdf = Encrypted(encryption, then: document => document.Version = version);

        Assert.StartsWith(header, TestPdf.Latin1.GetString(pdf, 0, 8));
        AssertOpens(pdf);
    }

    // One page, encrypted with the given choice (none: only the passwords are set), owner password "owner".
    static byte[] Encrypted(PdfDefaultEncryption? encryption, string userPassword = "user", Action<PdfDocument>? then = null)
    {
        using var document = new PdfDocument();
        document.Options.Layout = PdfWriterLayout.Compact;
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, 10, 10, 50, 50);
        if (encryption is { } chosen)
            document.SecurityHandler.SetEncryption(chosen);
        document.SecuritySettings.UserPassword = userPassword;
        document.SecuritySettings.OwnerPassword = "owner";
        then?.Invoke(document);
        return Saved(document);
    }

    // AES-128 with a second AESV2 crypt filter, MyCF, that encrypts the streams and strings in place of StdCF.
    static byte[] WithOwnCryptFilter()
    {
        using var document = new PdfDocument();
        document.Options.Layout = PdfWriterLayout.Compact;
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, 10, 10, 50, 50);
        document.Info.Title = "Own crypt filter";
        var handler = document.SecurityHandler;
        handler.SetEncryptionToV4UsingAES();
        var own = handler.CreateCryptFilter();
        own.SetEncryptionToAESForV4();
        handler.AddCryptFilter("MyCF", own, asDefault: true);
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
