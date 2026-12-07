// FreePDF - MIT, see the LICENSE file in the solution root.

using PdfSharp.Internal;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
        // ===== Later changes =====

        // The first change after the signed revision that its permissions forbid; else, when only the signed fields are
        // protected (an approval signature), the first change beyond P=3; or a problem that kept the check from running.
        static (string? Forbidden, string? Unexpected, string? Problem) LaterChanges(Context context, int end)
        {
            var document = context.Document;
            PdfDocument revision;
            try
            {
                revision = context.Revision(end);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (null, null, $"The signed revision cannot be read on its own: {ex.Message}");
            }
            // A file that opens only in Import mode was read with repairs, or with problems an update would not survive: what
            // its revisions hold cannot be told apart reliably.
            if (revision.OpenMode != PdfDocumentOpenMode.Append || document.OpenMode != PdfDocumentOpenMode.Append
                || revision.ParsedObjects is not { } before || document.ParsedObjects is not { } after)
            {
                return (null, null, "Later changes cannot be compared reliably: the file or its signed revision does not open for comparison.");
            }
            {
                var permissions = PdfModificationPermissions.Read(revision);
                if (permissions == null)
                    return (null, null, "The signed revision has no signed signature field.");

                // A later trailer may point at another catalog or encryption dictionary, which no changed object shows.
                string? replaced = null;
                if (!SameTrailerEntry(before, after, PdfTrailer.Keys.Root))
                    replaced = "replacing the document catalog (trailer /Root)";
                else if (!SameTrailerEntry(before, after, PdfTrailer.Keys.Encrypt))
                    replaced = "replacing the encryption dictionary (trailer /Encrypt)";

                // One budget for every walk of this check: the comparison, the rules (twice for an approval signature) and
                // the empty signature widgets.
                var walker = PdfObjectWalker.For(revision, document);
                var (changed, added) = Changes(before, after, walker);

                if (replaced != null)
                    return permissions.LimitsChanges ? (replaced, null, null) : (null, replaced, null);

                // A certification or a lock: what it does not permit is forbidden. Without one, the signed fields
                // themselves are still protected (checked first, so that a lesser change cannot hide it), and anything
                // beyond filling in fields, signing and validation data (P=2) changes what was signed.
                if (Refusal(permissions) is { } change)
                    return (change, null, null);
                if (!permissions.LimitsChanges && Refusal(permissions.AtMost(2)) is { } unexpected)
                    return (null, unexpected, null);
                // Adding or changing an empty signature field is permitted, but one that shows something can cover what
                // was signed: every such widget on the pages whose dictionary, parents or appearance changed counts.
                if (ChangedEmptySignatureWidget(document, after, [.. changed, .. added], walker) is { } widgetChange)
                    return (null, widgetChange, null);
                return (null, null, null);

                string? Refusal(PdfModificationPermissions rules)
                {
                    try
                    {
                        rules.CheckParsed(revision, document, changed, walker);
                        return null;
                    }
                    catch (InvalidOperationException ex) when (ex.Data[PdfModificationPermissions.RefusedChangeKey] is string refused)
                    {
                        return refused;
                    }
                }
            }
        }

        // Compared as parsed, the objects of the signed revision that the file holds otherwise, or no longer has while it
        // still refers to them (changed), and the objects the later revisions add (added). Every object the trailer reaches
        // in either of them counts; an object nothing refers to is no part of the document.
        static (List<PdfObjectID> Changed, List<PdfObjectID> Added) Changes(PdfParsedObjects before, PdfParsedObjects after, PdfObjectWalker walker)
        {
            var reachedBefore = before.Reachable(walker);
            var reachedAfter = after.Reachable(walker);
            var changed = new List<PdfObjectID>();
            var added = new List<PdfObjectID>();
            foreach (var id in reachedBefore.Union(reachedAfter).OrderBy(id => id.ObjectNumber).ThenBy(id => id.GenerationNumber))
            {
                walker.Step();
                bool inBefore = before.Get(id) != null, inAfter = after.Get(id) != null;
                if (!inBefore)
                {
                    if (inAfter)
                        added.Add(id);
                }
                else if (!inAfter)
                {
                    if (reachedAfter.Contains(id))
                        changed.Add(id);
                }
                else if (!PdfParsedObjects.Same(before, after, id))
                    changed.Add(id);
            }
            return (changed, added);
        }

        // A visible widget of a signature field without a signature (field type and value inherited through /Parent, ISO
        // 32000-1 12.7.3.1) that a later update added or changed: its dictionary, its parents, or anything its appearance
        // or appearance characteristics refer to. Read as parsed; the reader's page list says which objects are pages.
        static string? ChangedEmptySignatureWidget(PdfDocument document, PdfParsedObjects parsed, List<PdfObjectID> written, PdfObjectWalker walker)
        {
            var changed = new HashSet<PdfObjectID>(written);
            // What the widgets draw, walked for one widget and found unchanged, is not walked again for another.
            var unchanged = new HashSet<PdfObjectID>();
            for (int index = 0; index < document.PageCount; index++)
            {
                walker.Step();
                var page = document.Pages[index];
                if (page.Reference == null || parsed.Get(page.ObjectID) is not PdfDictionary parsedPage
                    || Resolve(parsedPage.Elements["/Annots"]) is not PdfArray annotations)
                {
                    continue;
                }
                foreach (var item in annotations.Elements)
                {
                    walker.Step();
                    if (Resolve(item) is not PdfDictionary widget || !IsVisibleEmptySignatureWidget(widget, walker))
                        continue;
                    if (DependsOnChanged(item, widget, changed, unchanged, walker))
                        return $"adding or changing a visible signature field without a signature on page {index + 1}";
                }
            }
            return null;
        }

        static bool IsVisibleEmptySignatureWidget(PdfDictionary widget, PdfObjectWalker walker)
        {
            if (NameOf(widget, "/Subtype") != "/Widget")
                return false;
            if (NameValue(Inherited(widget, "/FT", walker)) != "/Sig" || Inherited(widget, "/V", walker) is PdfDictionary)
                return false;
            int flags = Number(Resolve(widget.Elements["/F"])) is { } f ? (int)f : 0;
            if ((flags & 2) != 0)
                return false;
            bool shows = widget.Elements.ContainsKey("/AP")
                         || (Resolve(widget.Elements["/MK"]) as PdfDictionary)?.Elements.ContainsKey("/BG") == true;
            return shows && HasArea(widget);
        }

        // An inheritable field entry: the widget's, else that of its nearest parent that has it.
        static PdfItem? Inherited(PdfDictionary dictionary, string key, PdfObjectWalker walker)
        {
            // As deep as a field tree may be read (FreePdfLimits.Forms.MaxFieldDepth), each node once: a shorter limit
            // would miss an inherited /FT /Sig the reader accepts, and a widget's changed appearance with it.
            var visited = new HashSet<PdfDictionary>();
            var current = dictionary;
            for (int level = 0; current != null && level <= FreePdfLimits.Forms.MaxFieldDepth && visited.Add(current); level++)
            {
                walker.Step();
                if (Resolve(current.Elements[key]) is { } value and not PdfNull and not PdfNullObject)
                    return value;
                current = Resolve(current.Elements["/Parent"]) as PdfDictionary;
            }
            return null;
        }

        // The widget, its parents and everything its /AP and /MK refer to: one of them changed. `unchanged` holds what the
        // walks for other widgets took: each found nothing changed, to the end, so it is not walked again.
        static bool DependsOnChanged(PdfItem widgetItem, PdfDictionary widget, HashSet<PdfObjectID> changed, HashSet<PdfObjectID> unchanged,
            PdfObjectWalker walker)
        {
            // The widget and its parents changed themselves (a parent's entries are inherited values): as many parents as
            // a field tree may have (FreePdfLimits.Forms.MaxFieldDepth), each once, a /Parent that leads back ending the
            // chain. Their other entries (kids, page, actions) are not what the widget draws, so they are only checked
            // here.
            var parents = new HashSet<PdfObjectID>();
            if (widgetItem is PdfReference self)
            {
                if (changed.Contains(self.ObjectID))
                    return true;
                parents.Add(self.ObjectID);
            }
            for (var parent = widget.Elements["/Parent"]; parent != null && parents.Count <= FreePdfLimits.Forms.MaxFieldDepth;)
            {
                walker.Step();
                if (parent is PdfReference r)
                {
                    if (!parents.Add(r.ObjectID))
                        break;
                    if (changed.Contains(r.ObjectID))
                        return true;
                }
                parent = (Resolve(parent) as PdfDictionary)?.Elements["/Parent"];
            }
            // What the widget draws (/AP, /MK) is followed to the end, whatever it reaches and whatever its entries are
            // called: a parent field, a page or the catalog may serve as resources.
            return walker.Walk([widget.Elements["/AP"], widget.Elements["/MK"]], reference => unchanged.Add(reference.ObjectID),
                stop: reference => changed.Contains(reference.ObjectID)) != null;
        }

        // A widget's /Rect with area; any entry that is not a number counts as area, to be safe.
        static bool HasArea(PdfDictionary widget)
        {
            if (Resolve(widget.Elements["/Rect"]) is not PdfArray rect || rect.Elements.Count != 4)
                return false;
            var numbers = rect.Elements.Select(e => Number(Resolve(e))).ToArray();
            if (numbers.Any(n => n == null))
                return true;
            return numbers[0] != numbers[2] && numbers[1] != numbers[3];
        }

        static double? Number(PdfItem? item) => item switch
        {
            PdfInteger i => i.Value,
            PdfIntegerObject i => i.Value,
            PdfReal r => r.Value,
            PdfRealObject r => r.Value,
            PdfLongInteger l => l.Value,
            _ => null,
        };

        // A trailer entry as parsed is the same object (by reference) or the same direct value.
        static bool SameTrailerEntry(PdfParsedObjects revision, PdfParsedObjects document, string key)
        {
            var before = revision.Trailer.Elements[key];
            var after = document.Trailer.Elements[key];
            if (before is PdfReference || after is PdfReference)
                return (before as PdfReference)?.ObjectID == (after as PdfReference)?.ObjectID;
            if (before != null && after != null)
            {
                return PdfParsedObjects.SameValue(revision.Document, before, document.Document, after);
            }
            return before == null && after == null;
        }
    }
}
