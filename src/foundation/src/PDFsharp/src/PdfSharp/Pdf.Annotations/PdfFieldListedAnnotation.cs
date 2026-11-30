// FreePDF - MIT licence. See the LICENSE file in the solution root.

using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Forms;

namespace PdfSharp.Pdf.Annotations
{
    /// <summary>
    /// The annotation view of a form field that is no widget: an annotation of another subtype that the form also
    /// lists among its fields, which only a damaged file has (ISO 32000-1 12.7.3.1 merges a field with a widget
    /// only). The page's annotations hold this view, so the object stays on its page; the view and the field share
    /// their elements, as <see cref="PdfWidgetAnnotation"/> and its field do.
    /// </summary>
    sealed class PdfFieldListedAnnotation : PdfAnnotation
    {
        internal PdfFieldListedAnnotation(PdfFormField field)
        {
            Document = field.Owner;

            // The view shows the object as the file has it: nothing is added to it, not even the defaults of an
            // annotation that the program creates.
            Elements = null!;
            Elements = field.Elements;

            // A reference of its own with the field's object ID; the field's reference stays the one in the table.
            _actualReference = field.Reference;
            _ = new PdfReference(field, this);
        }

        internal override PdfReference? ActualReference => _actualReference ?? base.ActualReference;

        readonly PdfReference? _actualReference;
    }
}
