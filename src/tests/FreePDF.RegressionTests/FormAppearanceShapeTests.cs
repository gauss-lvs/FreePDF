// Widgets whose /AP, or an entry of it, is not what ISO 32000-1 Table 168 asks for (a dictionary of streams or of
// state dictionaries): an array, a number, a string. Such an entry counts as absent. An array made PdfReader.Open
// throw an ArgumentException. Original fixtures; MIT, see LICENSE.
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class FormAppearanceShapeTests
{
    const string Absent = "";

    // One page with one field that is its own widget. Object 6 is an empty form XObject, object 7 an array.
    static byte[] Form(string field) => TestPdf.Create(new[]
    {
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R] >>",
        $"<< {field} /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /P 3 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        "<< /Type /XObject /Subtype /Form /BBox [0 0 90 20] /Length 0 >>\nstream\n\nendstream",
        "[6 0 R]",
    });

    static byte[] TextForm(string appearance) => Form($"/FT /Tx /T (name) /V (Old) {appearance}");

    static byte[] CheckBoxForm(string appearance) => Form($"/FT /Btn /T (agree) /V /Off /AS /Off {appearance}");

    static PdfDocument Open(byte[] file) => PdfReader.Open(new MemoryStream(file), PdfDocumentOpenMode.Modify);

    /// <summary>
    /// Everything the first page draws after flattening: its content and the content of each form XObject it places.
    /// </summary>
    static string Drawn(PdfDocument document)
    {
        var saved = new MemoryStream();
        document.Save(saved, false);
        using var reopened = PdfReader.Open(saved, PdfDocumentOpenMode.Import);
        var page = reopened.Pages[0];
        var content = TestPdf.Latin1.GetString(page.Contents.CreateSingleContent().Stream!.UnfilteredValue);
        var xObjects = page.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject");
        var drawn = new List<string> { Regex.Replace(content, @"\s+", " ").Trim() };
        foreach (Match match in Regex.Matches(content, @"(/FreePDFField\d+) Do"))
            drawn.Add(TestPdf.Latin1.GetString(xObjects!.Elements.GetDictionary(match.Groups[1].Value)!.Stream!.UnfilteredValue));
        return String.Join("\n---\n", drawn);
    }

    public static TheoryData<string> UnusableAppearances => new()
    {
        "/AP [6 0 R]",
        "/AP 7 0 R",
        "/AP 7",
        "/AP (text)",
        "/AP << /N [6 0 R] >>",
        "/AP << /N 7 0 R >>",
        "/AP << /N 7 >>",
        "/AP << /N << /On [6 0 R] >> >>",
        "/AP << /N << /On 7 >> >>",
    };

    [Theory]
    [MemberData(nameof(UnusableAppearances))]
    public void A_text_field_with_an_unusable_appearance_is_filled_and_flattened_as_one_without(string appearance)
    {
        string FilledAndFlattened(string entry)
        {
            using var document = Open(TextForm(entry));
            ((PdfFormTextField)document.Catalog.GetAcroForm()!.Fields["name"]!).Text = "Ada";
            document.Flatten();
            return Drawn(document);
        }

        var expected = FilledAndFlattened(Absent);
        Assert.Contains("(Ada) Tj", expected);
        Assert.Equal(expected, FilledAndFlattened(appearance));
    }

    [Theory]
    [MemberData(nameof(UnusableAppearances))]
    public void A_text_field_with_an_unusable_appearance_is_flattened_with_its_value(string appearance)
    {
        string Flattened(string entry)
        {
            using var document = Open(TextForm(entry));
            document.Flatten();
            return Drawn(document);
        }

        var expected = Flattened(Absent);
        Assert.Contains("(Old) Tj", expected);
        Assert.Equal(expected, Flattened(appearance));
    }

    // For a check box the keys of /N name its states, so only an /AP or /N that is no dictionary counts as absent.
    public static TheoryData<string> AppearancesWithoutStates => new()
    {
        "/AP [6 0 R]",
        "/AP 7 0 R",
        "/AP 7",
        "/AP (text)",
        "/AP << /N [6 0 R] >>",
        "/AP << /N 7 0 R >>",
        "/AP << /N 7 >>",
    };

    // A state whose value is not a stream still names the state: the box is checked with that name, and there is
    // nothing to draw for it.
    [Theory]
    [InlineData("/AP << /N << /On [6 0 R] >> >>")]
    [InlineData("/AP << /N << /On 7 >> >>")]
    public void A_check_box_state_without_a_stream_keeps_its_name_and_draws_nothing(string appearance)
    {
        using var document = Open(CheckBoxForm(appearance));
        var box = (PdfFormCheckBoxField)document.Catalog.GetAcroForm()!.Fields["agree"]!;

        box.Checked = true;
        Assert.Equal("/On", box.Elements.GetName("/V"));
        Assert.Equal("/On", box.Elements.GetName("/AS"));
        document.Flatten();

        Assert.DoesNotContain(" Do", Drawn(document));
    }

    [Theory]
    [MemberData(nameof(AppearancesWithoutStates))]
    public void A_check_box_with_an_unusable_appearance_behaves_as_one_without(string appearance)
    {
        string CheckedAndSaved(string entry)
        {
            using var document = Open(CheckBoxForm(entry));
            var box = (PdfFormCheckBoxField)document.Catalog.GetAcroForm()!.Fields["agree"]!;
            var steps = new List<string> { $"checked {box.Checked}" };
            try
            {
                box.Checked = true;
                steps.Add($"set ok, checked {box.Checked}, /V {box.Elements.GetName("/V")}, /AS {box.Elements.GetName("/AS")}");
            }
            catch (InvalidOperationException ex)
            {
                steps.Add("set refused: " + ex.Message);
            }
            document.Flatten();
            steps.Add(Drawn(document));
            return String.Join("\n", steps);
        }

        Assert.Equal(CheckedAndSaved(Absent), CheckedAndSaved(appearance));
    }

    // The entries that are usable still count when another entry of the appearance dictionary is not.
    [Fact]
    public void A_normal_appearance_next_to_unusable_rollover_and_down_entries_is_drawn()
    {
        using var document = Open(TextForm("/AP << /N 6 0 R /R [6 0 R] /D 7 >>"));

        document.Flatten();

        Assert.Contains("/FreePDFField0 Do", Drawn(document));
    }
}
