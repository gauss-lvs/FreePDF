// The signature verifier opens a file and each of its earlier revisions (7.19.0): the streams those openings decode share
// one budget, and an opening refused for a limit is not tried again in Import mode. Original fixtures, self-signed
// identities; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class SignatureOpeningBudgetTests
{
    const long Padding = 60L * 1024 * 1024;

    // Four object streams of 60 MiB each, decoded whenever the file or one of its revisions is opened, then three updates
    // and a signature. Each opening stays within its own budget (256 MiB here), and up to 7.18.1 each one had it in
    // full: the verifier opened the file and its four earlier revisions and decoded 1.2 GiB, and with 64 revisions about
    // 15 GiB. Since 7.19.0 one verification decodes at most four times what one opening may.
    [Fact]
    public async Task The_revisions_of_a_file_share_one_decode_budget()
    {
        using var certificate = SelfSigned();
        var pdf = PaddedObjectStreams(4);
        for (int index = 0; index < 3; index++)
            pdf = Update(pdf, document => document.Info.Title = $"Update {index}");
        pdf = Sign(pdf, certificate);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PdfSignatureVerifier.VerifyAsync(pdf, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.True(IsLimitRefusal(refused), refused.ToString());
    }

    // The same file without the updates: within the budget.
    [Fact]
    public async Task A_file_within_the_budget_is_checked()
    {
        using var certificate = SelfSigned();
        var pdf = Sign(PaddedObjectStreams(4), certificate);

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(pdf, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.Equal(PdfSignatureStatus.Valid, result.Status);
    }

    // Five object streams of 60 MiB: opening the file is refused at the fifth (256 MiB). Up to 7.18.1 the verifier then
    // opened it again in Import mode, which decoded the same streams again before it was refused too.
    [Fact]
    public async Task An_opening_refused_for_a_limit_is_not_retried()
    {
        var pdf = PaddedObjectStreams(5);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(IsLimitRefusal(Assert.ThrowsAny<Exception>(() => PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import))));
        long once = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        var verification = PdfSignatureVerifier.VerifyAsync(pdf);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => verification);

        Assert.True(IsLimitRefusal(refused), refused.ToString());
        Assert.True(allocated < once * 3 / 2, $"allocated {allocated:N0} bytes, one opening {once:N0}");
    }

    // A refusal for one of FreePDF's limits, or an exception that wraps one.
    static bool IsLimitRefusal(Exception? exception)
    {
        for (; exception != null; exception = exception.InnerException)
        {
            if (exception.Data.Contains("FreePDF.LimitExceeded"))
                return true;
        }
        return false;
    }

    // Objects 1 to 3 are the catalog, the page tree and a page; objects 4 to 3 + count are object streams, each holding
    // one small dictionary followed by 60 MiB of zero bytes (whitespace), a few kilobytes of Flate; the cross-reference
    // stream is the last object.
    static byte[] PaddedObjectStreams(int count)
    {
        using var file = new MemoryStream();
        void Text(string text)
        {
            var bytes = TestPdf.Latin1.GetBytes(text);
            file.Write(bytes, 0, bytes.Length);
        }
        int firstStream = 4, firstHeld = 4 + count, xrefNumber = 4 + 2 * count;
        var offsets = new long[xrefNumber + 1];
        Text("%PDF-1.7\n");
        var plain = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        };
        for (int number = 1; number <= 3; number++)
        {
            offsets[number] = file.Position;
            Text($"{number} 0 obj\n{plain[number - 1]}\nendobj\n");
        }
        for (int index = 0; index < count; index++)
        {
            var header = $"{firstHeld + index} 0 ";
            var data = Zlib(Encoding.ASCII.GetBytes(header + "<< /Padding true >>"), Padding);
            offsets[firstStream + index] = file.Position;
            Text($"{firstStream + index} 0 obj\n<< /Type /ObjStm /N 1 /First {header.Length} /Filter /FlateDecode /Length {data.Length} >>\nstream\n");
            file.Write(data, 0, data.Length);
            Text("\nendstream\nendobj\n");
        }
        offsets[xrefNumber] = file.Position;
        // Cross-reference stream rows with /W [1 4 2]: type, offset or object stream, generation or index.
        var rows = new MemoryStream();
        void Row(int type, long second, int third)
        {
            rows.WriteByte((byte)type);
            for (int shift = 24; shift >= 0; shift -= 8)
                rows.WriteByte((byte)(second >> shift));
            rows.WriteByte((byte)(third >> 8));
            rows.WriteByte((byte)third);
        }
        Row(0, 0, 65535);
        for (int number = 1; number < firstHeld; number++)
            Row(1, offsets[number], 0);
        for (int index = 0; index < count; index++)
            Row(2, firstStream + index, 0);
        Row(1, offsets[xrefNumber], 0);
        Text($"{xrefNumber} 0 obj\n<< /Type /XRef /Size {xrefNumber + 1} /W [1 4 2] /Root 1 0 R /Length {rows.Length} >>\nstream\n");
        file.Write(rows.ToArray(), 0, (int)rows.Length);
        Text($"\nendstream\nendobj\nstartxref\n{offsets[xrefNumber]}\n%%EOF\n");
        return file.ToArray();
    }

    // zlib of the data followed by `zeros` zero bytes, written in pieces so that the zeros are never held at once.
    static byte[] Zlib(byte[] data, long zeros)
    {
        using var output = new MemoryStream();
        output.WriteByte(0x78);
        output.WriteByte(0xDA);
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
        {
            deflate.Write(data, 0, data.Length);
            var block = new byte[1024 * 1024];
            for (long left = zeros; left > 0; left -= block.Length)
                deflate.Write(block, 0, (int)Math.Min(block.Length, left));
        }
        output.Write(new byte[4], 0, 4);   // the Adler-32 checksum, which no reader here checks
        return output.ToArray();
    }

    static byte[] Update(byte[] pdf, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Append);
        change(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static byte[] Sign(byte[] pdf, X509Certificate2 certificate)
        => Update(pdf, document => DigitalSignatureHandler.ForDocument(document,
            new PdfSharpDefaultSigner(certificate, PdfMessageDigestType.SHA256), new DigitalSignatureOptions()));

    static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FreePDF opening budget test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
#endif
