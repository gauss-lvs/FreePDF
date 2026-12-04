// ContentReader.ReadContent read content in the lexer's default mode, which kept readings that text extraction had
// already left behind: a backslash before 8 or 9 became a control character, a number above the double range became
// Infinity (or an OverflowException on .NET Framework), inline image data that looks like an operator ended the image
// early, ">>" in a literal string ended an inline dictionary, and a string that starts with FE FF or FF FE was decoded
// as UTF-16 text, so its bytes changed when the content was written back. Found on 7.20.0.
// Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using Xunit;

namespace FreePDF.RegressionTests;

public class ContentReaderReadingTests
{
    static CSequence Read(string content) => ContentReader.ReadContent(TestPdf.Latin1.GetBytes(content));

    static string[] OperatorNames(CSequence sequence) => sequence.OfType<COperator>().Select(op => op.Name).ToArray();

    static CString TextOperand(CSequence sequence) => Assert.IsType<CString>(sequence.OfType<COperator>().First(op => op.Name == "Tj").Operands[0]);

    // ISO 32000-1 7.3.4.2: a backslash before a character that is not an escape is ignored.
    [Fact]
    public void A_backslash_before_8_or_9_is_ignored()
    {
        Assert.Equal("a8b9c", TextOperand(Read(@"(a\8b\9c) Tj")).Value);
    }

    [Theory]
    [InlineData(309)]
    [InlineData(400)]
    public void A_number_above_the_double_range_is_refused(int digits)
    {
        var number = "2" + new string('0', digits - 1);

        Assert.Throws<ContentReaderException>(() => Read(number + " 0 Td"));
    }

    // The data of an inline image is the last literal of the sequence, after the header.
    static string ImageData(CSequence sequence)
        => sequence.OfType<COperator>().SelectMany(op => op.Operands).OfType<CLiteral>().Last().Value;

    [Theory]
    [InlineData("q BI /W 3 /H 1 /BPC 8 /CS /G ID I(A EI Q 0 0 m", "I(A")]
    [InlineData("q BI /W 4 /H 1 /BPC 8 /CS /G ID xEIx EI Q 0 0 m", "xEIx")]
    // Data without a filter that holds white-space and EI: its length (3 bytes) says where it ends.
    [InlineData("q BI /W 3 /H 1 /BPC 8 /CS /G ID  EI EI Q 0 0 m", " EI")]
    [InlineData("q BI /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceRGB ID  EI EI Q 0 0 m", " EI")]
    [InlineData("q BI /W 24 /H 1 /IM true ID  EI EI Q 0 0 m", " EI")]
    [InlineData("q BI /W 1 /H 3 /BPC 8 /CS [/I /RGB 1 <000000FFFFFF>] ID  EI EI Q 0 0 m", " EI")]
    // A length that does not end at EI: the data ends at the first EI, as without a length.
    [InlineData("q BI /W 4 /H 1 /BPC 8 /CS /G ID abc EI Q 0 0 m", "abc")]
    // With a filter the length is not known.
    [InlineData("q BI /W 3 /H 1 /BPC 8 /CS /G /F /AHx ID 414 EI Q 0 0 m", "414")]
    public void Inline_image_data_that_looks_like_an_operator_is_data(string content, string data)
    {
        var sequence = Read(content);

        Assert.Equal(["q", "BI", "ID", "EI", "Q", "m"], OperatorNames(sequence));
        Assert.Equal(data, ImageData(sequence));
    }

    [Fact]
    public void A_literal_string_in_an_inline_dictionary_may_hold_two_angle_brackets()
    {
        var sequence = Read("/Span << /ActualText (a>>b) >> BDC (x) Tj EMC");

        // The reader keeps an inline dictionary as an operator named Dictionary.
        Assert.Equal(["Dictionary", "BDC", "Tj", "EMC"], OperatorNames(sequence));
        Assert.Contains("(a>>b)", sequence.ToContent());
    }

    // ISO 32000-1 9.4.3: the strings of text operators are character codes, not text strings.
    [Theory]
    [InlineData("(þÿ\u0000A\u0000B) Tj", "þÿ\u0000A\u0000B", CStringType.String)]
    [InlineData("(ÿþA\u0000B\u0000) Tj 0 0 m", "ÿþA\u0000B\u0000", CStringType.String)]
    [InlineData("<FEFF00410042> Tj", "þÿ\u0000A\u0000B", CStringType.HexString)]
    public void A_string_that_starts_with_a_byte_order_mark_keeps_its_bytes(string content, string bytes, CStringType type)
    {
        var text = TextOperand(Read(content));

        Assert.Equal(bytes, text.Value);
        Assert.Equal(type, text.CStringType);
    }

    // Written back, the content keeps the token as the file had it, and reads the same again.
    [Theory]
    [InlineData(@"(a\8b\9c) Tj", "(a8b9c)")]
    [InlineData("q BI /W 3 /H 1 /BPC 8 /CS /G ID I(A EI Q 0 0 m", "I(A")]
    [InlineData("q BI /W 3 /H 1 /BPC 8 /CS /G ID  EI EI Q 0 0 m", "ID  EI")]
    [InlineData("/Span << /ActualText (a>>b) >> BDC (x) Tj EMC", "(a>>b)")]
    [InlineData("(\u00FE\u00FF\u0000A\u0000B) Tj", "(\u00FE\u00FF\u0000A\u0000B)")]
    [InlineData("(\u00FF\u00FEA\u0000B\u0000) Tj 0 0 m", "(\u00FF\u00FEA\u0000B\u0000)")]
    [InlineData("<FEFF00410042> Tj", "<FEFF00410042>")]
    public void Writing_back_keeps_the_content(string content, string token)
    {
        var written = Read(content).ToContent();

        Assert.Contains(token, written);
        Assert.Equal(written, Read(written).ToContent());
    }
}
