// The LZW decoder's work and state. Its table was made anew, with 8,192 entries and 256 strings, for every clear code, so
// a stream of clear codes allocated a thousand times what it decoded to. Its state was kept on the filter, which all
// documents of the process share, so streams that were decoded on several threads mixed. Original fixtures; MIT, see
// LICENSE.
using PdfSharp.Pdf.Filters;
using Xunit;

namespace FreePDF.RegressionTests;

public class LzwDecodeTests
{
    const int Clear = 256;
    const int End = 257;

    // 9-bit codes, most significant bit first (ISO 32000-1 7.4.4.2). The caller clears the table before it needs 10 bits.
    static byte[] Codes(IEnumerable<int> codes)
    {
        var bytes = new List<byte>();
        int buffer = 0, used = 0;
        foreach (var code in codes)
        {
            buffer = (buffer << 9) | code;
            used += 9;
            while (used >= 8)
            {
                bytes.Add((byte)(buffer >> (used - 8)));
                used -= 8;
                buffer &= (1 << used) - 1;
            }
        }
        if (used > 0)
            bytes.Add((byte)(buffer << (8 - used)));
        return bytes.ToArray();
    }

    // Each byte as a literal, with a clear code before every run of so many of them.
    static IEnumerable<int> Literals(byte[] data, int run)
    {
        for (var index = 0; index < data.Length; index++)
        {
            if (index % run == 0)
                yield return Clear;
            yield return data[index];
        }
        yield return End;
    }

    static byte[] Text(int length, int seed) => Enumerable.Range(0, length).Select(i => (byte)(33 + (i * 7 + seed * 13) % 90)).ToArray();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(200)]
    public void Literals_after_clear_codes_decode(int run)
    {
        var data = Text(5000, 1);
        Assert.Equal(data, Filtering.LzwDecode.Decode(Codes(Literals(data, run))));
    }

    // A clear code forgets the entries: one that names an entry from before it is damage, as it was.
    [Fact]
    public void A_code_from_before_a_clear_code_is_not_read()
    {
        var known = Codes([Clear, 'A', 'B', 258, End]);
        Assert.Equal("ABAB"u8.ToArray(), Filtering.LzwDecode.Decode(known));

        var forgotten = Codes([Clear, 'A', 'B', 258, Clear, 258, End]);
        Assert.ThrowsAny<Exception>(() => Filtering.LzwDecode.Decode(forgotten));
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void Clear_codes_allocate_little()
    {
        var data = Text(200_000, 1);
        var lzw = Codes(Literals(data, 1));
        Filtering.LzwDecode.Decode(lzw.AsSpan(0, 64).ToArray());

        long before = GC.GetAllocatedBytesForCurrentThread();
        var decoded = Filtering.LzwDecode.Decode(lzw);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(data, decoded);
        Assert.True(allocated < 32 * 1024 * 1024, $"{allocated / (1024 * 1024)} MiB allocated for {data.Length} bytes");
    }
#endif

    // The filter is one object for the whole process. Documents that are read on several threads must not see one
    // another's data.
    [Fact]
    public void Streams_decoded_on_several_threads_do_not_mix()
    {
        var inputs = Enumerable.Range(0, 8).Select(seed => Text(20_000, seed)).ToArray();
        var encoded = inputs.Select(data => Codes(Literals(data, 200))).ToArray();
        var wrong = 0;
        using var start = new System.Threading.Barrier(inputs.Length);
        var threads = inputs.Select((data, index) => new System.Threading.Thread(() =>
        {
            start.SignalAndWait();
            for (var round = 0; round < 50; round++)
            {
                byte[] decoded;
                try
                {
                    decoded = Filtering.LzwDecode.Decode(encoded[index])!;
                }
                catch (Exception)
                {
                    decoded = [];
                }
                if (!data.SequenceEqual(decoded))
                    System.Threading.Interlocked.Increment(ref wrong);
            }
        }) { IsBackground = true }).ToList();
        threads.ForEach(thread => thread.Start());
        Assert.All(threads, thread => Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "A thread did not end."));

        Assert.True(wrong == 0, $"{wrong} of {inputs.Length * 50} streams decoded to something else");
    }
}
