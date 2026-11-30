// Which font family and style a field value is drawn with when the form's own font cannot write it: the family the
// caller names (PdfForm.FallbackFontFamily), or one like the form's own font, judged by its /BaseFont. A font resolver
// records what it is asked for. Original fixtures (FormFixture) and the synthetic test fonts; MIT, see LICENSE.
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public sealed class FormFallbackFontFamilyTests : IDisposable
{
    readonly Recorder _recorder = new();

    public FormFallbackFontFamilyTests()
    {
        GlobalFontSettings.ResetFontManagement();
        GlobalFontSettings.FontResolver = _recorder;
    }

    public void Dispose()
    {
        GlobalFontSettings.ResetFontManagement();
        TestFonts.Reinstall();
    }

    /// <summary>
    /// Knows four families, each as the supplementary test font (a space, A and U+0100 to U+0195), and no other.
    /// </summary>
    sealed class Recorder : IFontResolver
    {
        static readonly HashSet<string> Known = new(StringComparer.Ordinal) { "Arial", "Times New Roman", "Courier New", "My Family" };

        public List<string> Asked { get; } = [];

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
        {
            var request = familyName + (bold ? " bold" : "") + (italic ? " italic" : "");
            if (!Asked.Contains(request))
                Asked.Add(request);
            return Known.Contains(familyName) ? new FontResolverInfo("supplementary") : null;
        }

        public byte[] GetFont(string faceName)
        {
            using var input = typeof(TestFonts).Assembly.GetManifestResourceStream("FreePDF.RegressionTests.Assets.supplementary.ttf")!;
            using var copy = new MemoryStream();
            input.CopyTo(copy);
            return copy.ToArray();
        }
    }

    const string Value = "ŁA";

    static PdfDocument Open(string baseFont)
    {
        var document = PdfReader.Open(new MemoryStream(FormFixture.Create()), PdfDocumentOpenMode.Modify);
        var form = document.Catalog.GetAcroForm()!;
        form.Elements.GetDictionary("/DR")!.Elements.GetDictionary("/Font")!.Elements.GetDictionary("/Helv")!.Elements.SetName("/BaseFont", baseFont);
        return document;
    }

    static PdfFormTextField Name(PdfDocument document) => (PdfFormTextField)document.Catalog.GetAcroForm()!.Fields["name"]!;

    [Theory]
    [InlineData("/Helvetica", "Arial")]
    [InlineData("/Helvetica-BoldOblique", "Arial bold italic")]
    [InlineData("/ArialMT", "Arial")]
    [InlineData("/Times-Bold", "Times New Roman bold")]
    [InlineData("/TimesNewRomanPS-ItalicMT", "Times New Roman italic")]
    [InlineData("/ABCDEF+CourierNewPSMT", "Courier New")]
    [InlineData("/Courier-Oblique", "Courier New italic")]
    public void The_family_and_style_follow_the_form_s_own_font(string baseFont, string asked)
    {
        using var document = Open(baseFont);

        Name(document).Text = Value;

        Assert.Equal([asked], _recorder.Asked);
        Assert.NotNull(Name(document).Elements.GetDictionary("/AP"));
    }

    // Another font's name is tried as a family, without its subset tag and style, and then Arial.
    [Fact]
    public void A_family_that_is_not_found_is_replaced_by_Arial()
    {
        using var document = Open("/ABCDEF+DejaVuSans-Bold");

        Name(document).Text = Value;

        Assert.Equal(["DejaVuSans bold", "Arial bold"], _recorder.Asked);
        Assert.NotNull(Name(document).Elements.GetDictionary("/AP"));
    }

    [Fact]
    public void A_family_that_the_caller_names_is_used_with_the_style_of_the_form_s_font()
    {
        using var document = Open("/Times-Bold");
        document.Catalog.GetAcroForm()!.FallbackFontFamily = "My Family";

        Name(document).Text = Value;

        Assert.Equal(["My Family bold"], _recorder.Asked);
        Assert.NotNull(Name(document).Elements.GetDictionary("/AP"));
    }

    // The caller's family is the caller's choice: no other family is tried in its place.
    [Fact]
    public void A_named_family_that_is_not_found_leaves_the_value_to_the_viewer()
    {
        using var document = Open("/Helvetica");
        document.Catalog.GetAcroForm()!.FallbackFontFamily = "No Such Family";

        Name(document).Text = Value;

        Assert.Equal(["No Such Family"], _recorder.Asked);
        Assert.True(document.Catalog.GetAcroForm()!.NeedAppearances);
        var refused = Assert.Throws<InvalidOperationException>(() => document.Flatten());
        Assert.Contains("no font was found for the family 'No Such Family'", refused.Message);
    }

    // A value that the form's own font can write asks for no other font.
    [Fact]
    public void A_value_in_WinAnsi_asks_for_no_font()
    {
        using var document = Open("/Helvetica");

        Name(document).Text = "Ada";

        Assert.Empty(_recorder.Asked);
    }

    // A name in a PDF file has 127 bytes at most (ISO 32000-1 Annex C). A longer /BaseFont is no family to look for:
    // a file could make every field ask the font resolvers for a name of megabytes.
    [Fact]
    public void A_base_font_name_longer_than_a_PDF_name_is_not_looked_up()
    {
        using var document = Open("/" + new string('N', 200));

        Name(document).Text = Value;

        Assert.Equal(["Arial"], _recorder.Asked);
        Assert.NotNull(Name(document).Elements.GetDictionary("/AP"));
    }

    // 200 fields with the same font: the family is looked up once for the form, also when it is not found.
    [Theory]
    [InlineData("/Helvetica", 1)]
    [InlineData("/ABCDEF+DejaVuSans", 2)]
    public void A_family_is_looked_up_once_for_all_fields_of_a_form(string baseFont, int families)
    {
        const int fields = 200;
        var refs = String.Join(" ", Enumerable.Range(5, fields).Select(n => $"{n} 0 R"));
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{refs}] /NeedAppearances true /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 4 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [{refs}] >>",
            $"<< /Type /Font /Subtype /Type1 /BaseFont {baseFont} /Encoding /WinAnsiEncoding >>",
        };
        for (int index = 0; index < fields; index++)
            objects.Add($"<< /FT /Tx /T (f{index}) /V <FEFF01410041> /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /P 3 0 R >>");
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(objects.ToArray())), PdfDocumentOpenMode.Modify);
        var counting = new CountingResolver(_recorder);
        GlobalFontSettings.ResetFontManagement();
        GlobalFontSettings.FontResolver = counting;

        document.Flatten();

        Assert.Equal(families, counting.Calls);
        Assert.Null(document.Catalog.GetAcroForm());
    }

    /// <summary>
    /// Counts every request, also a repeated one.
    /// </summary>
    sealed class CountingResolver(IFontResolver inner) : IFontResolver
    {
        public int Calls { get; private set; }

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
        {
            Calls++;
            return inner.ResolveTypeface(familyName, bold, italic);
        }

        public byte[] GetFont(string faceName) => inner.GetFont(faceName)!;
    }

    // A font with CFF outlines, which a custom font resolver can supply: FreePDF embeds TrueType outlines only, and
    // would write the CFF program where a TrueType program belongs.
    [Fact]
    public void A_font_with_CFF_outlines_is_not_embedded()
    {
        GlobalFontSettings.ResetFontManagement();
        GlobalFontSettings.FontResolver = new CffResolver();
        using var document = Open("/Helvetica");

        Name(document).Text = Value;

        Assert.True(document.Catalog.GetAcroForm()!.NeedAppearances);
        Assert.Null(Name(document).Elements.GetDictionary("/AP"));
        var refused = Assert.Throws<InvalidOperationException>(() => document.Flatten());
        Assert.Contains("has no TrueType outlines", refused.Message);
    }

    sealed class CffResolver : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) => new("cff");

        public byte[] GetFont(string faceName)
            => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "SystemFonts", "nested", "outline-cff.otf"));
    }
}
