// FreePDF - MIT licence. See the LICENSE file in the solution root.

using System.Globalization;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Internal.OpenType;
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

    /// <summary>
    /// A font that FreePDF embeds for a value the form's own font cannot write: a TrueType font as a Type 0 font
    /// with the Identity-H encoding (ISO 32000-1 9.7), from the document's font table, as XGraphics writes Unicode
    /// text. A text is a hexadecimal string of two-byte glyph indices; the glyphs used and their Unicode values go
    /// into the font's subset and its ToUnicode map when the document is saved.
    /// </summary>
    sealed class EmbeddedFieldFont : FieldFont
    {
        const string Name = "/FreePDFFieldFont";

        readonly OpenTypeFontDescriptor _descriptor;
        readonly PdfFont _font;

        EmbeddedFieldFont(PdfDocument document, XFont font)
        {
            FamilyName = font.GlyphTypeface.FamilyName;
            _descriptor = font.OpenTypeDescriptor;
            _font = document.FontTable.GetOrCreateFont(font.GlyphTypeface, FontType.Type0Unicode);
            // A font of the table becomes an object of the document when a resource dictionary first names it.
            if (_font.Reference == null)
                document.IrefTable.Add(_font);
        }

        /// <summary>
        /// Finds the family the way <see cref="XFont"/> does. Null if no font is found for it, or if the font found
        /// is a symbol font, whose glyphs do not stand for the characters of a text.
        /// </summary>
        public static EmbeddedFieldFont? TryCreate(PdfDocument document, string family, bool bold, bool italic)
        {
            var style = XFontStyleEx.Regular;
            if (bold)
                style |= XFontStyleEx.Bold;
            if (italic)
                style |= XFontStyleEx.Italic;
            XFont font;
            try
            {
                font = new XFont(family, 10, style);
            }
            catch (InvalidOperationException)
            {
                // No font resolver knows the family.
                return null;
            }
            if (font.IsSymbolFont)
                return null;
            return new EmbeddedFieldFont(document, font);
        }

        /// <summary>
        /// The family of the font that was found, which can be a substitute for the family asked for.
        /// </summary>
        public string FamilyName { get; }

        public override string ResourceName => Name;

        public override PdfReference Reference => _font.RequiredReference;

        /// <summary>
        /// The first character of the text that the font has no glyph for, or -1 if it has one for each. Line breaks
        /// are not drawn and need none.
        /// </summary>
        public int FirstCharacterWithoutGlyph(string text)
        {
            foreach (var pair in Glyphs(text))
            {
                if (pair.GlyphIndex == 0 && pair.CodePoint is not ('\n' or '\r'))
                    return pair.CodePoint;
            }
            return -1;
        }

        public override double Measure(string text, double size)
        {
            long total = 0;
            foreach (var pair in Glyphs(text))
                total += _descriptor.GlyphIndexToPdfWidth(pair.GlyphIndex);
            return total * size / 1000;
        }

        public override string Operand(string text)
        {
            var glyphs = Glyphs(text);
            _font.AddChars(glyphs);
            var operand = new StringBuilder(2 + 4 * glyphs.Length).Append('<');
            foreach (var pair in glyphs)
                operand.Append(pair.GlyphIndex.ToString("X4", CultureInfo.InvariantCulture));
            return operand.Append('>').ToString();
        }

        CodePointGlyphIndexPair[] Glyphs(string text)
            => _descriptor.GlyphIndicesFromCodePoints(UnicodeHelper.Utf32FromString(text));
    }
}
