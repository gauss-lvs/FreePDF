// The accessibility scan and annotations that are also form fields: the structure tree names the object through an
// object reference (/OBJR), the page through /Annots. Both name one object, whichever view of it the reader keeps
// in the page's annotations. Original fixtures; MIT, see LICENSE.
using PdfSharp.UniversalAccessibility;
using Xunit;

namespace FreePDF.RegressionTests;

public class AccessibilityFieldAnnotationTests
{
    // One page with one annotation (object 5) that the form lists as a field and that a structure element refers to.
    static byte[] File(string annotation, string structureType) => TestPdf.Create(new[]
    {
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> /StructTreeRoot 6 0 R /MarkInfo << /Marked true >> /Lang (en) >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [5 0 R] /Tabs /S /StructParents 0 >>",
        "<< /Type /StructElem /S /Document /P 6 0 R /K [7 0 R] >>",
        $"<< /Type /Annot {annotation} /Rect [10 10 100 30] /P 3 0 R /StructParent 0 /Contents (Field) >>",
        "<< /Type /StructTreeRoot /K [4 0 R] /ParentTree 8 0 R >>",
        $"<< /Type /StructElem /S /{structureType} /P 4 0 R /Pg 3 0 R /Alt (Field) /K << /Type /OBJR /Obj 5 0 R /Pg 3 0 R >> >>",
        "<< /Nums [0 7 0 R] >>",
    });

    [Theory]
    [InlineData("/Subtype /Widget /FT /Tx /T (name) /TU (Name)", "Form")]
    [InlineData("/Subtype /Link /T (link)", "Link")]
    public void An_annotation_that_is_also_a_field_is_found_through_its_structure_reference(string annotation, string structureType)
    {
        var report = PdfAccessibilityScanner.Scan(new MemoryStream(File(annotation, structureType)));

        Assert.DoesNotContain(report.Findings, finding => finding.Message.Contains("no structure OBJR association"));
        Assert.DoesNotContain(report.Findings, finding => finding.Message.Contains("OBJR target is missing"));
    }
}
