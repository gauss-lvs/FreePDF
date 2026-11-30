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
        /// The font object, for the appearance's resources. Null if no text was written with the font: the appearance
        /// then names no font.
        /// </summary>
        public abstract PdfReference? Reference { get; }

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

        public override PdfReference? Reference => reference;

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

        readonly PdfDocument _document;
        readonly XGlyphTypeface _typeface;
        readonly OpenTypeFontDescriptor _descriptor;
        PdfFont? _font;

        EmbeddedFieldFont(PdfDocument document, XFont font)
        {
            _document = document;
            _typeface = font.GlyphTypeface;
            _descriptor = font.OpenTypeDescriptor;
            FamilyName = _typeface.FamilyName;
        }

        /// <summary>
        /// Finds the family the way <see cref="XFont"/> does. Null, with the reason, if no font is found for it, or
        /// if the font found cannot be used: a symbol font, whose glyphs do not stand for the characters of a text,
        /// or a font without TrueType outlines (CFF), which FreePDF cannot embed. Nothing is added to the document.
        /// </summary>
        public static EmbeddedFieldFont? TryCreate(PdfDocument document, string family, bool bold, bool italic, out string? reason)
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
                reason = $"no font was found for the family '{Short(family)}'";
                return null;
            }
            if (font.IsSymbolFont)
            {
                reason = $"the font '{Short(font.GlyphTypeface.FamilyName)}' is a symbol font";
                return null;
            }
            // A custom font resolver can supply a font with CFF outlines. It would be written as a TrueType program.
            if (font.OpenTypeDescriptor.FontFace.loca == null!)
            {
                reason = $"the font '{Short(font.GlyphTypeface.FamilyName)}' has no TrueType outlines";
                return null;
            }
            reason = null;
            return new EmbeddedFieldFont(document, font);
        }

        // A name from the file, the caller or a font, shortened for a message.
        internal static string Short(string name) => name.Length <= 64 ? name : name.Substring(0, 64) + "…";

        /// <summary>
        /// The family of the font that was found, which can be a substitute for the family asked for.
        /// </summary>
        public string FamilyName { get; }

        public override string ResourceName => Name;

        // Null until a text was written: a font that gave no glyph is no part of the document (see Operand).
        public override PdfReference? Reference => _font?.RequiredReference;

        /// <summary>
        /// The first character of the text that the font has no glyph for, or -1 if it has one for each. Line breaks
        /// need none where the text is drawn in lines (<paramref name="lineBreaks"/>).
        /// </summary>
        public int FirstCharacterWithoutGlyph(string text, bool lineBreaks)
        {
            foreach (var pair in Glyphs(text))
            {
                if (pair.GlyphIndex == 0 && !(lineBreaks && pair.CodePoint is '\n' or '\r'))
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

        /// <summary>
        /// The text as glyph indices. With its first glyph the font of the document's font table becomes part of the
        /// document: a value that is only looked at and then left to the viewer adds nothing, and neither does an
        /// appearance that shows no text, whose font would be saved without a glyph and with an empty ToUnicode map.
        /// </summary>
        public override string Operand(string text)
        {
            var glyphs = Glyphs(text);
            if (glyphs.Length > 0)
            {
                if (_font == null)
                {
                    _font = _document.FontTable.GetOrCreateFont(_typeface, FontType.Type0Unicode);
                    // A font of the table becomes an object of the document when a resource dictionary first names it.
                    if (_font.Reference == null)
                        _document.IrefTable.Add(_font);
                }
                _font.AddChars(glyphs);
            }
            var operand = new StringBuilder(2 + 4 * glyphs.Length).Append('<');
            foreach (var pair in glyphs)
                operand.Append(pair.GlyphIndex.ToString("X4", CultureInfo.InvariantCulture));
            return operand.Append('>').ToString();
        }

        CodePointGlyphIndexPair[] Glyphs(string text)
            => _descriptor.GlyphIndicesFromCodePoints(UnicodeHelper.Utf32FromString(text));
    }

    /// <summary>
    /// The embedded fonts that were looked for while one form is flattened, by family and style, with the reason when
    /// none can be used: a form of thousands of fields asks the font resolvers once for each family, also for a
    /// family that is not found.
    /// </summary>
    sealed class FieldFontCache
    {
        readonly Dictionary<(string Family, bool Bold, bool Italic), (EmbeddedFieldFont? Font, string? Reason)> _fonts = new();

        public EmbeddedFieldFont? Get(PdfDocument document, string family, bool bold, bool italic, out string? reason)
        {
            if (!_fonts.TryGetValue((family, bold, italic), out var found))
            {
                found.Font = EmbeddedFieldFont.TryCreate(document, family, bold, italic, out found.Reason);
                _fonts.Add((family, bold, italic), found);
            }
            reason = found.Reason;
            return found.Font;
        }
    }
}
