// What a later update changes after a signature, as a viewer reads the file (7.19.0): an object that a newer
// cross-reference section frees or gives another generation is gone, a string is its bytes, and a number is its value.
// Original fixtures, self-signed identities; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using FreePDF.Lab.Fixtures;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class SignatureParsedComparisonTests
{
    // A page that writes "Signed text" with its content stream, object 4; object 6 is a dictionary nothing refers to.
    static readonly string[] TextPage =
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        Stream("", "BT /F1 24 Tf 72 700 Td (Signed text) Tj ET"),
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Unused true >>",
    ];

    // A newer section that marks the content stream free deletes it (ISO 32000-1 7.5.6): a viewer shows an empty page.
    // The reader took the older section's entry instead, so the signature stayed Valid.
    [Fact]
    public async Task A_later_update_that_frees_a_signed_object_is_not_valid()
    {
        var result = await Verify(TextPage, pdf => Update(pdf, [], free: [(4, 1)]));

        Assert.NotEqual(PdfSignatureStatus.Valid, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("object 4", StringComparison.Ordinal));
    }

    // A newer section that gives object number 4 generation 1: "4 0 R" no longer names an object, so a viewer shows an
    // empty page. The reader kept generation 0 from the older section and resolved the page's content to it.
    [Fact]
    public async Task A_later_update_that_gives_a_signed_object_a_new_generation_is_not_valid()
    {
        var result = await Verify(TextPage, pdf => Update(pdf, [(4, 1, Stream("", ""))]));

        Assert.NotEqual(PdfSignatureStatus.Valid, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("object 4", StringComparison.Ordinal));
    }

    // Freeing an object that nothing refers to changes nothing a viewer shows.
    [Fact]
    public async Task A_later_update_that_frees_an_object_nothing_uses_is_valid()
    {
        var result = await Verify(TextPage, pdf => Update(pdf, [], free: [(6, 1)]));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    // A hybrid file: its newest section marks object 8 free in the table and lists it in its /XRefStm, which a viewer
    // reads before the older sections (7.5.8.4).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_signed_hybrid_file_with_a_later_update_is_valid(bool newerObject)
    {
        using var certificate = SelfSigned();
        var signed = Sign(PdfFixtureData.Hybrid(newerObject), certificate);
        var updated = Update(signed, [(Size(signed), 0, "<< /Title (Later) >>")], trailer: number => $"/Info {number} 0 R");

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    // An Indexed colour space's lookup is bytes. <FEFF0000FF00> and <FFFE000000FF> read as the same UTF-16 text, but
    // colour 1 is green in one and blue in the other.
    [Fact]
    public async Task A_change_to_the_bytes_of_a_string_that_reads_as_the_same_text_is_seen()
    {
        static string Image(string lookup) => Stream(
            $"/Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace [/Indexed /DeviceRGB 1 {lookup}] /BitsPerComponent 8 ", "\u0000\u0001");
        string[] page =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << /Im 5 0 R >> >> >>",
            Stream("", "q 200 0 0 100 72 500 cm /Im Do Q"),
            Image("<FEFF0000FF00>"),
        ];

        var result = await Verify(page, pdf => Update(pdf, [(5, 0, Image("<FFFE000000FF>"))]));

        Assert.NotEqual(PdfSignatureStatus.Valid, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("object 5", StringComparison.Ordinal));
    }

    // A form's /Matrix scale of 0.00000001, drawn at a scale of 100,000,000: 0.00000004 draws the square four times as
    // large. Written with seven decimals, both are 0.
    [Fact]
    public async Task A_change_to_a_number_below_what_the_writer_writes_is_seen()
    {
        static string Form(string scale) => Stream($"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Matrix [{scale} 0 0 {scale} 0 0] ", "0 0 10 10 re f");
        string[] page =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream("", "q 100000000 0 0 100000000 72 500 cm /F Do Q"),
            Form("0.00000001"),
        ];

        var result = await Verify(page, pdf => Update(pdf, [(5, 0, Form("0.00000004"))]));

        Assert.NotEqual(PdfSignatureStatus.Valid, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("object 5", StringComparison.Ordinal));
    }

    // An integer above 2^53 and a real: as doubles both are 9007199254740992, but the values differ.
    [Fact]
    public async Task A_change_from_a_large_integer_to_a_nearby_real_is_seen()
    {
        var page = TextPage.ToArray();
        page[4] = page[4].Replace("/Type /Font ", "/Type /Font /PrivateCounter 9007199254740993 ");

        var result = await Verify(page, pdf => Update(pdf, [(5, 0, page[4].Replace("9007199254740993", "9007199254740992.0"))]));

        Assert.NotEqual(PdfSignatureStatus.Valid, result.Status);
        Assert.Contains(result.Reasons, reason => reason.Contains("object 5", StringComparison.Ordinal));
    }

    // Object 7 is check box A's appearance dictionary and also check box B's dictionary of normal states; B shows its
    // state /Yes, object 9. An update to that appearance is filling in the form.
    [Fact]
    public async Task An_update_to_a_state_of_a_dictionary_that_is_also_another_widgets_appearance_dictionary_is_valid()
    {
        static string Square(string fill) => Stream("/Type /XObject /Subtype /Form /BBox [0 0 10 10] ", $"{fill} g 0 0 10 10 re f");
        string[] form =
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [5 0 R 6 0 R] >>",
            Stream("", ""),
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (a) /Rect [100 100 110 110] /P 3 0 R /AP 7 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (b) /Rect [200 100 210 110] /P 3 0 R /AS /Yes /AP << /N 7 0 R >> >>",
            "<< /N 8 0 R /Yes 9 0 R >>",
            Square("0"),
            Square("0.5"),
        ];

        var result = await Verify(form, pdf => Update(pdf, [(9, 0, Square("1"))]));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    // The same values written another way are the same: a real for an integer, a hex string for a literal one, the keys
    // of a dictionary in another order.
    [Fact]
    public async Task An_object_written_again_with_the_same_values_is_valid()
    {
        const string content = "BT /F1 24 Tf 72 700 Td (Signed text) Tj ET";
        var page = TextPage.ToArray();
        page[3] = Stream("/Note (AB) /Count 1 ", content);

        var result = await Verify(page, pdf => Update(pdf,
        [
            (4, 0, $"<< /Length {content.Length} /Count 1.0 /Note <4142> >>\nstream\n{content}\nendstream"),
            (5, 0, "<< /BaseFont /Helvetica /Subtype /Type1 /Type /Font >>"),
        ]));

        Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join("; ", result.Reasons));
    }

    static async Task<PdfSignatureVerification> Verify(string[] objects, Func<byte[], byte[]> update)
    {
        using var certificate = SelfSigned();
        var updated = update(Sign(TestPdf.Create(objects), certificate));
        return Assert.Single(await PdfSignatureVerifier.VerifyAsync(updated, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));
    }

    static string Stream(string entries, string data) => $"<< {entries}/Length {data.Length} >>\nstream\n{data}\nendstream";

    static int Size(byte[] pdf) => int.Parse(Regex.Matches(TestPdf.Latin1.GetString(pdf), @"/Size\s+(\d+)").Last().Groups[1].Value, CultureInfo.InvariantCulture);

    // An incremental update written by hand (ISO 32000-1 7.5.6): the given objects and free entries, one subsection each.
    static byte[] Update(byte[] pdf, (int Number, int Generation, string Body)[] objects, (int Number, int Generation)[]? free = null,
        Func<int, string>? trailer = null)
    {
        var text = TestPdf.Latin1.GetString(pdf);
        int size = Size(pdf);
        var startXref = Regex.Matches(text, @"startxref\s+(\d+)").Last().Groups[1].Value;
        var root = Regex.Matches(text, @"/Root\s+(\d+\s+\d+\s+R)").Last().Groups[1].Value;
        var update = new StringBuilder("\n");
        var rows = new List<(int Number, string Row)>();
        foreach (var (number, generation, body) in objects)
        {
            rows.Add((number, $"{pdf.Length + update.Length:D10} {generation:D5} n\r\n"));
            update.Append(CultureInfo.InvariantCulture, $"{number} {generation} obj\n{body}\nendobj\n");
        }
        foreach (var (number, generation) in free ?? [])
            rows.Add((number, $"0000000000 {generation:D5} f\r\n"));
        int xref = pdf.Length + update.Length;
        update.Append("xref\n");
        foreach (var (number, row) in rows.OrderBy(row => row.Number))
            update.Append(CultureInfo.InvariantCulture, $"{number} 1\n{row}");
        int newSize = Math.Max(size, objects.Select(o => o.Number + 1).DefaultIfEmpty(0).Max());
        update.Append(CultureInfo.InvariantCulture,
            $"trailer\n<< /Size {newSize} /Root {root} /Prev {startXref} {trailer?.Invoke(size)} >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.Concat(TestPdf.Latin1.GetBytes(update.ToString())).ToArray();
    }

    static byte[] Sign(byte[] pdf, X509Certificate2 certificate)
    {
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Append);
        DigitalSignatureHandler.ForDocument(document, new PdfSharpDefaultSigner(certificate, PdfMessageDigestType.SHA256), new DigitalSignatureOptions());
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FreePDF parsed comparison test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
#endif
