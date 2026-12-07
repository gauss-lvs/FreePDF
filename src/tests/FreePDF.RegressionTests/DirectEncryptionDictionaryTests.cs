// Encrypted files whose trailer holds the encryption dictionary directly (as MuPDF writes them) instead of an
// indirect reference. ISO 32000 allows both. Found by the corpus round trip. Original fixtures; MIT, see LICENSE.
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class DirectEncryptionDictionaryTests
{
    // A one-page PDF with a filled rectangle, encrypted by FreePDF, then rewritten so that the trailer carries the
    // encryption dictionary itself. The indirect object stays in the file, unreferenced; xref offsets do not change
    // because only the trailer, after the cross-reference table, is edited.
    internal static byte[] DirectlyEncrypted(bool aes256, string userPassword)
    {
        using var document = new PdfDocument();
        // The splice below edits the file as text, in the compact layout.
        document.Options.Layout = PdfWriterLayout.Compact;
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawRectangle(XBrushes.Red, 10, 10, 50, 50);
        if (aes256) document.SecurityHandler.SetEncryptionToV5();
        else document.SecurityHandler.SetEncryptionToV4UsingAES();
        document.SecuritySettings.UserPassword = userPassword;
        document.SecuritySettings.OwnerPassword = "owner";
        using var stream = new MemoryStream();
        document.Save(stream);

        var text = TestPdf.Latin1.GetString(stream.ToArray());
        var trailerAt = text.LastIndexOf("trailer", StringComparison.Ordinal);
        Assert.True(trailerAt > 0, "Expected a classic trailer.");
        var reference = Regex.Match(text.Substring(trailerAt), @"/Encrypt\s+(\d+)\s+(\d+)\s+R");
        Assert.True(reference.Success, "Expected an indirect /Encrypt in the trailer.");
        var body = Regex.Match(text, $@"(?<!\d){reference.Groups[1].Value}\s+{reference.Groups[2].Value}\s+obj\s*(<<.*?>>)\s*endobj", RegexOptions.Singleline);
        Assert.True(body.Success, "Expected the encryption dictionary object.");
        var trailer = text.Substring(trailerAt).Replace(reference.Value, "/Encrypt " + body.Groups[1].Value);
        return TestPdf.Latin1.GetBytes(text.Substring(0, trailerAt) + trailer);
    }

    // The same file with a cross-reference stream in place of the table and trailer; the stream holds the encryption
    // dictionary directly. With keep, the catalog also refers to the stream, so a save still writes it as an object.
    static byte[] DirectlyEncryptedInStream(bool aes256, bool keep)
    {
        var text = TestPdf.Latin1.GetString(DirectlyEncrypted(aes256, "user"));
        var tableAt = text.LastIndexOf("\nxref", StringComparison.Ordinal) + 1;
        // Comment lines can come before startxref; a Debug build writes two.
        var trailer = Regex.Match(text.Substring(tableAt), @"trailer\s*<<(.*)>>\s*(?:%[^\n]*\n\s*)*startxref", RegexOptions.Singleline);
        Assert.True(trailer.Success, "Expected a classic trailer.");
        var size = int.Parse(Regex.Match(trailer.Groups[1].Value, @"/Size\s+(\d+)").Groups[1].Value);
        var body = text.Substring(0, tableAt);
        if (keep)
        {
            Assert.Single(Regex.Matches(body, @"/Type\s*/Catalog"));
            body = Regex.Replace(body, @"/Type\s*/Catalog", $"/Type/Catalog/Keep {size} 0 R");
        }
        var offsets = new long[size + 1];
        foreach (Match obj in Regex.Matches(body, @"(?m)^(\d+) 0 obj"))
            offsets[int.Parse(obj.Groups[1].Value)] = obj.Index;
        offsets[size] = body.Length;
        var data = new MemoryStream();
        for (int number = 0; number <= size; number++)
        {
            var offset = offsets[number];
            if (offset == 0)
                data.Write(new byte[] { 0, 0, 0, 0, 0, 0xFF, 0xFF }, 0, 7);
            else
                data.Write(new[] { (byte)1, (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset, (byte)0, (byte)0 }, 0, 7);
        }
        var entries = Regex.Replace(trailer.Groups[1].Value, @"/Size\s+\d+", "");
        var stream = $"{size} 0 obj\n<< /Type /XRef /Size {size + 1} /W [1 4 2] /Index [0 {size + 1}] {entries} /Length {data.Length} >>\nstream\n";
        var end = $"\nendstream\nendobj\nstartxref\n{body.Length}\n%%EOF\n";
        return TestPdf.Latin1.GetBytes(body + stream).Concat(data.ToArray()).Concat(TestPdf.Latin1.GetBytes(end)).ToArray();
    }

    static string Content(PdfDocument document) =>
        TestPdf.Latin1.GetString(document.Pages[0].Contents.Elements.GetDictionary(0)!.Stream!.UnfilteredValue);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_user_password_is_required(bool aes256)
    {
        var bytes = DirectlyEncrypted(aes256, "user");

        var refused = Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import));
        Assert.Contains("password", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_user_password_decrypts_the_content(bool aes256)
    {
        var bytes = DirectlyEncrypted(aes256, "user");

        using var document = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import);

        Assert.Contains(" re", Content(document));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_owner_only_file_opens_for_reading_but_not_for_editing_without_the_owner_password(bool aes256)
    {
        var bytes = DirectlyEncrypted(aes256, "");

        using (var reading = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import))
            Assert.Contains(" re", Content(reading));
        var refused = Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify));
        Assert.Contains("owner password", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_owner_password_allows_editing_and_the_saved_file_stays_readable(bool aes256)
    {
        var bytes = DirectlyEncrypted(aes256, "user");

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(bytes), "owner", PdfDocumentOpenMode.Modify))
            editing.Save(saved);
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), "user", PdfDocumentOpenMode.Import);

        Assert.Contains(" re", Content(reopened));
    }

    // A save that keeps the file's encryption writes the handler as an object of its own. The dictionary was still the
    // trailer's direct value, so the save threw ("already used as a direct one").
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_saved_with_its_own_encryption_stays_readable(bool aes256)
    {
        var bytes = DirectlyEncrypted(aes256, "user");

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(bytes), "owner", PdfDocumentOpenMode.Modify,
                   new PdfReaderOptions { DoNotResetEncryption = true }))
        {
            editing.Info.Title = "Saved again";
            editing.Save(saved);
        }

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), "user", PdfDocumentOpenMode.Import);
        Assert.Contains(" re", Content(reopened));
        Assert.Equal("Saved again", reopened.Info.Title);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_file_whose_cross_reference_stream_holds_the_encryption_dictionary_is_saved_with_it(bool aes256, bool keep)
    {
        var bytes = DirectlyEncryptedInStream(aes256, keep);
        using (var reading = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import))
            Assert.Contains(" re", Content(reading));

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(bytes), "owner", PdfDocumentOpenMode.Modify,
                   new PdfReaderOptions { DoNotResetEncryption = true }))
        {
            editing.Info.Title = "Saved again";
            editing.Save(saved);
        }

        // The encryption dictionary is written once, as the trailer's object, and not inside another dictionary.
        Assert.DoesNotMatch(new Regex(@"/Encrypt\s*\d+\s+\d+\s+obj"), TestPdf.Latin1.GetString(saved.ToArray()));
        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(saved.ToArray()), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), "user", PdfDocumentOpenMode.Import);
        Assert.Contains(" re", Content(reopened));
        Assert.Equal("Saved again", reopened.Info.Title);
    }

    // A wrong 'startxref' makes the parser rebuild the cross-reference table and the trailer; the rebuilt trailer
    // takes its encryption dictionary from the file's trailer.
    static byte[] DirectlyEncryptedWithAWrongStartXRef(bool aes256)
    {
        var text = TestPdf.Latin1.GetString(DirectlyEncrypted(aes256, "user"));
        return TestPdf.Latin1.GetBytes(Regex.Replace(text, @"startxref\s+\d+", "startxref\n9"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rebuilt_file_is_decrypted_with_the_user_password(bool aes256)
    {
        var bytes = DirectlyEncryptedWithAWrongStartXRef(aes256);

        using var document = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import);

        Assert.Contains(" re", Content(document));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rebuilt_file_opens_for_editing_with_the_owner_password_and_saves_a_readable_file(bool aes256)
    {
        var bytes = DirectlyEncryptedWithAWrongStartXRef(aes256);

        using var saved = new MemoryStream();
        using (var editing = PdfReader.Open(new MemoryStream(bytes), "owner", PdfDocumentOpenMode.Modify))
            editing.Save(saved);
        using var reopened = PdfReader.Open(new MemoryStream(saved.ToArray()), "user", PdfDocumentOpenMode.Import);

        Assert.Contains(" re", Content(reopened));
    }
}
