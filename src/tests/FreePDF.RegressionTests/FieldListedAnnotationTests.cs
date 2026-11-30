// An annotation that is not a widget but that the form lists among its fields (a damaged or hostile file: ISO 32000-1
// 12.7.3.1 merges a field only with a widget). The reader took it off its page's /Annots, so a save wrote the page
// without it while a viewer had drawn it. Original fixtures; MIT, see LICENSE.
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace FreePDF.RegressionTests;

public class FieldListedAnnotationTests
{
    const string Id = "/ID [<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>]";

    static readonly string[] StampAmongFields =
    [
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R] >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R 5 0 R] >>",
        "<< /FT /Tx /T (name) /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /P 3 0 R >>",
        "<< /Type /Annot /Subtype /Stamp /Name /Approved /Rect [10 50 100 90] /P 3 0 R /Contents (stamp) >>",
    ];

    public static TheoryData<string, string[]> Files => new()
    {
        { "a stamp among the form's fields", StampAmongFields },
        {
            // Opening flattens the page tree, so a save drops the inner node and gives the objects new numbers.
            "a stamp among the form's fields, on a page of a nested page tree", new[]
            {
                "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R] >> >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Pages /Parent 2 0 R /Kids [4 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 200] /Annots [5 0 R 6 0 R] >>",
                "<< /FT /Tx /T (name) /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /P 4 0 R >>",
                "<< /Type /Annot /Subtype /Stamp /Name /Approved /Rect [10 50 100 90] /P 4 0 R /Contents (stamp) >>",
            }
        },
        {
            "a stamp that is also a text field", new[]
            {
                "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R] >> >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R 5 0 R] >>",
                "<< /FT /Tx /T (name) /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /P 3 0 R >>",
                "<< /Type /Annot /Subtype /Stamp /FT /Tx /T (stamp) /Rect [10 50 100 90] /P 3 0 R /Contents (stamp) >>",
            }
        },
        {
            "a stamp among a field's kids", new[]
            {
                "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] >> >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R 5 0 R] >>",
                "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /Rect [10 10 100 30] /P 3 0 R >>",
                "<< /Type /Annot /Subtype /Stamp /Parent 6 0 R /Rect [10 50 100 90] /P 3 0 R /Contents (stamp) >>",
                "<< /FT /Tx /T (name) /Kids [4 0 R 5 0 R] >>",
            }
        },
    };

    static List<string> Subtypes(PdfDocument document)
    {
        var subtypes = new List<string>();
        var annotations = document.Pages[0].Elements.GetArray("/Annots");
        for (int index = 0; index < (annotations?.Elements.Count ?? 0); index++)
            subtypes.Add(annotations!.Elements.GetDictionary(index)?.Elements.GetName("/Subtype") ?? "?");
        return subtypes;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void An_annotation_that_the_form_lists_as_a_field_stays_on_its_page(string description, string[] objects)
    {
        _ = description;
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(objects)), PdfDocumentOpenMode.Modify);

        Assert.Equal(["/Widget", "/Stamp"], Subtypes(document));

        var saved = new MemoryStream();
        document.Save(saved, false);
        using var reopened = PdfReader.Open(saved, PdfDocumentOpenMode.Import);
        Assert.Equal(["/Widget", "/Stamp"], Subtypes(reopened));
    }

    // Flattening removes the widget and the form, so the save gives the stamp another object number. The page's entry
    // must follow it.
    [Fact]
    public void The_page_still_names_the_annotation_after_its_object_number_changed()
    {
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(StampAmongFields)), PdfDocumentOpenMode.Modify);
        document.Flatten();

        var saved = new MemoryStream();
        document.Save(saved, false);
        using var reopened = PdfReader.Open(saved, PdfDocumentOpenMode.Import);

        Assert.Equal(["/Stamp"], Subtypes(reopened));
    }

    // A copy of a field is another object. The page's view belongs to the field it was made for: the copy shared it,
    // so the save gave the page's entry the copy's object number. (0: the widget, 1: the stamp.)
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_copy_of_a_field_does_not_take_its_place_on_the_page(int index)
    {
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(StampAmongFields)), PdfDocumentOpenMode.Modify);
        var fields = document.Catalog.GetAcroForm()!.Fields;
        fields[index].Elements.SetString("/Contents", "original");
        var copy = fields[index].Clone();
        copy.Elements.SetString("/Contents", "copy");
        document.Internals.AddObject(copy);
        fields.Elements.Add(copy.Reference!);

        var saved = new MemoryStream();
        document.Save(saved, false);
        using var reopened = PdfReader.Open(saved, PdfDocumentOpenMode.Import);

        var onPage = reopened.Pages[0].Elements.GetArray("/Annots")!.Elements.GetDictionary(index)!;
        Assert.Equal("original", onPage.Elements.GetString("/Contents"));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void The_annotations_of_such_a_page_can_be_read(string description, string[] objects)
    {
        _ = description;
        using var document = PdfReader.Open(new MemoryStream(TestPdf.Create(objects)), PdfDocumentOpenMode.Modify);
        var annotations = document.Pages[0].Annotations;

        Assert.Equal(2, annotations.Count);
        var rectangles = new List<double>();
        for (int index = 0; index < annotations.Count; index++)
            rectangles.Add(annotations[index].Rectangle.Y1);
        Assert.Equal([10, 50], rectangles);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Reading_such_a_file_in_append_mode_writes_nothing(string description, string[] objects)
    {
        _ = description;
        var original = TestPdf.Create(objects, _ => Id);
        using var document = PdfReader.Open(new MemoryStream(original), PdfDocumentOpenMode.Append);
        Assert.Equal(["/Widget", "/Stamp"], Subtypes(document));
        var annotations = document.Pages[0].Annotations;
        for (int index = 0; index < annotations.Count; index++)
            _ = annotations[index].Rectangle;

        using var output = new MemoryStream();
        document.Save(output);

        Assert.Equal(original, output.ToArray());
    }
}
