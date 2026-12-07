// FreePDF refuses files beyond its limits with one exception type, PdfLimitExceededException, which names the option
// that raises the limit. Before it, a PdfReaderException marked in its Data, and for the signature verifier's
// MaxSignatures and MaxRevisions an InvalidOperationException. Original fixtures; MIT, see LICENSE.
using System.IO.Compression;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class LimitExceededExceptionTests
{
    static readonly string[] Start =
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    };

    [Fact]
    public void Arrays_nested_past_the_limit_are_refused_with_the_limit_exception()
    {
        var nested = new string('[', 300) + new string(']', 300);
        var bytes = TestPdf.Create(Start.Concat(new[] { "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>" }).ToArray(),
            _ => "/Junk " + nested);

        var refused = Assert.Throws<PdfLimitExceededException>(() => PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import));

        // No option raises the nesting limit. The key that earlier versions set is still there.
        Assert.Null(refused.Option);
        Assert.Equal(true, refused.Data["FreePDF.LimitExceeded"]);
        Assert.Equal(true, refused.Data[PdfLimitExceededException.DataKey]);
        Assert.IsAssignableFrom<PdfReaderException>(refused);
    }

    // zlib of count spaces, which as page content draws nothing.
    static byte[] Spaces(int count)
    {
        using var output = new MemoryStream();
        output.WriteByte(0x78);
        output.WriteByte(0xDA);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
        {
            var spaces = Encoding.ASCII.GetBytes(new string(' ', count));
            deflate.Write(spaces, 0, spaces.Length);
        }
        output.Write(new byte[4], 0, 4);
        return output.ToArray();
    }

    [Fact]
    public void A_stream_that_decodes_past_MaxDecodedStreamBytes_is_refused_with_the_option()
    {
        // As hex, because the fixture is written as text.
        var content = string.Concat(Spaces(100_000).Select(b => b.ToString("X2"))) + ">";
        var bytes = TestPdf.Create(Start.Concat(new[]
        {
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << >> >>",
            $"<< /Filter [/ASCIIHexDecode /FlateDecode] /Length {content.Length} >>\nstream\n{content}\nendstream",
        }).ToArray());

        using var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify,
            new PdfReaderOptions { MaxDecodedStreamBytes = 10_000 });
        var refused = Assert.Throws<PdfLimitExceededException>(() => XGraphics.FromPdfPage(document.Pages[0]));

        Assert.Equal("PdfReaderOptions.MaxDecodedStreamBytes", refused.Option);
        Assert.Contains("4 0 R", refused.Message);
    }

#if NET8_0_OR_GREATER
    // The file with an incremental update that replaces one object.
    static byte[] WithUpdate(byte[] first, int size, int number, string body)
    {
        var text = TestPdf.Latin1.GetString(first);
        var startXref = text.Substring(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9).Trim().Split('\n', '\r')[0];
        var update = new StringBuilder("\n");
        int offset = first.Length + update.Length;
        update.Append($"{number} 0 obj\n{body}\nendobj\n");
        int xref = first.Length + update.Length;
        update.Append($"xref\n{number} 1\n{offset:D10} 00000 n\r\ntrailer\n<< /Size {size} /Root 1 0 R /Prev {startXref} >>\nstartxref\n{xref}\n%%EOF\n");
        return first.Concat(TestPdf.Latin1.GetBytes(update.ToString())).ToArray();
    }

    // Two signature fields in the first revision; an update empties the form. The earlier revision has more signatures
    // than MaxSignatures: that refusal names MaxSignatures, and is not taken for a revision that cannot be read.
    [Fact]
    public async Task Signatures_past_MaxSignatures_in_an_earlier_revision_are_refused_with_the_option()
    {
        var first = TestPdf.Create(new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            "<< /FT /Sig /T (first) /V << /Type /Sig /ByteRange [0 1 10 10] /Contents <00> >> >>",
            "<< /FT /Sig /T (second) /V << /Type /Sig /ByteRange [0 2 10 10] /Contents <00> >> >>",
        });
        var file = WithUpdate(first, 6, 1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] >> >>");

        var refused = await Assert.ThrowsAsync<PdfLimitExceededException>(() => PdfSharp.Pdf.Signatures.PdfSignatureVerifier.VerifyAsync(file,
            new PdfSharp.Pdf.Signatures.PdfSignatureVerificationOptions { MaxSignatures = 1 }));

        Assert.Equal("PdfSignatureVerificationOptions.MaxSignatures", refused.Option);
        Assert.DoesNotContain("earlier revision", refused.Message);
    }

    // An earlier revision with arrays nested past the limit, and an update that drops them: the refusal of the earlier
    // revision is a limit refusal too, and wraps the one from reading it.
    [Fact]
    public async Task An_earlier_revision_past_the_limits_is_refused_with_the_limit_exception()
    {
        var first = TestPdf.Create(Start.Concat(new[]
        {
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
            "<< /Length 5 0 R >>\nstream\nx\nendstream",
            new string('[', 300) + new string(']', 300),
        }).ToArray());
        var file = WithUpdate(first, 6, 5, "1");

        var refused = await Assert.ThrowsAsync<PdfLimitExceededException>(() => PdfSharp.Pdf.Signatures.PdfSignatureVerifier.VerifyAsync(file));

        Assert.Contains("earlier revision", refused.Message);
        Assert.Null(refused.Option);
        Assert.IsType<PdfLimitExceededException>(refused.InnerException);
    }
#endif
}
