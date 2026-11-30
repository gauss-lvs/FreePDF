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
}
