// FreePDF - MIT licence. See the LICENSE file in the solution root.

using System.Globalization;
using System.Text;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Internal;

namespace PdfSharp.Pdf.Forms
{
    /// <summary>
    /// Flattens a form (<see cref="PdfDocument.Flatten"/>): draws the normal appearance of every visible widget into
    /// its page's content, placed as ISO 32000-1 12.5.5 describes, then removes the widgets and the form.
    /// </summary>
    static class FormFlattener
    {
        const int HiddenFlag = 1 << 1;

        public static void Flatten(PdfDocument document)
        {
            var form = document.Catalog.GetAcroForm();
            if (form != null)
                PrepareAppearances(form);

            foreach (var page in document.Pages)
                FlattenPage(page);

            document.Catalog.Elements.Remove(PdfCatalog.Keys.AcroForm);
        }

        // The text that flattening may write into new appearances in all.
        const long MaxAppearanceText = 64L * 1024 * 1024;

        /// <summary>
        /// Draws the appearance of every text and choice field that needs one: all of them when the form asks viewers
        /// to build appearances (NeedAppearances), otherwise those with a widget that has none. Nothing is changed if
        /// a value cannot be drawn, so the document is either flattened completely or left as it was.
        /// </summary>
        static void PrepareAppearances(PdfForm form)
        {
            var pending = new List<FieldAppearance.Drawing>();
            // The message names the first few fields, shortened: a form's names are the file's to choose and could be very long.
            const int namesShown = 10;
            var failures = new List<string>();
            int failed = 0;
            string? firstReason = null;
            long planned = 0;
            // One lookup of a font family for the whole form, also of a family that is not found.
            var fonts = new FieldFontCache();
            foreach (var field in form.Fields.GetAllFields())
            {
                var content = field.CurrentContent();
                if (content == null || content.TextLength == 0 || field is not PdfFormTextFieldBase textField)
                    continue;
                if (!form.NeedAppearances && field.GetWidgets().All(widget => NormalAppearance(widget) != null))
                    continue;
                // Each widget gets its own appearance with the whole value and default appearance: one long value, or a
                // list box whose options repeat one long text, and thousands of widgets would build gigabytes. Counted
                // before any text is joined or drawn.
                int widgets = Math.Max(1, field.GetWidgets().Count());
                planned += FieldAppearance.SizePerField(textField) + FieldAppearance.SizePerWidget(textField, content) * widgets;
                ThrowIfTooMuch(planned);
                var drawing = FieldAppearance.Plan(textField, content, out var reason, fonts);
                if (drawing != null)
                {
                    // An embedded font writes a character as four hexadecimal digits, not as one byte.
                    if (drawing.UsesEmbeddedFont)
                    {
                        planned += 3 * content.TextLength * widgets;
                        ThrowIfTooMuch(planned);
                    }
                    pending.Add(drawing);
                }
                else
                {
                    if (failed == 0)
                        firstReason = reason;
                    if (failed++ < namesShown)
                        failures.Add($"'{field.ShortFullName()}'");
                }
            }
            if (failed > 0)
            {
                var more = failed > namesShown ? $" and {failed - namesShown} more" : "";
                var why = firstReason == null ? "" : $" ({firstReason})";
                throw new InvalidOperationException(
                    $"The form cannot be flattened, because FreePDF cannot draw the value of {String.Join(", ", failures)}{more}: its default " +
                    $"appearance needs a font in the form's resources that can encode the text{why}. The document was not changed.");
            }
            foreach (var drawing in pending)
                drawing.Apply();

            static void ThrowIfTooMuch(long planned)
            {
                if (planned > MaxAppearanceText)
                {
                    throw new InvalidOperationException(
                        $"The form cannot be flattened, because its field values would make more than {MaxAppearanceText} characters " +
                        "of appearances. The document was not changed.");
                }
            }
        }

        static void FlattenPage(PdfPage page)
        {
            var annotations = page.Elements.GetArray("/Annots");
            if (annotations == null)
                return;

            var kept = new List<PdfItem>();
            var drawing = new StringBuilder();
            // The number tried next for an XObject name. Kept for the page: starting at 0 for every widget made the
            // time grow with the square of their number.
            int nextNumber = 0;
            foreach (var item in annotations.Elements)
            {
                var entry = item;
                PdfReference.Dereference(ref entry);
                if (entry is not PdfDictionary annotation || annotation.Elements.GetName("/Subtype") != "/Widget")
                {
                    kept.Add(item);
                    continue;
                }
                var appearance = NormalAppearance(annotation);
                if (appearance == null || (annotation.Elements.GetInteger("/F") & HiddenFlag) != 0)
                    continue;
                if (!annotation.Elements.TryGetRectangle("/Rect", out var rect) || !TryPlacement(appearance, rect, out var placement))
                    continue;
                var name = AddXObject(page, appearance, ref nextNumber);
                drawing.Append("q ").Append(placement).Append(" cm ").Append(name).Append(" Do Q\n");
            }

            if (kept.Count == 0)
                page.Elements.Remove("/Annots");
            else
            {
                annotations.Elements.Clear();
                foreach (var item in kept)
                    annotations.Elements.Add(item);
            }

            if (drawing.Length == 0)
                return;
            // Keep the page's own graphics state from leaking into the drawn fields. The page's content is not decoded.
            // The streams are read as one: a newline first keeps the Q from joining the page's last token or comment.
            page.WrapContent(PdfEncoders.RawEncoding.GetBytes("q\n"), PdfEncoders.RawEncoding.GetBytes("\nQ\n" + drawing));
        }

        /// <summary>
        /// The widget's normal appearance stream: /AP /N itself, or for a check box or radio button the state named
        /// by /AS. Null if there is none.
        /// </summary>
        internal static PdfDictionary? NormalAppearance(PdfDictionary widget)
        {
            var normalEntry = widget.Elements.GetDictionary("/AP")?.Elements["/N"];
            if (normalEntry == null)
                return null;
            PdfItem normal = normalEntry;
            PdfReference.Dereference(ref normal);
            if (normal is not PdfDictionary appearances)
                return null;
            if (appearances.Stream != null)
                return appearances;
            // (GetName gives "/" for a missing /AS, which would pick a state named by the empty name.)
            if (!widget.Elements.ContainsKey("/AS"))
                return null;
            var state = widget.Elements.GetName("/AS");
            var stateAppearance = appearances.Elements.GetDictionary(state);
            if (stateAppearance?.Stream == null)
                return null;
            return stateAppearance;
        }

        /// <summary>
        /// The matrix that maps the appearance's bounding box, transformed by its /Matrix, onto the widget's
        /// rectangle (ISO 32000-1 12.5.5, algorithm 8.1 step 2). False for an empty box or rectangle.
        /// </summary>
        static bool TryPlacement(PdfDictionary appearance, PdfRectangle rect, out string placement)
        {
            placement = "";
            if (!appearance.Elements.TryGetRectangle("/BBox", out var box))
                return false;
            double a = 1, b = 0, c = 0, d = 1, e = 0, f = 0;
            if (appearance.Elements.GetArray("/Matrix") is { Elements.Count: 6 } matrix)
            {
                matrix.Elements.TryGetReal(0, out a);
                matrix.Elements.TryGetReal(1, out b);
                matrix.Elements.TryGetReal(2, out c);
                matrix.Elements.TryGetReal(3, out d);
                matrix.Elements.TryGetReal(4, out e);
                matrix.Elements.TryGetReal(5, out f);
            }

            double minX = Double.MaxValue, minY = Double.MaxValue, maxX = Double.MinValue, maxY = Double.MinValue;
            foreach (var (x, y) in new[] { (box.X1, box.Y1), (box.X2, box.Y1), (box.X1, box.Y2), (box.X2, box.Y2) })
            {
                double tx = a * x + c * y + e;
                double ty = b * x + d * y + f;
                minX = Math.Min(minX, tx);
                minY = Math.Min(minY, ty);
                maxX = Math.Max(maxX, tx);
                maxY = Math.Max(maxY, ty);
            }

            double left = Math.Min(rect.X1, rect.X2);
            double bottom = Math.Min(rect.Y1, rect.Y2);
            double width = Math.Abs(rect.X2 - rect.X1);
            double height = Math.Abs(rect.Y2 - rect.Y1);
            if (maxX - minX <= 0 || maxY - minY <= 0 || width <= 0 || height <= 0)
                return false;

            double scaleX = width / (maxX - minX);
            double scaleY = height / (maxY - minY);
            placement = String.Join(" ", new[] { scaleX, 0, 0, scaleY, left - minX * scaleX, bottom - minY * scaleY }
                .Select(value => value.ToString("0.#####", CultureInfo.InvariantCulture)));
            return true;
        }

        /// <summary>
        /// Adds the appearance stream to the page's XObject resources under a new name and returns that name. The
        /// name is the first free one from <paramref name="nextNumber"/> on, which then moves past it.
        /// </summary>
        static string AddXObject(PdfPage page, PdfDictionary appearance, ref int nextNumber)
        {
            // (GetName gives "/", not "", for a missing entry.)
            if (!appearance.Elements.ContainsKey("/Subtype"))
                appearance.Elements.SetName("/Subtype", "/Form");
            if (appearance.Reference == null)
                page.Owner.Internals.AddObject(appearance);
            var resources = page.Resources;
            var xObjects = resources.Elements.GetDictionary("/XObject");
            if (xObjects == null)
            {
                xObjects = new PdfDictionary(page.Owner);
                resources.Elements["/XObject"] = xObjects;
            }
            string name;
            do
                name = "/FreePDFField" + (nextNumber++).ToString(CultureInfo.InvariantCulture);
            while (xObjects.Elements.ContainsKey(name));
            xObjects.Elements[name] = appearance.RequiredReference;
            return name;
        }
    }
}
