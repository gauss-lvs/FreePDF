// Field values that the form's own font cannot write (text outside WinAnsi, or a font FreePDF does not encode with):
// drawn with an embedded font as a Type 0 font (ISO 32000-1 9.7), so they can be shown without NeedAppearances and
// can be flattened. Values the form's font can write are drawn as before. Original fixtures (FormFixture) and the
// synthetic test fonts; MIT, see LICENSE.
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.IO;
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
}
