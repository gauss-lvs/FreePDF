// FreePDF - MIT licence. See the LICENSE file in the solution root.

using System.Globalization;
using System.Text;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.Internal;

namespace PdfSharp.Pdf.Forms
{
    /// <summary>
    /// Builds the normal appearance (/AP /N) of text and choice field widgets from the field value, the default
    /// appearance (/DA), the alignment (/Q) and the widget's border and background (/MK), as ISO 32000-1 12.7.3.3
    /// describes for variable text. The text is drawn with the /DA font from the form's default resources (/DR), or,
    /// when that font cannot write the text, with a font that FreePDF embeds (<see cref="EmbeddedFieldFont"/>).
    /// </summary>
    static class FieldAppearance
    {
        const double Padding = 2;

        /// <summary>
        /// How a field's content is drawn, once that is decided: the font, the size and colour of the default
        /// appearance, the alignment, and the text as it is written.
        /// </summary>
        internal sealed class Drawing(PdfFormTextFieldBase field, FieldFont font, double fontSize, string color, int alignment,
            FieldContent content)
        {
            /// <summary>
            /// True if the text is written with a font that FreePDF embeds, as four hexadecimal digits a character.
            /// </summary>
            public bool UsesEmbeddedFont => font is EmbeddedFieldFont;

            /// <summary>
            /// Builds the normal appearance of every widget of the field.
            /// </summary>
            public void Apply()
            {
                foreach (var widget in field.GetWidgets())
                    Build(widget, font, fontSize, color, alignment, field, content);
            }
        }

        /// <summary>
        /// Decides how the content is drawn. Null if FreePDF cannot draw it: the default appearance names no font of
        /// the form's default resources, or neither that font nor an embedded one can write the text. The caller then
        /// chooses between NeedAppearances and an error; <paramref name="reason"/> says why the embedded font was
        /// not used, when that was tried. Nothing is added to the document before <see cref="Drawing.Apply"/>.
        /// <paramref name="fonts"/> keeps the embedded fonts that were looked for, for a caller that plans many fields.
        /// </summary>
        public static Drawing? Plan(PdfFormTextFieldBase field, FieldContent content, out string? reason, FieldFontCache? fonts = null)
        {
            reason = null;
            var form = field.Owner.Catalog.GetAcroForm();
            var da = Inherited(field, "/DA") ?? form?.Elements.GetString("/DA") ?? "";
            if (!TryParseDefaultAppearance(da, out var fontName, out var fontSize, out var color))
                return null;
            var fontRef = FindFont(field, form, fontName);
            var ownFont = fontRef?.Value as PdfDictionary;
            var alignment = (int)InheritedInteger(field, "/Q", form);

            // The form's own font, for a value that it can write as the value is.
            if (ownFont != null && CanEncode(ownFont, content.AllText))
                return new Drawing(field, new SimpleFieldFont(fontName, fontRef!, ownFont), fontSize, color, alignment, content);

            // A symbol font shows a symbol for each character code: neither another reading of the text nor another
            // font shows what it shows.
            if (!TryGetLikeness(ownFont, out var likeFamily, out var bold, out var italic))
                return null;

            // Composed characters: "e" and a combining acute accent are one character of WinAnsi, and one glyph.
            var composed = content.Composed();
            if (ownFont != null && CanEncode(ownFont, composed.AllText))
                return new Drawing(field, new SimpleFieldFont(fontName, fontRef!, ownFont), fontSize, color, alignment, composed);

            // An embedded font in place of the form's own. Without a font of the form's there is none to take the
            // place of, unless the caller named a family.
            var family = form?.FallbackFontFamily;
            if (ownFont == null && family == null)
                return null;

            // A line break is a break in the lines of a multiline text field. Anywhere else it is a character to draw.
            bool lineBreaks = content.Options == null && field.TestFlag(PdfFormFieldFlags.Multiline);
            // The texts that are drawn: each option of a list box by itself, or the one text.
            var texts = composed.Options ?? [composed.Text];
            int undrawn = FirstIn(texts, text => FirstCharacterNotDrawn(text, lineBreaks));
            if (undrawn >= 0)
            {
                reason = Invariant($"U+{undrawn:X4} is not of a script that FreePDF draws, which are those written from left to right with one glyph for each character");
                return null;
            }

            fonts ??= new FieldFontCache();
            var embedded = fonts.Get(field.Owner, family ?? likeFamily, bold, italic, out reason);
            if (embedded == null && family == null && likeFamily != DefaultFamily)
                embedded = fonts.Get(field.Owner, DefaultFamily, bold, italic, out reason);
            if (embedded == null)
                return null;
            int missing = FirstIn(texts, text => embedded.FirstCharacterWithoutGlyph(text, lineBreaks));
            if (missing >= 0)
            {
                reason = Invariant($"the font '{EmbeddedFieldFont.Short(embedded.FamilyName)}' has no glyph for U+{missing:X4}");
                return null;
            }
            return new Drawing(field, embedded, fontSize, color, alignment, composed);
        }

        const string DefaultFamily = "Arial";

        /// <summary>
        /// The first character that <paramref name="find"/> gives for one of the texts, or -1 if it gives none.
        /// </summary>
        static int FirstIn(IReadOnlyList<string> texts, Func<string, int> find)
        {
            foreach (var text in texts)
            {
                int found = find(text);
                if (found >= 0)
                    return found;
            }
            return -1;
        }

        // A name in a PDF file has 127 bytes at most (ISO 32000-1 Annex C).
        const int MaxNameLength = 127;

        /// <summary>
        /// The family and style of an embedded font that looks like the form's own font, judged by its /BaseFont: Arial
        /// for Helvetica, Times New Roman for Times, Courier New for Courier, each of which the font resolvers know or
        /// replace by a font of the same widths; any other name without its subset tag and style. False for Symbol
        /// and ZapfDingbats, whose characters are no text.
        /// </summary>
        static bool TryGetLikeness(PdfDictionary? ownFont, out string family, out bool bold, out bool italic)
        {
            family = DefaultFamily;
            bold = italic = false;
            if (ownFont == null)
                return true;
            // (GetName gives "/" for a missing entry.)
            var baseFont = ownFont.Elements.GetName("/BaseFont");
            // A longer name is no font's name. It is not copied, not searched and not given to the font resolvers: a
            // file could make every field work on a name of megabytes.
            if (baseFont.Length > MaxNameLength + 1)
                return true;
            var name = baseFont.TrimStart('/');
            if (name.Length > 7 && name[6] == '+')
                name = name.Substring(7);
            if (name is "Symbol" or "ZapfDingbats")
                return false;
            bold = name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0;
            italic = name.IndexOf("Italic", StringComparison.OrdinalIgnoreCase) >= 0
                     || name.IndexOf("Oblique", StringComparison.OrdinalIgnoreCase) >= 0;
            if (name.Length == 0 || name.StartsWith("Helvetica", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Arial", StringComparison.OrdinalIgnoreCase))
                return true;
            if (name.StartsWith("Times", StringComparison.OrdinalIgnoreCase))
                family = "Times New Roman";
            else if (name.StartsWith("Courier", StringComparison.OrdinalIgnoreCase))
                family = "Courier New";
            else
            {
                int end = name.IndexOfAny(['-', ',']);
                family = end > 0 ? name.Substring(0, end) : name;
            }
            return true;
        }

        /// <summary>
        /// The first character that FreePDF does not draw with an embedded font, or -1. It writes one glyph for each
        /// character from left to right, so it draws the characters for which that is how they are written, by
        /// their Unicode blocks: Latin, Greek, Cyrillic, Armenian, Georgian, punctuation, symbols, Chinese, Japanese
        /// and Korean syllables. Every other character is left out, because drawing it this way shows something
        /// else than the text: scripts written from right to left (Hebrew, Arabic), scripts whose glyphs depend on
        /// their neighbours (Arabic, the Indic scripts, Khmer, Myanmar, Mongolian) or need positions (Thai, Tibetan,
        /// combining marks that composing leaves), the controls of the bidirectional algorithm, joiners, variation
        /// selectors and emoji, and characters that are not assigned to these blocks. A line break counts as drawn
        /// where the text is drawn in lines.
        /// </summary>
        static int FirstCharacterNotDrawn(string text, bool lineBreaks)
        {
            for (int index = 0; index < text.Length; index++)
            {
                int codePoint = text[index];
                if (Char.IsHighSurrogate(text[index]) && index + 1 < text.Length && Char.IsLowSurrogate(text[index + 1]))
                    codePoint = Char.ConvertToUtf32(text[index], text[++index]);
                if (lineBreaks && codePoint is '\n' or '\r')
                    continue;
                if (!IsDrawn(codePoint))
                    return codePoint;
            }
            return -1;
        }

        static bool IsDrawn(int codePoint)
        {
            // The first and last character of each range, in ascending order.
            int low = 0, high = DrawnRanges.Length / 2 - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (codePoint < DrawnRanges[2 * middle])
                    high = middle - 1;
                else if (codePoint > DrawnRanges[2 * middle + 1])
                    low = middle + 1;
                else
                    return true;
            }
            return false;
        }

        static readonly int[] DrawnRanges =
        [
            0x0020, 0x007E,     // Basic Latin
            0x00A0, 0x00AC,     // Latin-1 Supplement, without the soft hyphen (U+00AD)
            0x00AE, 0x02FF,     // Latin-1 Supplement, Latin Extended-A and -B, IPA Extensions, Spacing Modifier Letters
            0x0370, 0x03FF,     // Greek and Coptic
            0x0400, 0x0482,     // Cyrillic, without its combining marks (U+0483 to U+0489)
            0x048A, 0x052F,     // Cyrillic, Cyrillic Supplement
            0x0531, 0x058F,     // Armenian
            0x10A0, 0x10FF,     // Georgian
            0x1C90, 0x1CBF,     // Georgian Extended
            0x1E00, 0x1FFF,     // Latin Extended Additional, Greek Extended
            0x2000, 0x200A,     // spaces
            0x2010, 0x2027,     // dashes, quotation marks, bullets
            0x202F, 0x205F,     // narrow no-break space, per mille, primes and other punctuation, mathematical space
            0x2070, 0x209F,     // Superscripts and Subscripts
            0x20A0, 0x20CF,     // Currency Symbols
            0x2100, 0x218F,     // Letterlike Symbols, Number Forms
            0x2190, 0x23FF,     // Arrows, Mathematical Operators, Miscellaneous Technical
            0x2460, 0x27BF,     // Enclosed Alphanumerics, Box Drawing, Block Elements, Geometric Shapes, symbols, Dingbats
            0x3000, 0x3029,     // CJK Symbols and Punctuation, without its combining tone marks (U+302A to U+302F)
            0x3030, 0x3030,     // wavy dash
            0x3036, 0x303F,     // CJK Symbols and Punctuation, without the vertical kana repeat marks (U+3031 to U+3035)
            0x3041, 0x3096,     // Hiragana, without the combining sound marks (U+3099, U+309A)
            0x309B, 0x30FF,     // Hiragana sound marks that take space, Katakana
            0x3105, 0x312F,     // Bopomofo
            0x3131, 0x318E,     // Hangul Compatibility Jamo: Korean letters by themselves
            0x31F0, 0x31FF,     // Katakana Phonetic Extensions
            0x3200, 0x33FF,     // Enclosed CJK Letters and Months, CJK Compatibility (units, company forms)
            0x3400, 0x4DBF,     // CJK Unified Ideographs Extension A
            0x4E00, 0x9FFF,     // CJK Unified Ideographs
            0xAC00, 0xD7A3,     // Hangul Syllables
            0xF900, 0xFAFF,     // CJK Compatibility Ideographs
            0xFF01, 0xFF5E,     // fullwidth forms of Basic Latin
            0xFF61, 0xFF9F,     // halfwidth forms of CJK punctuation and Katakana
            0xFFE0, 0xFFE6,     // fullwidth currency and other symbols
            0x1D400, 0x1D7FF,   // Mathematical Alphanumeric Symbols
            0x20000, 0x2A6DF,   // CJK Unified Ideographs Extension B
            0x2A700, 0x2EE5F,   // CJK Unified Ideographs Extensions C, D, E, F and I
            0x2F800, 0x2FA1F,   // CJK Compatibility Ideographs Supplement
            0x30000, 0x323AF,   // CJK Unified Ideographs Extensions G and H
        ];

        static void Build(PdfDictionary widget, FieldFont font, double fontSize, string color, int alignment,
            PdfFormField field, FieldContent content)
        {
            if (!widget.Elements.TryGetRectangle(PdfAnnotation.Keys.Rect, out var rect))
                return;
            double width = Math.Abs(rect.X2 - rect.X1);
            double height = Math.Abs(rect.Y2 - rect.Y1);
            var stream = new StringBuilder();

            var mk = widget.Elements.GetDictionary("/MK");
            var background = ColorOperator(mk?.Elements.GetArray("/BG"), fill: true);
            var border = ColorOperator(mk?.Elements.GetArray("/BC"), fill: false);
            double borderWidth = BorderWidth(widget, border != null);
            if (background != null)
                stream.Append(Invariant($"{background} 0 0 {width} {height} re f\n"));
            if (border != null && borderWidth > 0)
                stream.Append(Invariant($"{border} {borderWidth} w {borderWidth / 2} {borderWidth / 2} {width - borderWidth} {height - borderWidth} re S\n"));

            double inset = borderWidth + Padding;
            stream.Append("/Tx BMC\nq\n");
            stream.Append(Invariant($"{inset - 1} {inset - 1} {width - 2 * inset + 2} {height - 2 * inset + 2} re W n\n"));

            if (content.Options != null)
                AppendListBox(stream, font, fontSize, color, width, height, inset, content);
            else if (field.TestFlag(PdfFormFieldFlags.Multiline))
                AppendLines(stream, font, fontSize, color, alignment, width, height, inset, content.Text);
            else
                AppendSingleLine(stream, font, fontSize, color, alignment, width, height, inset, content.Text);

            stream.Append("Q\nEMC\n");

            var appearance = new PdfDictionary(field.Owner);
            appearance.Elements.SetName("/Type", "/XObject");
            appearance.Elements.SetName("/Subtype", "/Form");
            appearance.Elements["/BBox"] = new PdfRectangle(0, 0, width, height);
            // The font, unless no text was written with it (a list box too low to show an option).
            if (font.Reference is { } fontReference)
            {
                var fonts = new PdfDictionary(field.Owner);
                fonts.Elements[font.ResourceName] = fontReference;
                var resources = new PdfDictionary(field.Owner);
                resources.Elements["/Font"] = fonts;
                appearance.Elements["/Resources"] = resources;
            }
            appearance.CreateStream(PdfEncoders.RawEncoding.GetBytes(stream.ToString()));
            field.Owner.Internals.AddObject(appearance);

            var ap = new PdfDictionary(field.Owner);
            ap.Elements["/N"] = appearance.Reference;
            widget.Elements["/AP"] = ap;
        }

        static void AppendSingleLine(StringBuilder stream, FieldFont font, double fontSize, string color,
            int alignment, double width, double height, double inset, string text)
        {
            double available = width - 2 * inset;
            double size = fontSize;
            if (size <= 0)
            {
                // Auto size (0): fit the height, then shrink to the width.
                size = Math.Min(12, (height - 2 * inset) * 0.8);
                double natural = font.Measure(text, size);
                if (natural > available && natural > 0)
                    size *= available / natural;
            }
            double x = AlignedX(alignment, font.Measure(text, size), width, inset);
            double y = (height - size * 0.7) / 2;
            stream.Append(Invariant($"BT\n{font.ResourceName} {size} Tf {color}\n{x} {y} Td\n"));
            stream.Append(font.Operand(text)).Append(" Tj\nET\n");
        }

        static void AppendLines(StringBuilder stream, FieldFont font, double fontSize, string color,
            int alignment, double width, double height, double inset, string text)
        {
            double size = fontSize;
            if (size <= 0)
                size = 12;
            double leading = size * 1.15;
            var lines = Wrap(text, font, size, width - 2 * inset);
            double y = height - inset - size;
            stream.Append(Invariant($"BT\n{font.ResourceName} {size} Tf {color}\n"));
            foreach (var line in lines)
            {
                double x = AlignedX(alignment, font.Measure(line, size), width, inset);
                stream.Append(Invariant($"1 0 0 1 {x} {y} Tm\n")).Append(font.Operand(line)).Append(" Tj\n");
                y -= leading;
            }
            stream.Append("ET\n");
        }

        static void AppendListBox(StringBuilder stream, FieldFont font, double fontSize, string color,
            double width, double height, double inset, FieldContent content)
        {
            double size = fontSize;
            if (size <= 0)
                size = 12;
            double leading = size * 1.15;
            double top = height - inset;
            var options = content.Options!;
            // Looked up by hash: searching the list of selected indices for every drawn option took time that grew with
            // the number of options times the number selected.
            var selected = new HashSet<int>(content.SelectedIndices);
            for (int index = 0; index < options.Count; index++)
            {
                double lineTop = top - index * leading;
                if (lineTop - leading < 0)
                    break;
                // Selected options are highlighted as Acrobat does.
                if (selected.Contains(index))
                    stream.Append(Invariant($"0.6 0.75 0.86 rg {inset - 1} {lineTop - leading} {width - 2 * inset + 2} {leading} re f\n"));
                stream.Append(Invariant($"BT\n{font.ResourceName} {size} Tf {color}\n{inset} {lineTop - size} Td\n"));
                stream.Append(font.Operand(options[index])).Append(" Tj\nET\n");
            }
        }

        static double AlignedX(int alignment, double textWidth, double width, double inset)
        {
            if (alignment == 1)
                return (width - textWidth) / 2;
            if (alignment == 2)
                return width - inset - textWidth;
            return inset;
        }

        // Widths add up (no kerning), so each word is measured once and the line's width is kept as it grows: measuring
        // the whole line again for every word made a long value take time that grew with its square.
        static List<string> Wrap(string text, FieldFont font, double size, double available)
        {
            var lines = new List<string>();
            double space = font.Measure(" ", size);
            foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = new StringBuilder();
                double lineWidth = 0;
                foreach (var word in paragraph.Split(' '))
                {
                    double wordWidth = font.Measure(word, size);
                    if (line.Length > 0 && lineWidth + space + wordWidth > available)
                    {
                        lines.Add(line.ToString());
                        line.Clear().Append(word);
                        lineWidth = wordWidth;
                        continue;
                    }
                    if (line.Length > 0)
                    {
                        line.Append(' ');
                        lineWidth += space;
                    }
                    line.Append(word);
                    lineWidth += wordWidth;
                }
                lines.Add(line.ToString());
            }
            return lines;
        }

        /// <summary>
        /// About how many characters the field's appearance takes for each widget: its text, and the operators written for
        /// each line or option, which are of bounded size (the default appearance's operands are written again as plain
        /// numbers, and a font name is at most 128 characters). Counted without joining or wrapping the text.
        /// </summary>
        internal static long SizePerWidget(PdfFormTextFieldBase field, FieldContent content)
        {
            const long perLine = 256;
            long lines = 1;
            if (content.Options != null)
                lines = Math.Max(1, content.Options.Count);
            else if (field.TestFlag(PdfFormFieldFlags.Multiline))
                lines += content.Text.Count(c => c is ' ' or '\n' or '\r');
            return content.TextLength + lines * perLine + 1024;
        }

        /// <summary>
        /// The characters read to build the field's appearances once, apart from its widgets: the default appearance,
        /// which is parsed when the field is checked and when it is drawn, whoever shares it.
        /// </summary>
        internal static long SizePerField(PdfFormTextFieldBase field)
            => 2L * (Inherited(field, "/DA") ?? field.Owner.Catalog.GetAcroForm()?.Elements.GetString("/DA") ?? "").Length;

        /// <summary>
        /// True if the font is a simple font whose encoding FreePDF writes (WinAnsi, or the standard encoding of a
        /// standard font) and every character of the text is in WinAnsi.
        /// </summary>
        static bool CanEncode(PdfDictionary font, string text)
        {
            var subtype = font.Elements.GetName("/Subtype");
            if (subtype is not ("/Type1" or "/TrueType"))
                return false;
            var encoding = font.Elements.GetValue("/Encoding");
            if (encoding is PdfName name && name.Value != "/WinAnsiEncoding")
                return false;
            if (encoding is PdfDictionary)
                return false;
            var bytes = PdfEncoders.WinAnsiEncoding.GetBytes(text);
            return PdfEncoders.WinAnsiEncoding.GetString(bytes) == text;
        }

        static bool TryParseDefaultAppearance(string da, out string fontName, out double fontSize, out string color)
        {
            fontName = "";
            fontSize = 0;
            color = "0 g";
            var tokens = da.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < tokens.Length; index++)
            {
                var token = tokens[index];
                if (token == "Tf" && index >= 2 && tokens[index - 2].StartsWith("/", StringComparison.Ordinal))
                {
                    fontName = tokens[index - 2];
                    double.TryParse(tokens[index - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out fontSize);
                }
                else if (token is "g" or "rg" or "k")
                {
                    int operands = 1;
                    if (token == "rg")
                        operands = 3;
                    else if (token == "k")
                        operands = 4;
                    // The operands are written again as plain numbers: each appearance (and each option of a list box)
                    // repeats them, so one long operand, such as a number padded with zeros, would be copied many times.
                    if (index >= operands)
                    {
                        var values = tokens.Skip(index - operands).Take(operands)
                            .Select(operand => double.TryParse(operand, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0)
                            .Select(value => value.ToString("0.#####", CultureInfo.InvariantCulture));
                        color = String.Join(" ", values) + " " + token;
                    }
                }
            }
            // A name is at most 127 bytes (ISO 32000-1 Annex C); a longer one would be repeated as long.
            return fontName.Length is > 1 and <= 128;
        }

        static PdfReference? FindFont(PdfFormField field, PdfForm? form, string fontName)
        {
            var resources = field.Elements.GetDictionary("/DR") ?? form?.Elements.GetDictionary("/DR");
            var fonts = resources?.Elements.GetDictionary("/Font");
            return fonts?.Elements.GetReference(fontName);
        }

        static string? Inherited(PdfFormField field, string key)
        {
            foreach (var current in field.SelfAndAncestors())
            {
                var value = current.Elements.GetString(key);
                if (!String.IsNullOrEmpty(value))
                    return value;
            }
            return null;
        }

        static int InheritedInteger(PdfFormField field, string key, PdfForm? form)
        {
            foreach (var current in field.SelfAndAncestors())
            {
                if (current.Elements.TryGetInteger(key, out var value))
                    return value;
            }
            if (form != null && form.Elements.TryGetInteger(key, out var formValue))
                return formValue;
            return 0;
        }

        internal static string? ColorOperator(PdfArray? components, bool fill)
        {
            if (components == null || components.Elements.Count == 0)
                return null;
            var values = new List<string>();
            foreach (var item in components.Elements)
            {
                if (item is PdfInteger integer)
                    values.Add(integer.Value.ToString(CultureInfo.InvariantCulture));
                else if (item is PdfReal real)
                    values.Add(real.Value.ToString(CultureInfo.InvariantCulture));
            }
            var op = values.Count switch
            {
                1 => "g",
                3 => "rg",
                4 => "k",
                _ => "",
            };
            if (op.Length == 0)
                return null;
            if (!fill)
                op = op.ToUpperInvariant();
            return String.Join(" ", values) + " " + op;
        }

        internal static double BorderWidth(PdfDictionary widget, bool hasBorderColor)
        {
            var bs = widget.Elements.GetDictionary("/BS");
            if (bs != null && bs.Elements.TryGetReal("/W", out var width))
                return width;
            if (hasBorderColor)
                return 1;
            return 0;
        }

        static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// What a text or choice field shows: one text, or a list of options with the selected ones.
    /// </summary>
    sealed class FieldContent
    {
        public string Text { get; init; } = "";

        public IReadOnlyList<string>? Options { get; init; }

        public IReadOnlyList<int> SelectedIndices { get; init; } = [];

        public string AllText
        {
            get
            {
                if (Options == null)
                    return Text;
                return String.Join("\n", Options);
            }
        }

        /// <summary>The length of <see cref="AllText"/>, without joining the options.</summary>
        public long TextLength => Options == null ? Text.Length : Options.Sum(option => (long)option.Length) + Math.Max(0, Options.Count - 1);

        /// <summary>
        /// The content with composed characters (Unicode normalisation form C): a letter and a combining accent
        /// become the one character that fonts and encodings have for them.
        /// </summary>
        public FieldContent Composed()
            => new() { Text = Compose(Text), Options = Options?.Select(Compose).ToList(), SelectedIndices = SelectedIndices };

        static string Compose(string text)
        {
            try
            {
                return text.IsNormalized(NormalizationForm.FormC) ? text : text.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                // A text with half a surrogate pair cannot be normalised. It is drawn as it is, if a font has it.
                return text;
            }
        }
    }

    /// <summary>
    /// Character widths of a simple font: from its /Widths array, or for a standard font that lists no widths (the
    /// usual /Helv of a form), from Adobe's metrics for the twelve Latin standard fonts. Other fonts without widths
    /// get an average of half the font size, which affects only centred and right-aligned text, wrapping and
    /// automatic font sizes.
    /// </summary>
    sealed class FontWidths
    {
        // By character code; 0 where the font gives no width.
        readonly double[]? _widths;
        readonly short[]? _standardWidths;

        public FontWidths(PdfDictionary font)
        {
            var widths = font.Elements.GetArray("/Widths");
            if (widths == null)
            {
                _standardWidths = StandardFontWidths.Get(StandardFontName(font.Elements.GetName("/BaseFont")));
                return;
            }
            // A text in a single-byte encoding has the codes 0 to 255, so no other entry is read or kept: a file's
            // array can have millions of entries, and every field of a form has its font's widths.
            long firstChar = font.Elements.GetInteger("/FirstChar");
            _widths = new double[256];
            for (int code = 0; code < _widths.Length; code++)
            {
                long index = code - firstChar;
                if (index >= 0 && index < widths.Elements.Count && widths.Elements.TryGetReal((int)index, out var width))
                    _widths[code] = width;
            }
        }

        public double Measure(string text, double size)
        {
            double total = 0;
            foreach (var b in PdfEncoders.WinAnsiEncoding.GetBytes(text))
                total += CharWidth(b);
            return total * size / 1000;
        }

        double CharWidth(byte code)
        {
            if (_widths != null && _widths[code] > 0)
                return _widths[code];
            if (_standardWidths != null && code >= 32 && _standardWidths[code - 32] > 0)
                return _standardWidths[code - 32];
            return 500;
        }

        /// <summary>
        /// Maps a base font name to one of the twelve Latin standard fonts: the standard names themselves, without a
        /// subset prefix (ABCDEF+), and Arial, Times New Roman and Courier New, which are metric-compatible with
        /// Helvetica, Times and Courier.
        /// </summary>
        static string StandardFontName(string baseFont)
        {
            var name = baseFont.TrimStart('/');
            if (name.Length > 7 && name[6] == '+')
                name = name.Substring(7);
            if (StandardFontWidths.Get(name) != null)
                return name;

            bool bold = name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0;
            bool italic = name.IndexOf("Italic", StringComparison.OrdinalIgnoreCase) >= 0
                          || name.IndexOf("Oblique", StringComparison.OrdinalIgnoreCase) >= 0;
            if (name.StartsWith("Arial", StringComparison.OrdinalIgnoreCase))
                return StyledName("Helvetica", bold, italic, "Oblique");
            if (name.StartsWith("TimesNewRoman", StringComparison.OrdinalIgnoreCase))
                return StyledName("Times", bold, italic, "Italic");
            if (name.StartsWith("CourierNew", StringComparison.OrdinalIgnoreCase))
                return StyledName("Courier", bold, italic, "Oblique");
            return name;
        }

        static string StyledName(string family, bool bold, bool italic, string slant)
        {
            if (bold && italic)
                return family + "-Bold" + slant;
            if (bold)
                return family + "-Bold";
            if (italic)
                return family + "-" + slant;
            if (family == "Times")
                return "Times-Roman";
            return family;
        }
    }
}
