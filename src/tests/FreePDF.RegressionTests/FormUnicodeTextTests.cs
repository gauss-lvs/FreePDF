// Field values that the form's own font cannot write (text outside WinAnsi, or a font FreePDF does not encode with):
// drawn with an embedded font as a Type 0 font (ISO 32000-1 9.7), so they can be shown without NeedAppearances and
// can be flattened. Values the form's font can write are drawn as before. Original fixtures (FormFixture) and the
// synthetic test fonts; MIT, see LICENSE.
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.PdfA;
using Xunit;

namespace FreePDF.RegressionTests;

public class FormUnicodeTextTests
{
    public FormUnicodeTextTests() => TestFonts.Initialize();

    static PdfDocument Open() => PdfReader.Open(new MemoryStream(FormFixture.Create()), PdfDocumentOpenMode.Modify);

    static PdfFormFields Fields(PdfDocument document) => document.Catalog.GetAcroForm()!.Fields;

    static PdfDictionary Appearance(PdfDictionary widget) => widget.Elements.GetDictionary("/AP")!.Elements.GetDictionary("/N")!;

    static string Content(PdfDictionary widget) => TestPdf.Latin1.GetString(Appearance(widget).Stream!.UnfilteredValue);

    /// <summary>
    /// The appearance streams of the fixture's text and choice fields after values that Helvetica can write: single
    /// line, automatic size that must shrink, wrapped and centred lines, a right-aligned kid, a combo box, a list box.
    /// </summary>
    static string WinAnsiAppearances()
    {
        using var document = Open();
        var fields = Fields(document);
        var name = (PdfFormTextField)fields["name"]!;
        var parts = new List<string>();

        name.Text = "Ada (Countess) Lovelace Åse";
        parts.Add(Content(name));

        name.Elements.SetString("/DA", "/Helv 0 Tf 0.5 g");
        name.Text = "A value that is far too long for a field of two hundred points at twelve points";
        parts.Add(Content(name));

        name.Elements.SetString("/DA", "/Helv 9 Tf 1 0 0 rg");
        name.Elements.SetInteger("/Q", 1);
        name.SetFlag(PdfFormFieldFlags.Multiline);
        name.Text = "First line\nA second line that is long enough to be wrapped at the width of the field";
        parts.Add(Content(name));

        var city = (PdfFormTextField)fields["address.city"]!;
        city.Elements.SetInteger("/Q", 2);
        city.Text = "Oslo";
        parts.Add(Content(city));

        ((PdfFormComboBoxField)fields["country"]!).SelectedValue = "SE";
        parts.Add(Content(fields["country"]!));

        ((PdfFormListBoxField)fields["colour"]!).SelectedIndex = 1;
        parts.Add(Content(fields["colour"]!));

        return Rounded(String.Join("=====\n", parts));
    }

    /// <summary>
    /// Numbers with three decimals at most: .NET Framework and .NET write the last digits of a double differently.
    /// </summary>
    static string Rounded(string content) => System.Text.RegularExpressions.Regex.Replace(content, @"-?\d+\.\d+",
        match => Math.Round(double.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture), 3)
            .ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

    // What 7.17.0 drew for these values. The embedded font is for values Helvetica cannot write; these must not change.
    const string AppearancesOf7170 =
        "/Tx BMC\nq\n1 1 198 18 re W n\nBT\n/Helv 12 Tf 0 0 1 rg\n2 5.8 Td\n(Ada \\(Countess\\) Lovelace Åse) Tj\nET\nQ\nEMC\n" +
        "=====\n" +
        "/Tx BMC\nq\n1 1 198 18 re W n\nBT\n/Helv 5.946 Tf 0.5 g\n2 7.919 Td\n" +
        "(A value that is far too long for a field of two hundred points at twelve points) Tj\nET\nQ\nEMC\n" +
        "=====\n" +
        "/Tx BMC\nq\n1 1 198 18 re W n\nBT\n/Helv 9 Tf 1 0 0 rg\n1 0 0 1 82.999 9 Tm\n(First line) Tj\n" +
        "1 0 0 1 3.943 -1.35 Tm\n(A second line that is long enough to be wrapped) Tj\n" +
        "1 0 0 1 54.973 -11.7 Tm\n(at the width of the field) Tj\nET\nQ\nEMC\n" +
        "=====\n" +
        "/Tx BMC\nq\n1 1 198 18 re W n\nBT\n/Helv 10 Tf 0 g\n177.44 6.5 Td\n(Oslo) Tj\nET\nQ\nEMC\n" +
        "=====\n" +
        "/Tx BMC\nq\n1 1 138 18 re W n\nBT\n/Helv 10 Tf 0 g\n2 6.5 Td\n(Sweden) Tj\nET\nQ\nEMC\n" +
        "=====\n" +
        "/Tx BMC\nq\n1 1 138 58 re W n\nBT\n/Helv 10 Tf 0 g\n2 48 Td\n(Red) Tj\nET\n" +
        "0.6 0.75 0.86 rg 1 35 138 11.5 re f\nBT\n/Helv 10 Tf 0 g\n2 36.5 Td\n(Green) Tj\nET\n" +
        "BT\n/Helv 10 Tf 0 g\n2 25 Td\n(Blue) Tj\nET\nQ\nEMC\n";

    [Fact]
    public void Values_that_the_form_s_font_can_write_are_drawn_as_before()
    {
        Assert.Equal(AppearancesOf7170, WinAnsiAppearances());
    }

    // The test font "FreePDF Supplementary" has a space, A, U+0100 to U+0195, U+1D400 and U+1F600, each with a glyph
    // of its own. Helvetica's WinAnsi has none of these Polish capitals.
    const string Supplementary = "FreePDF Supplementary";
    const string Polish = "ŁAŃ ĆAŁA";

    static PdfDocument SaveAndReopen(PdfDocument document)
    {
        var saved = new MemoryStream();
        document.Save(saved, false);
        return PdfReader.Open(saved, PdfDocumentOpenMode.Import);
    }

    [Fact]
    public void A_value_outside_WinAnsi_is_drawn_with_an_embedded_composite_font()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)Fields(document)["name"]!;

        name.Text = Polish;

        Assert.False(form.NeedAppearances);
        using var reopened = SaveAndReopen(document);
        var widget = Fields(reopened)["name"]!;
        // One glyph index of two bytes for each character, as a hexadecimal string.
        Assert.Matches(@"<[0-9A-F]{32}> Tj", Content(widget));
        var fonts = Appearance(widget).Elements.GetDictionary("/Resources")!.Elements.GetDictionary("/Font")!;
        var font = fonts.Elements.GetDictionary(Assert.Single(fonts.Elements.Keys))!;
        Assert.Equal("/Type0", font.Elements.GetName("/Subtype"));
        Assert.Equal("/Identity-H", font.Elements.GetName("/Encoding"));
        Assert.NotNull(font.Elements.GetDictionary("/ToUnicode"));
        var descendant = font.Elements.GetArray("/DescendantFonts")!.Elements.GetDictionary(0)!;
        Assert.NotNull(descendant.Elements.GetDictionary("/FontDescriptor")!.Elements.GetDictionary("/FontFile2"));
    }

    [Fact]
    public void The_form_s_own_font_and_default_appearance_stay_as_they_are()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)Fields(document)["name"]!;

        name.Text = Polish;

        Assert.Equal("/Helv 12 Tf 0 0 1 rg", name.Elements.GetString("/DA"));
        Assert.Equal(["/Helv", "/ZaDb"], form.Elements.GetDictionary("/DR")!.Elements.GetDictionary("/Font")!.Elements.Keys);
        Assert.Equal(Polish, name.Text);
    }

    [Fact]
    public void A_flattened_value_outside_WinAnsi_is_read_back_from_the_page()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        ((PdfFormTextField)Fields(document)["name"]!).Text = Polish;

        document.Flatten();
        using var reopened = SaveAndReopen(document);

        Assert.Contains(Polish, PdfSharp.Pdf.Content.Text.PdfTextExtractor.GetText(reopened.Pages[0]));
    }

    // The name field is 200 wide with a 2 inset: right-aligned text starts at 198 minus its width in the embedded font.
    [Fact]
    public void Text_in_the_embedded_font_is_placed_with_that_font_s_widths()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)Fields(document)["name"]!;
        name.Elements.SetInteger("/Q", 2);

        name.Text = Polish;

        using var measure = PdfSharp.Drawing.XGraphics.CreateMeasureContext(new PdfSharp.Drawing.XSize(100, 100),
            PdfSharp.Drawing.XGraphicsUnit.Point, PdfSharp.Drawing.XPageDirection.Downwards);
        double width = measure.MeasureString(Polish, new PdfSharp.Drawing.XFont(Supplementary, 12)).Width;
        Assert.True(width > 10, $"the test font gives a width of {width}");
        var position = System.Text.RegularExpressions.Regex.Match(Content(name), @"(\S+) \S+ Td");
        Assert.True(position.Success);
        Assert.Equal(198 - width, double.Parse(position.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 3);
    }

    // "e" and a combining acute accent (U+0301) are one character of WinAnsi once they are composed. The value itself
    // stays as the caller gave it.
    [Fact]
    public void A_decomposed_character_that_WinAnsi_has_is_drawn_with_the_form_s_font()
    {
        using var document = Open();
        var name = (PdfFormTextField)Fields(document)["name"]!;

        name.Text = "Café";

        Assert.Contains("(Café) Tj", Content(name));
        Assert.Contains("/Helv 12 Tf", Content(name));
        Assert.Equal("Café", name.Text);
        Assert.False(document.Catalog.GetAcroForm()!.NeedAppearances);
    }

    // What stays as it was: no appearance, the viewer is asked to build one, and flattening refuses and changes nothing.
    static void AssertLeftToTheViewer(PdfDocument document, string value, string reason)
    {
        var form = document.Catalog.GetAcroForm()!;
        var name = (PdfFormTextField)form.Fields["name"]!;
        name.Text = value;

        Assert.True(form.NeedAppearances);
        Assert.Null(name.Elements.GetDictionary("/AP"));
        var refused = Assert.Throws<InvalidOperationException>(() => document.Flatten());
        Assert.Contains("cannot draw the value of 'name'", refused.Message);
        Assert.Contains(reason, refused.Message);
        Assert.NotNull(document.Catalog.GetAcroForm());
        Assert.Equal(value, name.Text);
    }

    [Fact]
    public void A_character_without_a_glyph_in_the_font_leaves_the_value_to_the_viewer()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;

        // The font has no B.
        AssertLeftToTheViewer(document, "ŁAB", "the font 'FreePDF Supplementary' has no glyph for U+0042");
    }

    // Without a family from the caller the font is one like Helvetica. In these tests that is the synthetic font,
    // which has ASCII only.
    [Fact]
    public void Without_a_named_family_a_font_like_the_form_s_own_is_tried()
    {
        using var document = Open();

        AssertLeftToTheViewer(document, Polish, "the font 'FreePDF Synthetic' has no glyph for U+0141");
    }

    // FreePDF writes one glyph for each character from left to right. It draws the scripts for which that is right
    // (Latin, Greek, Cyrillic, Armenian, Georgian, Chinese, Japanese, Korean syllables, and symbols) and no other
    // character, whatever glyphs a font has: Hebrew and Arabic need another order, Arabic, the Indic scripts, Khmer,
    // Myanmar, Thai and Mongolian need other glyphs or positions than their characters name, a combining mark that
    // is left after composing needs a position, and the controls of the bidirectional algorithm ask for an order.
    [Theory]
    [InlineData("שלום", "U+05E9")]                    // Hebrew
    [InlineData("A سلام", "U+0633")]                   // Arabic
    [InlineData("नमस्ते", "U+0928")]        // Devanagari
    [InlineData("ﻻ", "U+FEFB")]                                       // an Arabic presentation form
    [InlineData("ក្ក", "U+1780")]                           // Khmer with a subscript consonant
    [InlineData("ကြ", "U+1000")]                                 // Myanmar
    [InlineData("กิ", "U+0E01")]                                 // Thai with a vowel above
    [InlineData("ᠠ", "U+1820")]                                       // Mongolian
    [InlineData("ཀྐ", "U+0F40")]                                 // a Tibetan stack
    [InlineData("AŁ́", "U+0301")]                                // a combining accent that composing leaves
    [InlineData("‮AŁ‬", "U+202E")]                          // right-to-left override
    [InlineData("A‍Ł", "U+200D")]                                // zero width joiner
    [InlineData("Ł😀", "U+1F600")]                          // an emoji, which the test font has
    [InlineData("Ж҃", "U+0483")]                                 // a Cyrillic combining mark
    [InlineData("あ゙", "U+3099")]                                 // a combining Japanese sound mark that composes with no letter
    [InlineData("〳〵", "U+3033")]                                 // the halves of a vertical kana repeat mark
    [InlineData("中𯿾", "U+2FFFE")]                          // a noncharacter among the ideographs
    public void Text_outside_the_scripts_that_are_drawn_is_left_to_the_viewer(string value, string character)
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;

        AssertLeftToTheViewer(document, value, character + " is not of a script that FreePDF draws");
    }

    // Characters of the scripts that are drawn pass that rule. The test font has none of them, so the value still
    // stays with the viewer, but for the font's reason: with a font that has the glyph the value is drawn.
    [Theory]
    [InlineData("Ω", "U+03A9")]             // Greek
    [InlineData("Ж", "U+0416")]             // Cyrillic
    [InlineData("Ա", "U+0531")]             // Armenian
    [InlineData("ა", "U+10D0")]             // Georgian
    [InlineData("₽", "U+20BD")]             // the rouble sign (the euro sign is in WinAnsi)
    [InlineData("あ", "U+3042")]             // Hiragana
    [InlineData("カ", "U+30AB")]             // Katakana
    [InlineData("中", "U+4E2D")]             // a Chinese character
    [InlineData("가", "U+AC00")]             // a Korean syllable
    [InlineData("ㄱ", "U+3131")]             // a Korean letter by itself
    [InlineData("㈱", "U+3231")]             // parenthesized ideograph "stock", as in company names
    [InlineData("㎡", "U+33A1")]             // square metre
    [InlineData("𠮷", "U+20BB7")]      // an ideograph beyond U+FFFF
    public void A_character_of_a_script_that_is_drawn_needs_only_a_glyph(string value, string character)
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;

        AssertLeftToTheViewer(document, value, "the font 'FreePDF Supplementary' has no glyph for " + character);
    }

    // A list box that is too low to show an option draws no text. The embedded font is then not part of the appearance
    // and not of the file: a font without a glyph would be saved with an empty character map.
    [Fact]
    public void A_list_box_that_shows_no_option_brings_no_font_into_the_file()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        var colour = (PdfFormListBoxField)Fields(document)["colour"]!;
        colour.Elements["/Opt"] = new PdfArray(document, new PdfString("ŁA", PdfStringEncoding.Unicode));
        colour.Elements["/Rect"] = new PdfArray(document, new PdfInteger(20), new PdfInteger(180), new PdfInteger(160), new PdfInteger(190));

        colour.SelectedIndex = 0;

        Assert.DoesNotContain(" Tj", Content(colour));
        Assert.Null(Appearance(colour).Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/Font"));
        var saved = new MemoryStream();
        document.Save(saved, false);
        Assert.DoesNotContain("/Type0", TestPdf.Latin1.GetString(saved.ToArray()));
    }

    // A character beyond U+FFFF takes two UTF-16 code units and one glyph index: a mathematical bold A.
    [Fact]
    public void A_character_beyond_the_basic_plane_is_one_glyph()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)Fields(document)["name"]!;

        name.Text = "Ł𝐀";

        Assert.Matches(@"<[0-9A-F]{8}> Tj", Content(name));
        document.Flatten();
        using var reopened = SaveAndReopen(document);
        Assert.Contains("Ł𝐀", PdfSharp.Pdf.Content.Text.PdfTextExtractor.GetText(reopened.Pages[0]));
    }

    // A line break is a break only in a multiline text field. Elsewhere it would be drawn as the font's glyph for a
    // missing character.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_line_break_is_drawn_only_as_a_break_of_a_multiline_field(bool multiline)
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)form.Fields["name"]!;
        if (multiline)
            name.SetFlag(PdfFormFieldFlags.Multiline);

        name.Text = "Ł\r\nA";

        if (multiline)
        {
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(Content(name), @"<[0-9A-F]{4}> Tj").Count);
            Assert.DoesNotContain("0000", Content(name));
        }
        else
        {
            Assert.True(form.NeedAppearances);
            Assert.Null(name.Elements.GetDictionary("/AP"));
        }
    }

    // ZapfDingbats shows a symbol for each character code, so composing "e" and an accent into the code of é would
    // show another symbol than the two codes the caller gave.
    [Fact]
    public void A_symbol_font_does_not_get_composed_text()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        var name = (PdfFormTextField)form.Fields["name"]!;
        name.Elements.SetString("/DA", "/ZaDb 12 Tf 0 g");

        name.Text = "é";

        Assert.True(form.NeedAppearances);
        Assert.Null(name.Elements.GetDictionary("/AP"));
    }

    // A value that cannot be drawn leaves no object behind: the font is made part of the document when an appearance
    // is built with it, not when it is looked at.
    [Fact]
    public void A_value_that_is_left_to_the_viewer_adds_no_object_to_the_document()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)Fields(document)["name"]!;
        int objects = document.Internals.GetAllObjects().Length;

        name.Text = "ŁAB";

        Assert.Equal(objects, document.Internals.GetAllObjects().Length);
    }

    // Flattening that refuses because of one field has built nothing for the fields before it.
    [Fact]
    public void A_refused_flatten_adds_no_object_to_the_document()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        // Values as a file has them that leaves the appearances to the viewer: "name" can be drawn, "address.city" not.
        form.Fields["name"]!.Elements.SetString("/V", Polish);
        form.Fields["address"]!.Elements.SetString("/V", "ש");
        form.NeedAppearances = true;
        int objects = document.Internals.GetAllObjects().Length;

        Assert.Throws<InvalidOperationException>(() => document.Flatten());

        Assert.Equal(objects, document.Internals.GetAllObjects().Length);
    }

    // The value is in the file without an appearance, as a file has it that asks the viewer to build one: flattening
    // builds it with the embedded font itself.
    [Fact]
    public void Flattening_builds_the_appearance_in_the_embedded_font_for_a_value_without_one()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        form.Fields["name"]!.Elements.SetString("/V", Polish);
        form.NeedAppearances = true;

        document.Flatten();
        using var reopened = SaveAndReopen(document);

        Assert.Contains(Polish, PdfSharp.Pdf.Content.Text.PdfTextExtractor.GetText(reopened.Pages[0]));
    }

#if NET8_0_OR_GREATER
    // Every combining mark, format character, control, separator and private-use character of the Basic Multilingual
    // Plane and the planes after it that this runtime's Unicode data knows (.NET Framework has that data for U+0000 to
    // U+FFFF only): none is among the characters that the embedded font draws, whatever a later edit of the list or
    // a later Unicode version adds. A PDF/A document refuses each value and says why.
    [Fact]
    public void No_combining_mark_format_character_or_control_is_drawn()
    {
        using var document = Open();
        document.SetPdfA(PdfAFormats.PdfA_2b);
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)form.Fields["name"]!;
        var drawn = new List<string>();
        int tried = 0;
        // The private-use planes 15 and 16 are left out: 131,068 characters of one kind.
        for (int codePoint = 0; codePoint < 0xF0000; codePoint++)
        {
            if (codePoint is >= 0xD800 and <= 0xDFFF)
                continue;
            var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(codePoint);
            bool notText = category is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark
                or System.Globalization.UnicodeCategory.EnclosingMark
                or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator
                or System.Globalization.UnicodeCategory.PrivateUse;
            if (!notText)
                continue;
            tried++;
            // U+0141 is outside WinAnsi, so the value as a whole is one for the embedded font.
            var refused = Assert.Throws<InvalidOperationException>(() => name.Text = "Ł" + Char.ConvertFromUtf32(codePoint));
            if (!refused.Message.Contains("is not of a script that FreePDF draws"))
                drawn.Add($"U+{codePoint:X4}");
        }

        Assert.True(tried > 8000, $"{tried} characters tried");
        Assert.Empty(drawn);
    }

    // The two tests below measure what is allocated, which .NET Framework cannot tell. They measure no time: that
    // would depend on the machine.

    // A /BaseFont of a million characters: the name is judged by its length before any of it is copied. It was
    // copied once for every field that needs another font.
    [Fact]
    public void A_long_base_font_name_is_not_copied()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.Elements.GetDictionary("/DR")!.Elements.GetDictionary("/Font")!.Elements.GetDictionary("/Helv")!
            .Elements.SetName("/BaseFont", "/" + new string('N', 1_000_000));
        var name = (PdfFormTextField)form.Fields["name"]!;
        // The first value pays for what is set up once: the fonts and the composing tables.
        name.Text = Polish;

        long before = GC.GetTotalAllocatedBytes(true);
        name.Text = Polish + "A";
        long allocated = GC.GetTotalAllocatedBytes(true) - before;

        Assert.True(allocated < 500_000, $"{allocated} bytes allocated");
    }

    // 300 fields share one font whose /Widths array has a million entries. A field's font keeps the widths of the
    // 256 codes that WinAnsi text can have; it kept a copy of the whole array for every field until all were drawn.
    [Fact]
    public void A_long_widths_array_is_not_copied_for_every_field()
    {
        const int fields = 300;
        var refs = String.Join(" ", Enumerable.Range(5, fields).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{refs}] /NeedAppearances true /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 4 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [{refs}] >>",
            $"<< /Type /Font /Subtype /TrueType /BaseFont /Arial /Encoding /WinAnsiEncoding /FirstChar 0 /Widths [{String.Join(" ", Enumerable.Repeat("500", 1_000_000))}] >>",
        };
        for (int index = 0; index < fields; index++)
            objects.Add($"<< /FT /Tx /T (f{index}) /V (A) /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /P 3 0 R >>");
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(objects.ToArray())), PdfDocumentOpenMode.Modify);

        long before = GC.GetTotalAllocatedBytes(true);
        document.Flatten();
        long allocated = GC.GetTotalAllocatedBytes(true) - before;

        Assert.True(allocated < 200_000_000, $"{allocated / 1_000_000} MB allocated");
        Assert.Null(document.Catalog.GetAcroForm());
    }
#endif

    // The default appearance names /Miss, which the form's resources do not have. Nothing takes its place unless the
    // caller names a family.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_default_appearance_font_that_the_form_lacks_is_replaced_only_by_a_named_family(bool named)
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        var name = (PdfFormTextField)form.Fields["name"]!;
        name.Elements.SetString("/DA", "/Miss 12 Tf 0 g");
        if (named)
            form.FallbackFontFamily = Supplementary;

        // A value that both test fonts can write.
        name.Text = "AAA";

        Assert.Equal(!named, form.NeedAppearances);
        Assert.Equal(named, name.Elements.GetDictionary("/AP") != null);
    }

    // ZapfDingbats shows symbols for the character codes. A text font in its place would show other things.
    [Fact]
    public void A_symbol_font_is_not_replaced()
    {
        using var document = Open();
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)form.Fields["name"]!;
        name.Elements.SetString("/DA", "/ZaDb 12 Tf 0 g");

        name.Text = "ŁA";

        Assert.True(form.NeedAppearances);
        Assert.Null(name.Elements.GetDictionary("/AP"));
    }

    [Fact]
    public void A_PDF_A_document_takes_a_value_that_the_embedded_font_can_write_and_refuses_one_it_cannot()
    {
        using var document = Open();
        document.SetPdfA(PdfAFormats.PdfA_2b);
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)form.Fields["name"]!;

        name.Text = Polish;
        Assert.Matches(@"<[0-9A-F]{32}> Tj", Content(name));
        Assert.False(form.NeedAppearances);

        var refused = Assert.Throws<InvalidOperationException>(() => name.Text = "ŁAB");
        Assert.Contains("the font 'FreePDF Supplementary' has no glyph for U+0042", refused.Message);
        Assert.Equal(Polish, name.Text);
    }

    // The widths of the embedded font decide where a line ends: every drawn line fits the 196 points between the insets.
    [Fact]
    public void Lines_in_the_embedded_font_are_wrapped_by_its_widths()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        var name = (PdfFormTextField)Fields(document)["name"]!;
        name.SetFlag(PdfFormFieldFlags.Multiline);
        var words = Enumerable.Repeat("ŁAŃĆ", 30).ToArray();

        name.Text = String.Join(" ", words);

        var lines = System.Text.RegularExpressions.Regex.Matches(Content(name), @"<([0-9A-F]+)> Tj")
            .Cast<System.Text.RegularExpressions.Match>().Select(match => match.Groups[1].Value.Length / 4).ToList();
        Assert.True(lines.Count > 1, $"{lines.Count} lines");
        // Words and the spaces between them, less the space at each line end.
        Assert.Equal(30 * 4 + 29 - (lines.Count - 1), lines.Sum());
        using var measure = PdfSharp.Drawing.XGraphics.CreateMeasureContext(new PdfSharp.Drawing.XSize(100, 100),
            PdfSharp.Drawing.XGraphicsUnit.Point, PdfSharp.Drawing.XPageDirection.Downwards);
        var font = new PdfSharp.Drawing.XFont(Supplementary, 12);
        double word = measure.MeasureString(words[0], font).Width, space = measure.MeasureString(" ", font).Width;
        for (int line = 0; line < lines.Count; line++)
        {
            int wordsOnLine = (lines[line] + 1) / 5;
            Assert.True(wordsOnLine * word + (wordsOnLine - 1) * space <= 196, $"a line of {wordsOnLine} words is wider than the field");
            // Every line but the last is full: one more word would not fit.
            if (line < lines.Count - 1)
                Assert.True((wordsOnLine + 1) * word + wordsOnLine * space > 196, $"line {line} could take one more word");
        }
    }

    [Fact]
    public void Combo_and_list_box_options_outside_WinAnsi_are_drawn_with_the_embedded_font()
    {
        using var document = Open();
        document.Catalog.GetAcroForm()!.FallbackFontFamily = Supplementary;
        var country = (PdfFormComboBoxField)Fields(document)["country"]!;
        country.Elements["/Opt"] = new PdfArray(document, new PdfString("ŁA", PdfStringEncoding.Unicode), new PdfString("AŃA", PdfStringEncoding.Unicode));
        var colour = (PdfFormListBoxField)Fields(document)["colour"]!;
        colour.Elements["/Opt"] = new PdfArray(document, new PdfString("ĆA", PdfStringEncoding.Unicode), new PdfString("AŁ", PdfStringEncoding.Unicode));

        country.SelectedIndex = 1;
        colour.SelectedIndex = 1;

        Assert.Matches(@"/FreePDFFieldFont 10 Tf 0 g\n\S+ \S+ Td\n<[0-9A-F]{12}> Tj", Content(country));
        var list = Content(colour);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(list, @"<[0-9A-F]{8}> Tj").Count);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(list, "0.6 0.75 0.86 rg"));
        Assert.DoesNotContain("/Helv", list);
    }

    // A character of the embedded font takes four hexadecimal digits in the appearance, a WinAnsi character one byte.
    // 20 widgets with a value of one million characters make 20 million characters of WinAnsi appearances, which
    // flattening accepts, and 80 million of hexadecimal ones, which is more than it builds.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Flattening_counts_four_characters_for_each_character_in_the_embedded_font(bool embedded)
    {
        const int widgets = 20;
        var kids = String.Join(" ", Enumerable.Range(5, widgets).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv {5 + widgets} 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [{kids}] >>",
            $"<< /FT /Tx /T (name) /Kids [{kids}] >>",
        };
        for (int index = 0; index < widgets; index++)
            objects.Add("<< /Type /Annot /Subtype /Widget /Parent 4 0 R /Rect [10 10 100 30] /P 3 0 R >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(objects.ToArray())), PdfDocumentOpenMode.Modify);
        var form = document.Catalog.GetAcroForm()!;
        form.FallbackFontFamily = Supplementary;
        var value = (embedded ? "Ł" : "A") + new string('A', 1_000_000);
        // The value is set without building the appearances, as a file has it that asks the viewer for them.
        form.Fields["name"]!.Elements.SetString("/V", value);
        form.NeedAppearances = true;

        if (embedded)
        {
            var refused = Assert.Throws<InvalidOperationException>(() => document.Flatten());
            Assert.Contains("characters of appearances", refused.Message);
            Assert.NotNull(document.Catalog.GetAcroForm());
        }
        else
        {
            document.Flatten();
            Assert.Null(document.Catalog.GetAcroForm());
        }
    }
}
