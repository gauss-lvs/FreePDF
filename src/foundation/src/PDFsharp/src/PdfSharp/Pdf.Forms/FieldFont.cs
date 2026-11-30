// FreePDF - MIT licence. See the LICENSE file in the solution root.

using System.Text;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Internal;

namespace PdfSharp.Pdf.Forms
{
    /// <summary>
    /// The font that a field's appearance is drawn with: how wide a text is in it, how the text is written as the
    /// operand of Tj, and the font resource of the appearance stream.
    /// </summary>
    abstract class FieldFont
    {
        /// <summary>
        /// The name the appearance uses for the font, with Tf and in its /Resources /Font, such as /Helv.
        /// </summary>
        public abstract string ResourceName { get; }

        /// <summary>
        /// The font object.
        /// </summary>
        public abstract PdfReference Reference { get; }

        /// <summary>
        /// The width of the text at the font size, in points.
        /// </summary>
        public abstract double Measure(string text, double size);

        /// <summary>
        /// The text as a string operand in the font's encoding.
        /// </summary>
        public abstract string Operand(string text);
    }

    /// <summary>
    /// The form's own font, the one its default appearance (/DA) names in the default resources (/DR): a simple font
    /// with the WinAnsi encoding, written as a literal string of single bytes.
    /// </summary>
    sealed class SimpleFieldFont(string resourceName, PdfReference reference, PdfDictionary font) : FieldFont
    {
        readonly FontWidths _widths = new(font);

        public override string ResourceName => resourceName;

        public override PdfReference Reference => reference;

        public override double Measure(string text, double size) => _widths.Measure(text, size);

        public override string Operand(string text)
        {
            var bytes = PdfEncoders.WinAnsiEncoding.GetBytes(text);
            var literal = new StringBuilder("(");
            foreach (var b in bytes)
            {
                if (b is (byte)'(' or (byte)')' or (byte)'\\')
                    literal.Append('\\');
                literal.Append((char)b);
            }
            return literal.Append(')').ToString();
        }
    }
}
