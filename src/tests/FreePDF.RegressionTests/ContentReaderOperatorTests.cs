// ContentReader.ReadContent threw a NullReferenceException for an operator it did not know (ISO 32000-1 7.8.2 allows
// them between BX and EX), and cut an operator at an underscore or a digit, so "d0" (Type 3 glyph width) read as "d"
// with a stray number. An operator is every regular character up to white-space or a delimiter (7.2.2); one this
// library does not know is kept with its operands and written back unchanged. Found on 7.20.0.
// Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using Xunit;

namespace FreePDF.RegressionTests;

public class ContentReaderOperatorTests
{
    static CSequence Read(string content) => ContentReader.ReadContent(TestPdf.Latin1.GetBytes(content));

    static COperator[] Operators(CSequence sequence) => sequence.OfType<COperator>().ToArray();

    static string Describe(COperator op) => $"{op.Name}:{op.OpCode.OpCodeName}:{op.Operands.Count}";

    [Theory]
    [InlineData("q foo Q", "q:q:0 foo:Unknown:0 Q:Q:0")]
    [InlineData("1 2 bar 0 0 m", "bar:Unknown:2 m:m:2")]
    [InlineData("BX 1 vendor_op 2 @tag x.y EX", "BX:BX:0 vendor_op:Unknown:1 @tag:Unknown:1 x.y:Unknown:0 EX:EX:0")]
    [InlineData("750 0 d0", "d0:d0:2")]
    [InlineData("750 0 0 0 750 750 d1", "d1:d1:6")]
    [InlineData("1 d0x 2 d", "d0x:Unknown:1 d:d:1")]
    public void An_operator_is_every_regular_character_and_an_unknown_one_is_kept(string content, string expected)
    {
        Assert.Equal(expected, String.Join(" ", Operators(Read(content)).Select(Describe)));
    }

    [Theory]
    [InlineData("q foo Q", "foo")]
    [InlineData("BX 1 vendor_op 2 @tag x.y EX", "vendor_op")]
    [InlineData("BX 1 vendor_op 2 @tag x.y EX", "@tag")]
    [InlineData("750 0 d0", "d0")]
    [InlineData("1 d0x 2 d", "d0x")]
    public void Writing_back_keeps_the_operator(string content, string token)
    {
        var written = Read(content).ToContent();

        Assert.Contains(token, written.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(written, Read(written).ToContent());
    }

    // true, false and null are values (ISO 32000-1 7.3.2 and 7.3.9), not operators, and an operator that this library
    // does not know may take them. Read as operators, they took the numbers before them, and an array wrote back
    // without those numbers.
    [Theory]
    [InlineData("BX [1 true 2 false 3 null] vendor_op EX", "BX:BX:0 vendor_op:Unknown:1 EX:EX:0", "[1 true 2 false 3 null]")]
    [InlineData("BX /Tag true vendor_op EX", "BX:BX:0 vendor_op:Unknown:2 EX:EX:0", "/Tag true")]
    [InlineData("BX null 1 false vendor_op EX", "BX:BX:0 vendor_op:Unknown:3 EX:EX:0", "null 1 false")]
    public void True_false_and_null_are_operands(string content, string expected, string operands)
    {
        var sequence = Read(content);
        var written = sequence.ToContent();

        Assert.Equal(expected, String.Join(" ", Operators(sequence).Select(Describe)));
        Assert.Contains(operands, written);
        var again = Read(written);
        Assert.Equal(expected, String.Join(" ", Operators(again).Select(Describe)));
        Assert.Equal(written, again.ToContent());
    }

    // An operator that this library does not know may take an array after other operands; the parser refused that
    // ("Array within array..."), and text extraction lost the rest of the stream.
    [Theory]
    [InlineData("BX true [1] vendor_op EX", "BX:BX:0 vendor_op:Unknown:2 EX:EX:0", "true [1]")]
    [InlineData("BX 1 [2] vendor_op EX", "BX:BX:0 vendor_op:Unknown:2 EX:EX:0", "[2]")]
    // The writer puts no space next to a bracket.
    [InlineData("BX [1 [2] 3] /A [4] vendor_op EX", "BX:BX:0 vendor_op:Unknown:3 EX:EX:0", "[1[2]3]/A [4]")]
    public void An_array_may_follow_other_operands(string content, string expected, string operands)
    {
        var sequence = Read(content);
        var written = sequence.ToContent();

        Assert.Equal(expected, String.Join(" ", Operators(sequence).Select(Describe)));
        Assert.Contains(operands, written);
        var again = Read(written);
        Assert.Equal(expected, String.Join(" ", Operators(again).Select(Describe)));
        Assert.Equal(written, again.ToContent());
    }

    [Theory]
    [InlineData("BX true [1] vendor_op EX ")]
    [InlineData("BX 1 [2] vendor_op EX ")]
    public void Text_extraction_reads_on_after_an_array_that_follows_other_operands(string compatibility)
    {
        var page = TextPdf.Page(compatibility + "BT /F1 12 Tf 72 700 Td (kept) Tj ET",
            TextPdf.Standard("/Helvetica", _ => new PdfName("/WinAnsiEncoding")));

        Assert.Equal("kept", TextPdf.Text(page));
    }

    // A literal that a caller builds is written exactly as it is, also inline image data.
    [Fact]
    public void A_literal_is_written_as_it_is()
    {
        var sequence = new CSequence { new CLiteral("BI /W 1 /H 1 /BPC 8 /CS /G ID "), new CLiteral("\0 EI\n") };

        Assert.Equal("BI /W 1 /H 1 /BPC 8 /CS /G ID \0 EI\n", sequence.ToContent());
    }

    // Text extraction skipped a keyword as an operator it does not know, and with it the strings before it in a TJ
    // array.
    [Fact]
    public void Text_extraction_keeps_the_strings_around_a_keyword_in_an_array()
    {
        var page = TextPdf.Page("BT /F1 12 Tf 72 700 Td [(a) true (b)] TJ ET",
            TextPdf.Standard("/Helvetica", _ => new PdfName("/WinAnsiEncoding")));

        Assert.Equal("ab", TextPdf.Text(page));
    }

    [Fact]
    public void An_unknown_name_gives_an_unknown_operator_of_that_name()
    {
        var op = OpCodes.OperatorFromName("vendor_op");

        Assert.Equal("vendor_op", op.Name);
        Assert.Equal(OpCodeName.Unknown, op.OpCode.OpCodeName);
        Assert.Equal(-1, op.OpCode.Operands);
    }

    // Unknown is the last member, so the values that callers compiled against stay the same.
    [Fact]
    public void Unknown_comes_after_every_operator_that_was_there()
    {
        Assert.Equal(Enum.GetValues(typeof(OpCodeName)).Cast<OpCodeName>().Max(), OpCodeName.Unknown);
        Assert.Equal((int)OpCodeName.QuoteDouble + 1, (int)OpCodeName.Unknown);
    }
}
