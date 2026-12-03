// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Pdf.Advanced;

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// The changes the signatures of a document permit after they were made: the certification signature's
    /// permission (DocMDP, ISO 32000-1 12.8.2.2) and the fields that signatures lock (FieldMDP, 12.8.2.4, and the
    /// signature field's /Lock dictionary, ISO 32000-2 Table 233). An Append-mode save that would change more is
    /// refused before anything is written, because validators would then report those signatures as broken.
    /// </summary>
    sealed class PdfModificationPermissions
    {
        // No certification: only signed signature fields and locked fields are protected.
        const int Unrestricted = 4;

        PdfModificationPermissions(int permission, List<FieldLock> locks, bool certified)
        {
            _permission = permission;
            _certified = certified;
            _locks = locks;
        }

        /// <summary>
        /// Reads the permissions of a document that was just opened. Returns null if it has no signed signature field,
        /// so that nothing is protected.
        /// </summary>
        internal static PdfModificationPermissions? Read(PdfDocument document)
        {
            int permission = Unrestricted;
            var locks = new List<FieldLock>();
            bool signed = false;
            bool certified = false;

            if (Resolve(document.Catalog.Elements[PdfCatalog.Keys.Perms]) is PdfDictionary perms
                && Resolve(perms.Elements["/DocMDP"]) is PdfDictionary certification)
            {
                permission = Math.Min(permission, CertificationLevel(certification) ?? 2);
                certified = true;
            }

            // Signed signature fields: the FieldMDP and DocMDP references of their signatures, and their locks.
            foreach (var field in Fields(document.Catalog, names: false))
            {
                if (!IsSigned(field, out var signature))
                    continue;
                signed = true;
                if (Resolve(signature.Elements["/Reference"]) is PdfArray references)
                {
                    foreach (var item in references.Elements)
                    {
                        if (Resolve(item) is not PdfDictionary reference)
                            continue;
                        var parameters = Resolve(reference.Elements["/TransformParams"]) as PdfDictionary;
                        var method = reference.Elements.GetName("/TransformMethod");
                        if (method == "/DocMDP")
                        {
                            permission = Math.Min(permission, Level(parameters) ?? 2);
                            certified = true;
                        }
                        else if (method == "/FieldMDP" && parameters != null)
                            locks.Add(FieldLock.From(parameters));
                    }
                }
                if (Resolve(field.Dictionary.Elements["/Lock"]) is PdfDictionary fieldLock)
                {
                    locks.Add(FieldLock.From(fieldLock));
                    if (Level(fieldLock) is { } level)
                        permission = Math.Min(permission, level);
                }
            }

            if (permission == Unrestricted && locks.Count == 0 && !signed)
                return null;
            return new PdfModificationPermissions(permission, locks, certified);
        }

        /// <summary>
        /// Gets a value indicating whether a certification or a lock limits the changes (P=1 to 3); otherwise only the
        /// signed and locked fields themselves are protected.
        /// </summary>
        internal bool LimitsChanges => _permission != Unrestricted;

        /// <summary>
        /// The same permissions, but no more than the given level: for the signature verifier, which checks the changes
        /// after an approval signature against P=3 (form filling, signing, annotating, validation data).
        /// </summary>
        internal PdfModificationPermissions AtMost(int level) => new(Math.Min(_permission, level), _locks, _certified);

        // A signature field whose /V is a signature dictionary.
        static bool IsSigned(FieldNode field, out PdfDictionary signature)
        {
            signature = null!;
            if (field.Type != "/Sig" || Resolve(field.Dictionary.Elements["/V"]) is not PdfDictionary value)
                return false;
            signature = value;
            return true;
        }

        // The DocMDP level of a certification signature: its /Reference entry with the DocMDP transform.
        static int? CertificationLevel(PdfDictionary signature)
        {
            if (Resolve(signature.Elements["/Reference"]) is not PdfArray references)
                return null;
            foreach (var item in references.Elements)
            {
                if (Resolve(item) is PdfDictionary reference && reference.Elements.GetName("/TransformMethod") == "/DocMDP")
                    return Level(Resolve(reference.Elements["/TransformParams"]) as PdfDictionary) ?? 2;
            }
            return null;
        }

        // /P of transform parameters or a lock: 1, 2 or 3. Any other value, also one that is no integer, is taken as
        // 1, the strictest.
        static int? Level(PdfDictionary? parameters)
        {
            var item = Resolve(parameters?.Elements["/P"]);
            if (item is null or PdfNull or PdfNullObject)
                return null;
            int value = item switch
            {
                PdfInteger integer => integer.Value,
                PdfIntegerObject integer => integer.Value,
                _ => 0,
            };
            if (value is >= 1 and <= 3)
                return value;
            return 1;
        }

        /// <summary>
        /// Throws InvalidOperationException if the update would change more than the signatures permit.
        /// </summary>
        /// <param name="document">The document being saved.</param>
        /// <param name="original">The bytes the document was opened from.</param>
        /// <param name="written">The objects the update writes.</param>
        /// <param name="password">The password the document was opened with, if it is encrypted.</param>
        internal void Check(PdfDocument document, byte[] original, IReadOnlyCollection<PdfReference> written, string? password)
        {
            using var before = PdfReader.Open(new MemoryStream(original, false), password, PdfDocumentOpenMode.Import);
            Check(View.Typed(before), View.Typed(document), written.Select(reference => reference.ObjectID));
        }

        /// <summary>
        /// For the signature verifier: throws InvalidOperationException if a later revision changes more than the
        /// signatures of the signed revision permit. Both documents were read with their objects as parsed
        /// (<see cref="PdfReaderOptions.KeepParsedObjects"/>), which the rules compare and walk; the typed documents only
        /// say which objects are pages.
        /// </summary>
        /// <param name="revision">The signed revision.</param>
        /// <param name="document">The file with the later revisions.</param>
        /// <param name="changed">The objects of the signed revision that differ in the file, also those it no longer has.</param>
        internal void CheckParsed(PdfDocument revision, PdfDocument document, IEnumerable<PdfObjectID> changed)
            => Check(View.Parsed(revision), View.Parsed(document), changed);

        void Check(View before, View after, IEnumerable<PdfObjectID> changed)
        {
            // FreePDF 7.10: at P=1 an update may still add validation data (DSS) and document time-stamps, which
            // ISO 32000-2 12.8.4.3 and 12.8.5 and ETSI EN 319 142-1 (B-LT, B-LTA) add after the signatures; the rules
            // below allow nothing else at P=1.
            var old = new Snapshot(before, forExemptions: true);
            var now = new Snapshot(after, forExemptions: false);

            // Signed signature fields and locked fields cannot change at all: the field, the fields above it, its
            // widgets and their appearances. Nor can they be removed from the form or their pages.
            var protectedObjects = ProtectedObjects(old, out var protectedNodes);
            // The trailer is reached by no object: a new or replaced document information dictionary is checked here.
            if (Restricted && now.Info != old.Info)
                Need(2, "adding or replacing the document information");
            foreach (var id in changed)
            {
                // A new object is reached only through changes to objects of the file, which are checked here.
                if (before.Get(id) is not { } oldObject)
                    continue;
                if (protectedObjects.TryGetValue(id, out var reason))
                    throw ProtectionRefusal($"changing {reason}");
                // Null when the update removes an object that the document still refers to.
                CheckChange(id, oldObject, after.Get(id), old, now);
            }
            // They also keep their place: the same name in the field tree and their widgets on the same page.
            foreach (var pair in protectedNodes)
            {
                if (!now.Fields.TryGetValue(pair.Key, out var field))
                    throw ProtectionRefusal($"removing {pair.Value} from the form");
                if (field.Name != old.Fields[pair.Key].Name)
                    throw ProtectionRefusal($"moving {pair.Value} in the field tree, which renames it '{field.Name}'");
                if (!old.Annotations.TryGetValue(pair.Key, out var oldWidget))
                    continue;
                if (!now.Annotations.TryGetValue(pair.Key, out var newWidget))
                    throw ProtectionRefusal($"removing the widget of {pair.Value} from its page");
                if (newWidget.PageID != oldWidget.PageID)
                    throw ProtectionRefusal($"moving the widget of {pair.Value} to another page");
            }
        }

        // The objects of signed signature fields and locked fields, each with a description of its field: the
        // field, the fields above it, and everything the field refers to (its signature, lock, appearances and their
        // resources), except pages, the catalog, the form and other fields. The field nodes (fields and widgets) are
        // also returned on their own.
        Dictionary<PdfObjectID, string> ProtectedObjects(Snapshot old, out Dictionary<PdfObjectID, string> nodes)
        {
            var result = new Dictionary<PdfObjectID, string>();
            nodes = new Dictionary<PdfObjectID, string>();
            var signedNames = new HashSet<string>(old.Fields.Values.Where(field => IsSigned(field, out _)).Select(field => field.Name), StringComparer.Ordinal);
            foreach (var pair in old.Fields)
            {
                var field = pair.Value;
                string reason;
                if (signedNames.Contains(field.Name))
                    reason = $"the signed signature field '{field.Name}'";
                else if (IsLocked(field.Name))
                    reason = $"the form field '{field.Name}' (locked by a signature)";
                else
                    continue;
                nodes[pair.Key] = reason;
                for (var current = field; current != null; current = Parent(old, current))
                {
                    if (current.Reference != null && !result.ContainsKey(current.Reference.ObjectID))
                        result[current.Reference.ObjectID] = reason;
                }
                foreach (var id in ReferencedObjects(old, field.Dictionary))
                {
                    if (!result.ContainsKey(id))
                        result[id] = reason;
                }
            }
            return result;

            static FieldNode? Parent(Snapshot snapshot, FieldNode field)
            {
                if (field.Parent is { } parent && snapshot.Fields.TryGetValue(parent, out var node))
                    return node;
                return null;
            }
        }

        const int MaxReferencedObjects = 100_000;

        // The indirect objects a field node refers to, directly or through others. The field node's own /Parent, /P (the
        // page) and /Kids are not followed. What it draws (/AP, /MK) is followed to the end, whatever it reaches: a page,
        // the catalog or another field may serve as resources, and stopping there could leave out what is drawn. Its
        // other entries (its value, lock) stop at pages, the page tree, the catalog, the form, other field nodes and other
        // annotations, which have rules of their own (a signature reference's /Data is the catalog). A field that
        // reaches more than MaxReferencedObjects is refused: what it protects cannot all be told.
        static HashSet<PdfObjectID> ReferencedObjects(Snapshot old, PdfDictionary field)
        {
            var result = new HashSet<PdfObjectID>();
            // An object reached first through another entry, where the walk stops at boundaries, is walked again when what
            // the field draws reaches it: then nothing stops it.
            var walkedAsDrawn = new HashSet<PdfObjectID>();
            var pending = new Stack<(PdfItem Item, bool Drawn)>();
            pending.Push((field, false));
            while (pending.Count > 0)
            {
                var (item, drawn) = pending.Pop();
                if (item is PdfReference reference)
                {
                    if (drawn ? !walkedAsDrawn.Add(reference.ObjectID) : old.IsBoundary(reference.ObjectID) || result.Contains(reference.ObjectID))
                        continue;
                    result.Add(reference.ObjectID);
                    if (reference.Value is not { } value)
                        continue;
                    if (result.Count > MaxReferencedObjects)
                    {
                        throw Refused($"A protected form field refers to more than {MaxReferencedObjects} objects.",
                            "a protected form field that refers to more objects than FreePDF follows");
                    }
                    pending.Push((value, drawn));
                }
                else if (item is PdfDictionary dictionary)
                {
                    // The field's own /Parent, /P and /Kids are structure when it is walked as the field; reached again as
                    // something the field draws (its appearance may use it as resources), every entry is followed.
                    bool isField = ReferenceEquals(dictionary, field) && !drawn;
                    foreach (var key in dictionary.Elements.Keys)
                    {
                        if (isField && key is "/Parent" or "/P" or "/Kids")
                            continue;
                        if (dictionary.Elements[key] is { } child)
                            pending.Push((child, drawn || isField && key is "/AP" or "/MK"));
                    }
                }
                else if (item is PdfArray array)
                {
                    foreach (var child in array.Elements)
                        pending.Push((child, drawn));
                }
            }
            return result;
        }

        void CheckChange(PdfObjectID id, PdfObject oldObject, PdfObject? newObject, Snapshot old, Snapshot now)
        {
            // Without a certification, only the protected objects are restricted.
            if (!Restricted)
                return;
            // What a page draws is page content, whatever else it also is (an appearance, the document information, a
            // field, the catalog serving as resources): no exemption below applies to it. When the walk over what pages
            // draw stopped at its limit, the exemptions for what could be drawn (appearances, information, metadata,
            // fields, annotations) are not given either.
            if (old.PageObjects.Contains(id))
                throw Refusal($"changing {Describe(oldObject, id)}, which a page draws");
            bool maybeDrawn = old.PageObjectsIncomplete;
            // The document security store's own objects (ISO 32000-2 12.8.4.3) may change at every level, unless a page
            // could draw them (the walk over what pages draw stopped at its limit).
            if (old.DssObjects.Contains(id) && !maybeDrawn)
                return;

            // An annotation other than a widget, and what it draws, may change only where annotations may (P=3), also where
            // it is a field, a widget, a field's appearance, the document information or the metadata, which may change from
            // P=2.
            bool annotationDrawn = old.AnnotationAppearances.TryGetValue(id, out var annotationPage);
            string annotationPlace = annotationPage >= 0 ? $" on page {annotationPage + 1}" : "";
            bool otherAnnotation = old.Annotations.TryGetValue(id, out var annotationNode) && !annotationNode.IsWidget
                                   || old.AnnotationFields.Contains(id);
            if ((annotationDrawn || otherAnnotation || old.AnnotationAppearancesIncomplete)
                && (old.Fields.ContainsKey(id) || old.Annotations.ContainsKey(id) || old.Appearances.Contains(id) || id == old.Info || id == old.Metadata))
            {
                string change;
                if (annotationDrawn)
                    change = $"changing what an annotation{annotationPlace} draws (object {id.ObjectNumber})";
                else if (otherAnnotation)
                    change = $"changing an annotation other than a widget (object {id.ObjectNumber})";
                else
                    change = $"changing object {id.ObjectNumber}, which an annotation may draw (the annotations reach more objects than FreePDF follows)";
                Need(3, change);
            }

            if (old.Fields.ContainsKey(id) && !maybeDrawn)
            {
                Need(2, $"filling in the form field '{old.Fields[id].Name}'");
                CheckKeys(old, now, oldObject, newObject, $"the form field '{old.Fields[id].Name}'", FieldKeys);
                return;
            }
            // The rules of the structure come before the exemptions further down: a file may also list the catalog, the
            // form, a page or the page tree as an appearance, the document information or the metadata, and replacing
            // one of them must not pass as a new appearance or new information.
            if (id == old.Catalog)
            {
                CheckKeys(old, now, oldObject, newObject, "the document catalog", _permission == 1 ? CatalogKeysAtP1 : CatalogKeys);
                if (oldObject is PdfDictionary oldCatalog && newObject is PdfDictionary newCatalog)
                    CheckFormEntry(old, now, oldCatalog, newCatalog);
                return;
            }
            if (old.Pages.TryGetValue(id, out var pageIndex))
            {
                var description = $"page {pageIndex + 1} (object {id.ObjectNumber})";
                CheckKeys(old, now, oldObject, newObject, description, PageKeys);
                // An indirect /Annots array that keeps its object is checked when that object is written.
                if (ChangedKeys(old, now, oldObject, newObject).Contains("/Annots"))
                {
                    CheckAnnotations(old, now, Resolve((oldObject as PdfDictionary)?.Elements["/Annots"]) as PdfArray,
                        Resolve((newObject as PdfDictionary)?.Elements["/Annots"]) as PdfArray, description);
                }
                return;
            }
            // The page-tree nodes above the pages and their /Kids arrays have no rule that lets them change, whatever
            // other role a file gives them (a /Kids array may also be a page's /Annots).
            if (old.Structure.Contains(id))
                throw Refusal($"changing {Describe(oldObject, id)}, a part of the page tree");
            if (id == old.Form)
            {
                if (oldObject is not PdfDictionary oldForm || newObject is not PdfDictionary newForm)
                    throw Refusal($"changing the interactive form (AcroForm, object {id.ObjectNumber})");
                CheckForm(old, now, oldForm, newForm);
                return;
            }
            if (id == old.FieldArray)
            {
                CheckFieldArray(old, now, oldObject as PdfArray, newObject as PdfArray);
                return;
            }
            // A page's /Annots array, when the document reaches it as such alone.
            if (old.AnnotationArrays.TryGetValue(id, out pageIndex) && !old.AnnotationsReachedOtherwise.Contains(id))
            {
                CheckAnnotations(old, now, oldObject as PdfArray, newObject as PdfArray, $"page {pageIndex + 1}");
                return;
            }
            // An annotation other than a widget may change as a whole only when the document reaches it as an annotation
            // alone (the root of the page tree may call itself a stamp and lie in /Annots).
            if (old.Annotations.TryGetValue(id, out var annotation) && !maybeDrawn
                && (annotation.IsWidget || !old.AnnotationsReachedOtherwise.Contains(id)))
            {
                if (annotation.IsWidget)
                {
                    Need(2, $"changing a form widget on page {annotation.Page + 1}");
                    CheckKeys(old, now, oldObject, newObject, $"a form widget on page {annotation.Page + 1}", WidgetKeys);
                }
                else
                    Need(3, $"changing a {annotation.Subtype} annotation on page {annotation.Page + 1} (object {id.ObjectNumber})");
                return;
            }

            if (old.Appearances.Contains(id) && !maybeDrawn)
            {
                Need(2, $"changing the appearance of a form field (object {id.ObjectNumber})");
                return;
            }
            if (old.AnnotationAppearancesOnly.Contains(id) && !maybeDrawn)
            {
                Need(3, $"changing the appearance of an annotation{annotationPlace} (object {id.ObjectNumber})");
                return;
            }
            // The document information and metadata may change at P=2 and P=3; at P=1 an update that only adds
            // validation data leaves them as they are (PdfIncrementalUpdate does not write /ModDate then).
            if (id == old.Info && old.InfoOnly && !maybeDrawn)
            {
                Need(2, "changing the document information");
                return;
            }
            if (id == old.Metadata && old.MetadataOnly && !maybeDrawn)
            {
                Need(2, "changing the document metadata (XMP)");
                return;
            }
            throw Refusal($"changing {Describe(oldObject, id)}: {string.Join(", ", ChangedKeys(old, now, oldObject, newObject))}");
        }

        // The catalog's /AcroForm: the same indirect form is checked when it is written; a form that is removed is
        // refused; a new or direct form is compared with the old one, and an added form may hold only new signature
        // fields.
        void CheckFormEntry(Snapshot old, Snapshot now, PdfDictionary oldCatalog, PdfDictionary newCatalog)
        {
            var oldItem = oldCatalog.Elements[PdfCatalog.Keys.AcroForm];
            var newItem = newCatalog.Elements[PdfCatalog.Keys.AcroForm];
            if (oldItem is PdfReference oldReference && newItem is PdfReference newReference && oldReference.ObjectID == newReference.ObjectID)
                return;
            var oldForm = Resolve(oldItem) as PdfDictionary;
            var newForm = Resolve(newItem) as PdfDictionary;
            if (oldForm == null && newForm == null)
                return;
            if (newForm == null)
                throw Refusal("removing the interactive form (AcroForm)");
            if (oldForm == null)
            {
                CheckFieldArray(old, now, null, Resolve(newForm.Elements[PdfAcroFormKeys.Fields]) as PdfArray);
                return;
            }
            CheckForm(old, now, oldForm, newForm);
        }

        void CheckForm(Snapshot old, Snapshot now, PdfDictionary oldForm, PdfDictionary newForm)
        {
            CheckKeys(old, now, oldForm, newForm, "the interactive form (AcroForm)", _permission == 1 ? FormKeysAtP1 : FormKeys);
            CheckSignatureFlags(old, now, oldForm, newForm);
            var oldFields = oldForm.Elements[PdfAcroFormKeys.Fields];
            if (oldFields is PdfReference { ObjectID: var fieldArray } && fieldArray == old.FieldArray
                && newForm.Elements[PdfAcroFormKeys.Fields] is PdfReference { ObjectID: var same } && same == fieldArray)
            {
                return; // The array object itself is checked when it is written.
            }
            CheckFieldArray(old, now, Resolve(oldFields) as PdfArray, Resolve(newForm.Elements[PdfAcroFormKeys.Fields]) as PdfArray);
        }

        // The form's /SigFlags may only gain SignaturesExist (1) and AppendOnly (2), which a new signature sets (ISO 32000-1
        // Table 219). Clearing a flag, setting another or removing the entry is a change.
        void CheckSignatureFlags(Snapshot old, Snapshot now, PdfDictionary oldForm, PdfDictionary newForm)
        {
            var oldItem = oldForm.Elements[SignatureFlags];
            var newItem = newForm.Elements[SignatureFlags];
            if (oldItem == null && newItem == null
                || oldItem != null && newItem != null && Same(Serialize(old.View.Document, oldItem), Serialize(now.View.Document, newItem)))
            {
                return;
            }
            int? before = oldItem == null ? 0 : Integer(oldItem);
            int? after = newItem == null ? null : Integer(newItem);
            if (before is { } oldFlags && after is { } newFlags && (oldFlags & ~newFlags) == 0 && (newFlags & ~(oldFlags | 3)) == 0)
                return;
            throw Refusal("changing the signature flags of the interactive form (/SigFlags)");

            static int? Integer(PdfItem item) => Resolve(item) switch
            {
                PdfInteger integer => integer.Value,
                PdfIntegerObject integer => integer.Value,
                _ => null,
            };
        }

        const string SignatureFlags = "/SigFlags";

        // The form's fields may only gain new signature fields.
        void CheckFieldArray(Snapshot old, Snapshot now, PdfArray? oldFields, PdfArray? newFields)
        {
            var before = Entries(oldFields);
            var after = Entries(newFields);
            foreach (var entry in before.Where(entry => !after.Contains(entry)))
                throw Refusal($"removing a form field ({entry})");
            foreach (var item in newFields?.Elements ?? Enumerable.Empty<PdfItem>())
            {
                if (before.Contains(Key(item)))
                    continue;
                if (!IsNewSignatureField(old, now, item))
                    throw Refusal($"adding the form field '{FieldName(item)}'; only signature fields may be added");
                if (_permission == 1 && !IsDocumentTimeStamp(now, item))
                    throw Refusal($"adding the signature field '{FieldName(item)}'; only document time-stamps may be added");
            }
        }

        // Annotations of a page: removing one needs P=3 and never a widget; a new widget must be a new signature
        // field's, another new annotation needs P=3.
        void CheckAnnotations(Snapshot old, Snapshot now, PdfArray? oldAnnotations, PdfArray? newAnnotations, string page)
        {
            var before = Entries(oldAnnotations);
            var after = Entries(newAnnotations);
            foreach (var item in oldAnnotations?.Elements ?? Enumerable.Empty<PdfItem>())
            {
                if (after.Contains(Key(item)))
                    continue;
                if (Resolve(item) is PdfDictionary removed && removed.Elements.GetName("/Subtype") == "/Widget")
                    throw Refusal($"removing a form widget from {page}");
                Need(3, $"removing an annotation from {page}");
            }
            // The annotations that stay keep their order: a later one is drawn over an earlier one, so a stamp moved
            // after a field could cover it.
            var kept = (oldAnnotations?.Elements ?? Enumerable.Empty<PdfItem>()).Select(Key).Where(after.Contains);
            var keptNow = (newAnnotations?.Elements ?? Enumerable.Empty<PdfItem>()).Select(Key).Where(before.Contains);
            if (!kept.SequenceEqual(keptNow, StringComparer.Ordinal))
                Need(3, $"changing the order of the annotations on {page}, which decides what is drawn over what");
            foreach (var item in newAnnotations?.Elements ?? Enumerable.Empty<PdfItem>())
            {
                if (before.Contains(Key(item)))
                    continue;
                if (Resolve(item) is not PdfDictionary added)
                    continue;
                var subtype = added.Elements.GetName("/Subtype");
                if (subtype == "/Widget")
                {
                    if (!IsNewSignatureField(old, now, item))
                        throw Refusal($"adding a form widget to {page}; only signature fields may be added");
                    if (_permission == 1 && !IsDocumentTimeStamp(now, item))
                        throw Refusal($"adding a signature widget to {page}; only document time-stamps may be added");
                }
                else
                {
                    Need(3, $"adding a {subtype.TrimStart('/')} annotation to {page}");
                }
            }
        }

        // A widget or field that the file did not have and that belongs to a signature field.
        static bool IsNewSignatureField(Snapshot old, Snapshot now, PdfItem item)
        {
            if (item is PdfReference reference)
            {
                if (old.View.Get(reference.ObjectID) != null)
                    return false;
                return now.Fields.TryGetValue(reference.ObjectID, out var field) && field.Type == "/Sig";
            }
            return false;
        }

        // A new signature field holding a document time-stamp (ISO 32000-2 12.8.5): /Type /DocTimeStamp with
        // /SubFilter /ETSI.RFC3161, a /ByteRange and /Contents, nothing that changes permissions or acts (no transform
        // /Reference, field lock or action), and no visible widget, so that it cannot cover the page.
        static bool IsDocumentTimeStamp(Snapshot now, PdfItem item)
        {
            if (item is not PdfReference reference || !now.Fields.TryGetValue(reference.ObjectID, out var field))
                return false;
            if (field.Type != "/Sig" || Resolve(field.Dictionary.Elements["/V"]) is not PdfDictionary value)
                return false;
            return NameOf(value, "/Type") == "/DocTimeStamp"
                && NameOf(value, "/SubFilter") == "/ETSI.RFC3161"
                // While FreePDF saves its own, these are still placeholders for the values.
                && value.Elements.ContainsKey("/ByteRange")
                && value.Elements.ContainsKey("/Contents")
                && !value.Elements.ContainsKey("/Reference")
                && !field.Dictionary.Elements.ContainsKey("/Lock")
                && !field.Dictionary.Elements.ContainsKey("/A")
                && !field.Dictionary.Elements.ContainsKey("/AA")
                && Widgets(field.Dictionary).All(IsInvisible);
        }

        static string NameOf(PdfDictionary dictionary, string key) => NameValue(dictionary.Elements[key]) ?? "";

        // A name, also one stored as an indirect object (read as PdfNameObject); null for anything else. Unlike GetName,
        // which gives "/" for a missing entry, a missing name is null.
        internal static string? NameValue(PdfItem? item) => Resolve(item) switch
        {
            PdfName name => name.Value,
            PdfNameObject name => name.Value,
            _ => null,
        };

        // The field itself when it is its own widget, and its kids.
        static IEnumerable<PdfDictionary> Widgets(PdfDictionary field)
        {
            if (NameOf(field, "/Subtype") == "/Widget")
                yield return field;
            if (Resolve(field.Elements["/Kids"]) is PdfArray kids)
            {
                foreach (var kid in kids.Elements)
                {
                    if (Resolve(kid) is PdfDictionary widget)
                        yield return widget;
                }
            }
        }

        // A widget that shows nothing on screen or on paper: Hidden (ISO 32000-1 Table 165; NoView alone still prints and
        // can be toggled), or a rectangle without area.
        static bool IsInvisible(PdfDictionary widget)
        {
            int flags = Resolve(widget.Elements["/F"]) is PdfInteger f ? f.Value : 0;
            if ((flags & 2) != 0)
                return true;
            if (Resolve(widget.Elements["/Rect"]) is not PdfArray rect || rect.Elements.Count != 4)
                return true;
            // Numbers may be indirect objects; anything that is not a number counts as visible, to be safe.
            var numbers = rect.Elements.Select(e => Resolve(e) switch
            {
                PdfInteger i => (double?)i.Value,
                PdfIntegerObject i => i.Value,
                PdfReal r => r.Value,
                PdfRealObject r => r.Value,
                PdfLongInteger l => l.Value,
                _ => null,
            }).ToArray();
            if (numbers.Any(n => n == null))
                return false;
            return numbers[0] == numbers[2] || numbers[1] == numbers[3];
        }

        void CheckKeys(Snapshot old, Snapshot now, PdfObject oldObject, PdfObject? newObject, string description, HashSet<string> allowed)
        {
            var changed = ChangedKeys(old, now, oldObject, newObject).Where(key => !allowed.Contains(key)).ToList();
            if (changed.Count > 0)
                throw Refusal($"changing {description}: {string.Join(", ", changed)}");
        }

        // The keys whose values differ, or "stream data" when a stream's data differs; "its removal" when the update
        // removes an object the document still refers to.
        static List<string> ChangedKeys(Snapshot old, Snapshot now, PdfObject oldObject, PdfObject? newObject)
        {
            var result = new List<string>();
            if (newObject == null)
            {
                result.Add("its removal");
                return result;
            }
            if (oldObject is PdfDictionary oldDictionary && newObject is PdfDictionary newDictionary)
            {
                foreach (var key in oldDictionary.Elements.Keys.Union(newDictionary.Elements.Keys).OrderBy(key => key, StringComparer.Ordinal))
                {
                    var oldValue = oldDictionary.Elements[key];
                    var newValue = newDictionary.Elements[key];
                    if (oldValue == null || newValue == null || !Same(Serialize(old.View.Document, oldValue), Serialize(now.View.Document, newValue)))
                        result.Add(key);
                }
                var oldData = old.View.StreamData(oldDictionary);
                var newData = now.View.StreamData(newDictionary);
                if (oldData != null || newData != null)
                {
                    if (oldData == null || newData == null || !Same(oldData, newData))
                        result.Add("stream data");
                }
                return result;
            }
            if (!Same(Serialize(old.View.Document, oldObject), Serialize(now.View.Document, newObject)))
                result.Add("its content");
            return result;
        }

        void Need(int level, string change)
        {
            if (_permission < level)
                throw Refusal(change);
        }

        bool Restricted => _permission != Unrestricted;

        /// <summary>
        /// Gets a value indicating whether the signatures permit no changes but validation data and document
        /// time-stamps (P=1), so that a save must not update the document information by itself.
        /// </summary>
        internal bool PermitsOnlyValidationData => _permission == 1;

        bool IsLocked(string fieldName) => _locks.Any(fieldLock => fieldLock.Locks(fieldName));

        InvalidOperationException Refusal(string change)
        {
            var permits = _permission switch
            {
                1 => "no changes but validation data and document time-stamps",
                2 => "only filling in forms and signing",
                _ => "only filling in forms, signing and annotating",
            };
            return Refused(
                $"The signatures of this document permit {permits} ({(_certified ? "DocMDP" : "signature field lock")} P={_permission}), so saving would make " +
                $"validators report them as broken: {change}. Nothing was written.",
                change);
        }

        static InvalidOperationException ProtectionRefusal(string change)
            => Refused($"A signature of this document protects what this save changes, so saving would make validators " +
                   $"report that signature as broken: {change}. Nothing was written.", $"{change} (protected by a signature)");

        /// <summary>
        /// The key under which a refusal's <see cref="Exception.Data"/> holds the description of the change alone, for the
        /// signature verifier.
        /// </summary>
        internal const string RefusedChangeKey = "FreePDF.RefusedChange";

        static InvalidOperationException Refused(string message, string change)
        {
            var exception = new InvalidOperationException(message);
            exception.Data[RefusedChangeKey] = change;
            return exception;
        }

        static string Describe(PdfObject value, PdfObjectID id)
        {
            var type = value is PdfDictionary dictionary ? NameValue(dictionary.Elements["/Type"]) : null;
            if (type is null or { Length: <= 1 })
                return $"object {id.ObjectNumber}";
            return $"object {id.ObjectNumber} ({type})";
        }

        static string FieldName(PdfItem item)
        {
            var name = (Resolve(item) as PdfDictionary)?.Elements.GetString("/T");
            if (String.IsNullOrEmpty(name))
                return Key(item);
            return name!;
        }

        // Array entries compared across the original and the update: references by object number, other items as text.
        static HashSet<string> Entries(PdfArray? array)
            => new((array?.Elements ?? Enumerable.Empty<PdfItem>()).Select(Key), StringComparer.Ordinal);

        static string Key(PdfItem item)
        {
            if (item is PdfReference reference)
                return $"{reference.ObjectNumber} {reference.GenerationNumber} R";
            return item.ToString() ?? "";
        }

        static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

        // An item as it is written, in compact layout.
        static byte[] Serialize(PdfDocument document, PdfItem item)
        {
            using var buffer = new MemoryStream();
            var writer = new PdfWriter(buffer, document, null) { Layout = PdfWriterLayout.Compact };
            item.WriteObject(writer);
            return buffer.ToArray();
        }

        static bool Same(byte[] first, byte[] second) => first.Length == second.Length && first.SequenceEqual(second);

        const int MaxQualifiedName = 4096;

        // Every node of the form's field tree with its fully qualified name and its field type, which kids inherit. Without
        // names, every name is "" and none is refused for its length: reading the rules needs no names, and every file opened
        // in Append mode reads them, signed or not.
        static IEnumerable<FieldNode> Fields(PdfDictionary catalog, bool names = true)
        {
            var form = Resolve(catalog.Elements[PdfCatalog.Keys.AcroForm]) as PdfDictionary;
            if (Resolve(form?.Elements[PdfAcroFormKeys.Fields]) is not PdfArray fields)
                yield break;
            var visited = new HashSet<PdfObjectID>();
            var pending = new Stack<(PdfItem Item, string Parent, string? Type, PdfObjectID? ParentID)>();
            foreach (var item in Enumerable.Reverse(fields.Elements))
                pending.Push((item, "", null, null));
            while (pending.Count > 0)
            {
                var (item, parent, inheritedType, parentID) = pending.Pop();
                if (Resolve(item) is not PdfDictionary dictionary)
                    continue;
                if (item is PdfReference reference && !visited.Add(reference.ObjectID))
                    continue;
                // A node without /T is a widget of its parent field; /FT is inherited (ISO 32000-1 12.7.3.1).
                var partial = names ? dictionary.Elements.GetString("/T") : "";
                var name = parent;
                if (!String.IsNullOrEmpty(partial))
                    name = parent.Length == 0 ? partial : parent + "." + partial;
                // Names are built along the tree from names the file chooses; locks match them in full, so a longer one
                // is not cut but refused (thousands of kids under one huge name would otherwise cost gigabytes).
                if (name.Length > MaxQualifiedName)
                    throw new InvalidOperationException($"A form field's fully qualified name is longer than {MaxQualifiedName} characters.");
                // GetName gives "/" for a missing entry, which would hide the inherited type: a signed field whose /FT is
                // on its parent would not count as signed, and its lock would be lost.
                var type = NameValue(dictionary.Elements["/FT"]) is { Length: > 1 } ownType ? ownType : inheritedType;
                var node = new FieldNode(dictionary, item as PdfReference, name, type, parentID);
                yield return node;
                if (Resolve(dictionary.Elements["/Kids"]) is PdfArray kids)
                {
                    foreach (var kid in Enumerable.Reverse(kids.Elements))
                        pending.Push((kid, name, type, node.Reference?.ObjectID ?? parentID));
                }
            }
        }

        const int MaxStructureNodes = 1_000_000;

        /// <summary>
        /// The catalog, the pages as the reader found them, and the page-tree nodes above them: what they are follows from
        /// where they are, not from a /Type a dictionary gives itself, nor from /Kids on a page.
        /// </summary>
        static HashSet<PdfObjectID> StructureIDs(View view)
        {
            var result = new HashSet<PdfObjectID>();
            if (view.Catalog.Reference != null)
                result.Add(view.Catalog.ObjectID);
            for (int index = 0; index < view.Pages.Count && result.Count < MaxStructureNodes; index++)
            {
                if (view.Pages[index] is not { } page)
                    continue;
                if (page.Reference != null)
                    result.Add(page.ObjectID);
                // The nodes above it, each once, with their /Kids when that is an array object of its own.
                for (var parent = page.Elements["/Parent"] as PdfReference; parent != null && result.Add(parent.ObjectID);)
                {
                    var node = parent.Value as PdfDictionary;
                    if (node?.Elements["/Kids"] is PdfReference kids)
                        result.Add(kids.ObjectID);
                    parent = node?.Elements["/Parent"] as PdfReference;
                }
            }
            return result;
        }

        // The objects of a document the rules tell apart, by object identifier.
        sealed class Snapshot
        {
            // forExemptions: the snapshot before the update, whose objects the exemptions are given to.
            internal Snapshot(View view, bool forExemptions)
            {
                View = view;
                Catalog = view.Catalog.ObjectID;
                Structure = StructureIDs(view);
                Info = (view.Trailer.Elements[PdfTrailer.Keys.Info] as PdfReference)?.ObjectID;
                Metadata = (view.Catalog.Elements[PdfCatalog.Keys.Metadata] as PdfReference)?.ObjectID;
                CollectDss(view.Catalog.Elements["/DSS"]);
                // An object the document also reaches without the DSS (a page's content, a field) is not validation
                // data, whatever the DSS refers to.
                var catalog = Catalog;
                if (DssObjects.Count > 0)
                    DssObjects.ExceptWith(ReachableWithout(view, (dictionary, key) => key == "/DSS" && dictionary.Reference?.ObjectID == catalog));
                var formItem = view.Catalog.Elements[PdfCatalog.Keys.AcroForm];
                Form = (formItem as PdfReference)?.ObjectID;
                FieldArray = ((Resolve(formItem) as PdfDictionary)?.Elements[PdfAcroFormKeys.Fields] as PdfReference)?.ObjectID;

                foreach (var field in Fields(view.Catalog))
                {
                    if (field.Reference != null)
                        Fields[field.Reference.ObjectID] = field;
                    var subtype = NameValue(field.Dictionary.Elements["/Subtype"]);
                    if (subtype == "/Widget")
                        Appearances.UnionWith(AppearanceObjects(field.Dictionary));
                    // A field that is another kind of annotation: the reader takes it off its page's /Annots, but a viewer
                    // still draws it from there, so it and what it draws keep the annotation rule.
                    else if (subtype is { Length: > 1 })
                    {
                        if (field.Reference != null)
                            AnnotationFields.Add(field.Reference.ObjectID);
                        if (field.Dictionary.Elements["/AP"] is { } fieldAppearance)
                            CollectAnnotationDrawn(fieldAppearance, -1);
                    }
                }

                for (int index = 0; index < view.Pages.Count; index++)
                {
                    if (view.Pages[index] is not { } page)
                        continue;
                    if (page.Reference != null)
                        Pages[page.ObjectID] = index;
                    CollectPageObjects(page);
                    var annotationsItem = page.Elements["/Annots"];
                    if (annotationsItem is PdfReference annotationsReference)
                        AnnotationArrays[annotationsReference.ObjectID] = index;
                    if (Resolve(annotationsItem) is not PdfArray annotations)
                        continue;
                    foreach (var item in annotations.Elements)
                    {
                        if (item is not PdfReference annotationReference || annotationReference.Value is not PdfDictionary annotation)
                            continue;
                        var subtype = annotation.Elements.GetName("/Subtype");
                        Annotations[annotationReference.ObjectID] = new AnnotationNode(index, page.Reference?.ObjectID, subtype.TrimStart('/'), subtype == "/Widget");
                        if (subtype != "/Widget" && annotation.Elements["/AP"] is { } appearance)
                            CollectAnnotationDrawn(appearance, index);
                    }
                }

                // What decides how every page shows, outside the pages: which optional content is visible (ISO 32000-1
                // 8.11.4) and the output intents colours are rendered for (14.11.5).
                var shown = new Stack<PdfItem>();
                foreach (var key in new[] { "/OCProperties", "/OutputIntents" })
                {
                    if (view.Catalog.Elements[key] is { } value)
                        shown.Push(value);
                }
                CollectDrawn(shown);
                if (!forExemptions)
                    return;

                // An exemption for a role (a field's or an annotation's appearance, an annotation, the document
                // information or metadata) holds only for an object that the document reaches through that role alone.
                // Reached any other way, it may also be a page tree's /Kids, an annotation's flags or anything else the
                // exemption must not cover, and its change falls under the other rules.
                if (Appearances.Count > 0)
                {
                    Appearances.ExceptWith(ReachableWithout(view,
                        (dictionary, key) => key == "/AP" && AnnotationSubtype(dictionary) == "/Widget"));
                }
                if (AnnotationAppearances.Count > 0)
                {
                    AnnotationAppearancesOnly.UnionWith(AnnotationAppearances.Keys);
                    AnnotationAppearancesOnly.ExceptWith(ReachableWithout(view,
                        (dictionary, key) => key == "/AP" && AnnotationSubtype(dictionary) is { } subtype && subtype != "/Widget"));
                }
                if (AnnotationArrays.Count > 0 || Annotations.Values.Any(annotation => !annotation.IsWidget))
                {
                    // Left out: the pages' /Annots, and the structure tree's references to annotations (an object
                    // reference's /Obj), which show nothing. The structure tree itself is walked: its root may also lie
                    // in /Annots.
                    var otherwise = ReachableWithout(view, (dictionary, key) =>
                        key == "/Annots" && dictionary.Reference is { } reference && Pages.ContainsKey(reference.ObjectID)
                        || key == "/Obj" && NameValue(dictionary.Elements["/Type"]) is null or "/OBJR");
                    AnnotationsReachedOtherwise.UnionWith(Annotations.Keys.Where(otherwise.Contains));
                    AnnotationsReachedOtherwise.UnionWith(AnnotationArrays.Keys.Where(otherwise.Contains));
                }
                var trailer = view.Trailer;
                InfoOnly = Info is { } info && !ReachableWithout(view, (dictionary, key) => key == "/Info" && ReferenceEquals(dictionary, trailer)).Contains(info);
                MetadataOnly = Metadata is { } metadata
                               && !ReachableWithout(view, (dictionary, key) => key == "/Metadata" && dictionary.Reference?.ObjectID == catalog).Contains(metadata);
            }

            // What AnnotationAppearances holds that the document reaches only through annotations' appearances.
            internal HashSet<PdfObjectID> AnnotationAppearancesOnly { get; } = new();
            // Annotations other than widgets, and /Annots arrays, that the document also reaches other than through a
            // page's /Annots.
            internal HashSet<PdfObjectID> AnnotationsReachedOtherwise { get; } = new();
            // Whether the document reaches the information dictionary, or the metadata, only as such.
            internal bool InfoOnly { get; }
            internal bool MetadataOnly { get; }

            // The subtype of an annotation, known by its /Rect and a /Subtype name; null for anything else (a resource map
            // may have entries named /AP and /Subtype).
            static string? AnnotationSubtype(PdfDictionary dictionary)
                => dictionary.Elements.ContainsKey("/Rect") ? NameValue(dictionary.Elements["/Subtype"]) : null;

            // The indirect objects reachable from the trailer when the walk leaves out the entries `skip` names.
            static HashSet<PdfObjectID> ReachableWithout(View view, Func<PdfDictionary, string, bool> skip)
            {
                var result = new HashSet<PdfObjectID>();
                var pending = new Stack<PdfItem>();
                pending.Push(view.Trailer);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    if (current is PdfReference reference)
                    {
                        if (!result.Add(reference.ObjectID) || reference.Value is not { } value)
                            continue;
                        current = value;
                    }
                    if (current is PdfDictionary dictionary)
                    {
                        foreach (var key in dictionary.Elements.Keys)
                        {
                            if (!skip(dictionary, key) && dictionary.Elements[key] is { } child)
                                pending.Push(child);
                        }
                    }
                    else if (current is PdfArray array)
                    {
                        foreach (var child in array.Elements)
                            pending.Push(child);
                    }
                }
                return result;
            }

            internal View View { get; }
            internal PdfObjectID Catalog { get; }
            internal PdfObjectID? Info { get; }
            internal PdfObjectID? Metadata { get; }
            internal PdfObjectID? Form { get; }
            internal PdfObjectID? FieldArray { get; }
            internal Dictionary<PdfObjectID, FieldNode> Fields { get; } = new();
            internal HashSet<PdfObjectID> Appearances { get; } = new();
            // Everything an annotation other than a widget draws, with its page: its appearance dictionary and streams and
            // whatever they reach, followed to the end. Such an object may change only where annotations may (P=3),
            // whatever else it also is: a stream a stamp shares with an editable field's appearance changes the stamp too.
            // Beyond MaxAnnotationObjects the walk stops, and every exemption that P=2 grants needs P=3.
            internal Dictionary<PdfObjectID, int> AnnotationAppearances { get; } = new();
            internal bool AnnotationAppearancesIncomplete { get; private set; }
            // Fields whose /Subtype names an annotation other than a widget.
            internal HashSet<PdfObjectID> AnnotationFields { get; } = new();
            const int MaxAnnotationObjects = 1_000_000;

            void CollectAnnotationDrawn(PdfItem appearance, int page)
            {
                var pending = new Stack<PdfItem>();
                pending.Push(appearance);
                while (pending.Count > 0 && !AnnotationAppearancesIncomplete)
                {
                    var item = pending.Pop();
                    if (item is PdfReference reference)
                    {
                        if (AnnotationAppearances.ContainsKey(reference.ObjectID))
                            continue;
                        AnnotationAppearances[reference.ObjectID] = page;
                        if (AnnotationAppearances.Count > MaxAnnotationObjects)
                        {
                            AnnotationAppearancesIncomplete = true;
                            break;
                        }
                        item = reference.Value;
                    }
                    if (item is PdfDictionary dictionary)
                    {
                        foreach (var value in dictionary.Elements.Values)
                        {
                            if (value != null)
                                pending.Push(value);
                        }
                    }
                    else if (item is PdfArray array)
                    {
                        foreach (var element in array.Elements)
                            pending.Push(element);
                    }
                }
            }
            // Everything a page draws: its content, its resources (its own or inherited) and transparency group, and
            // whatever they reach, through form XObjects, fonts, patterns and soft masks, followed to the end whatever it
            // is: a resource may be called /P, and a page, the page tree or the catalog may serve as resources, so no
            // name and no kind of object stops the walk. An appearance stream among them is also drawn by the page. The
            // catalog's optional content properties and output intents count too: they decide how every page shows.
            // Beyond MaxPageObjects the walk stops, and every appearance counts as drawn by a page.
            internal HashSet<PdfObjectID> PageObjects { get; } = new();
            internal bool PageObjectsIncomplete { get; private set; }
            const int MaxPageObjects = 1_000_000;

            void CollectPageObjects(PdfDictionary page)
            {
                var pending = new Stack<PdfItem>();
                // Every entry of the page but its place in the document and what it does rather than shows: its content,
                // resources and group, and also its boxes, rotation and anything else on it (a box may hold an indirect
                // number that, changed, crops what was signed). Left out: the page tree, annotations, beads, actions and
                // presentation steps, separations of the same page and the document part (both point at pages), and
                // private application data; followed, they reach pages and from there the fields on them.
                foreach (var key in page.Elements.Keys)
                {
                    if (key is not ("/Parent" or "/Annots" or "/B" or "/AA" or "/PresSteps" or "/SeparationInfo" or "/DPart" or "/PieceInfo")
                        && page.Elements[key] is { } value)
                        pending.Push(value);
                }
                // The attributes it inherits (ISO 32000-1 7.7.3.4) when it does not set them: from the nearest node above.
                foreach (var key in new[] { "/Resources", "/MediaBox", "/CropBox", "/Rotate" })
                {
                    if (page.Elements.ContainsKey(key))
                        continue;
                    var seenNodes = new HashSet<PdfDictionary> { page };
                    for (var node = Resolve(page.Elements["/Parent"]) as PdfDictionary; node != null && seenNodes.Add(node) && seenNodes.Count <= 1000;
                         node = Resolve(node.Elements["/Parent"]) as PdfDictionary)
                    {
                        if (node.Elements[key] is { } inherited)
                        {
                            pending.Push(inherited);
                            break;
                        }
                    }
                }
                CollectDrawn(pending);
            }

            // Follows every reference from the given items to the end, adding each object to PageObjects.
            void CollectDrawn(Stack<PdfItem> pending)
            {
                while (pending.Count > 0 && !PageObjectsIncomplete)
                {
                    var item = pending.Pop();
                    if (item is PdfReference reference)
                    {
                        if (!PageObjects.Add(reference.ObjectID))
                            continue;
                        if (PageObjects.Count > MaxPageObjects)
                        {
                            PageObjectsIncomplete = true;
                            break;
                        }
                        item = reference.Value;
                    }
                    if (item is PdfDictionary dictionary)
                    {
                        foreach (var value in dictionary.Elements.Values)
                        {
                            if (value != null)
                                pending.Push(value);
                        }
                    }
                    else if (item is PdfArray array)
                    {
                        foreach (var element in array.Elements)
                            pending.Push(element);
                    }
                }
            }
            internal Dictionary<PdfObjectID, int> Pages { get; } = new();
            internal Dictionary<PdfObjectID, int> AnnotationArrays { get; } = new();
            internal Dictionary<PdfObjectID, AnnotationNode> Annotations { get; } = new();
            internal HashSet<PdfObjectID> DssObjects { get; } = new();

            // The indirect objects of the document security store: the DSS, its arrays and VRI dictionaries, and the
            // streams of certificates, OCSP responses and CRLs.
            void CollectDss(PdfItem? item)
            {
                var pending = new Stack<PdfItem>();
                if (item != null)
                    pending.Push(item);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    if (current is PdfReference reference)
                    {
                        if (!DssObjects.Add(reference.ObjectID) || reference.Value is not { } value)
                            continue;
                        current = value;
                    }
                    if (current is PdfDictionary dictionary)
                    {
                        foreach (var child in dictionary.Elements.Values)
                            pending.Push(child);
                    }
                    else if (current is PdfArray array)
                    {
                        foreach (var child in array.Elements)
                            pending.Push(child);
                    }
                }
            }

            // Objects with rules of their own, at which the objects of a protected field end.
            internal bool IsBoundary(PdfObjectID id)
            {
                if (id == Catalog || id == Form || id == FieldArray || Pages.ContainsKey(id) || AnnotationArrays.ContainsKey(id)
                    || Fields.ContainsKey(id) || Annotations.ContainsKey(id))
                {
                    return true;
                }
                return Structure.Contains(id);
            }

            // The catalog, the nodes of the page tree and the pages.
            internal HashSet<PdfObjectID> Structure { get; }
        }

        // The indirect objects of an annotation's appearance (ISO 32000-1 12.5.5): the /AP dictionary, its /N, /R and
        // /D entries, and the streams of a dictionary of states.
        static IEnumerable<PdfObjectID> AppearanceObjects(PdfDictionary annotation)
        {
            var apItem = annotation.Elements["/AP"];
            if (apItem is PdfReference apReference)
                yield return apReference.ObjectID;
            if (Resolve(apItem) is not PdfDictionary appearances)
                yield break;
            foreach (var key in new[] { "/N", "/R", "/D" })
            {
                var item = appearances.Elements[key];
                if (item is PdfReference reference)
                    yield return reference.ObjectID;
                if (Resolve(item) is PdfDictionary { Stream: null } states)
                {
                    foreach (var state in states.Elements.Values)
                    {
                        if (state is PdfReference stateReference)
                            yield return stateReference.ObjectID;
                    }
                }
            }
        }

        // A document as the rules read it: its objects as the reader parsed them (the signature verifier, which judges what
        // the file says), or as they are now (a save, which writes what the document holds now). Both sides of a check are
        // read the same way.
        sealed class View
        {
            View(PdfDocument document, PdfDictionary trailer, PdfDictionary catalog, List<PdfDictionary?> pages, PdfParsedObjects? parsed)
            {
                Document = document;
                Trailer = trailer;
                Catalog = catalog;
                Pages = pages;
                _parsed = parsed;
            }

            internal static View Typed(PdfDocument document)
            {
                var pages = new List<PdfDictionary?>(document.PageCount);
                for (int index = 0; index < document.PageCount; index++)
                    pages.Add(document.Pages[index]);
                return new(document, document.Trailer, document.Catalog, pages, null);
            }

            // Which objects are the pages, and in what order, is the reader's answer (its walk of the page tree); what they
            // and every other object hold is the file's.
            internal static View Parsed(PdfDocument document)
            {
                var parsed = document.ParsedObjects
                             ?? throw new InvalidOperationException("The document was read without its objects as parsed.");
                if (Resolve(parsed.Trailer.Elements[PdfTrailer.Keys.Root]) is not PdfDictionary catalog)
                    throw new InvalidOperationException("The trailer as parsed names no document catalog.");
                var pages = new List<PdfDictionary?>(document.PageCount);
                for (int index = 0; index < document.PageCount; index++)
                {
                    var page = document.Pages[index];
                    pages.Add(page.Reference != null ? parsed.Get(page.ObjectID) as PdfDictionary : null);
                }
                return new(document, parsed.Trailer, catalog, pages, parsed);
            }

            internal PdfDocument Document { get; }
            internal PdfDictionary Trailer { get; }
            internal PdfDictionary Catalog { get; }
            // A page the reader found that the objects as parsed do not have as a dictionary is null.
            internal List<PdfDictionary?> Pages { get; }

            internal PdfObject? Get(PdfObjectID id) => _parsed != null ? _parsed.Get(id) : Document.Internals.GetObject(id);

            // A stream's data; as parsed, the hash of its data. Compared only with what a view of the same kind gives.
            internal byte[]? StreamData(PdfDictionary dictionary)
                => _parsed != null ? _parsed.StreamHash(dictionary.ObjectID) : dictionary.Stream?.Value;

            readonly PdfParsedObjects? _parsed;
        }

        sealed class FieldNode(PdfDictionary dictionary, PdfReference? reference, string name, string? type, PdfObjectID? parent)
        {
            public PdfDictionary Dictionary { get; } = dictionary;
            public PdfReference? Reference { get; } = reference;
            public string Name { get; } = name;
            public string? Type { get; } = type;
            public PdfObjectID? Parent { get; } = parent;
        }

        sealed class AnnotationNode(int page, PdfObjectID? pageID, string subtype, bool isWidget)
        {
            public int Page { get; } = page;
            public PdfObjectID? PageID { get; } = pageID;
            public string Subtype { get; } = subtype;
            public bool IsWidget { get; } = isWidget;
        }

        // The fields a FieldMDP transform or a /Lock dictionary locks (/Action /All, /Include or /Exclude).
        sealed class FieldLock
        {
            FieldLock(string action, List<string> names)
            {
                _action = action;
                _names = names;
            }

            internal static FieldLock From(PdfDictionary parameters)
            {
                var names = new List<string>();
                if (Resolve(parameters.Elements["/Fields"]) is PdfArray fields)
                {
                    foreach (var item in fields.Elements)
                    {
                        // A name can also be an indirect string object.
                        if (Resolve(item) is PdfString name)
                            names.Add(name.Value);
                        else if (Resolve(item) is PdfStringObject nameObject)
                            names.Add(nameObject.Value);
                    }
                }
                return new FieldLock(parameters.Elements.GetName("/Action"), names);
            }

            // A name also covers the fields below it. An unknown action locks everything, the safe reading.
            internal bool Locks(string fieldName)
            {
                // Without building name + "." for every field: a lock may name a field with a very long name.
                bool listed = _names.Any(name => fieldName == name
                                                 || (fieldName.Length > name.Length && fieldName[name.Length] == '.'
                                                     && fieldName.StartsWith(name, StringComparison.Ordinal)));
                return _action switch
                {
                    "/Include" => listed,
                    "/Exclude" => !listed,
                    _ => true,
                };
            }

            readonly string _action;
            readonly List<string> _names;
        }

        static readonly HashSet<string> FieldKeys = new(StringComparer.Ordinal) { "/V", "/AS", "/AP", "/I" };
        static readonly HashSet<string> WidgetKeys = new(StringComparer.Ordinal) { "/AS", "/AP" };
        static readonly HashSet<string> CatalogKeys = new(StringComparer.Ordinal) { "/AcroForm", "/Version", "/Metadata", "/Extensions", "/DSS" };
        // At P=1 the catalog may only gain or change its document security store and the ESIC extension declaration
        // (EN 319 142-1 5.6, also for a document time-stamp), and the form only new document time-stamp fields.
        static readonly HashSet<string> CatalogKeysAtP1 = new(StringComparer.Ordinal) { "/DSS", "/Extensions" };
        static readonly HashSet<string> FormKeysAtP1 = new(StringComparer.Ordinal) { "/Fields", "/SigFlags" };
        static readonly HashSet<string> FormKeys = new(StringComparer.Ordinal) { "/Fields", "/SigFlags", "/DR", "/NeedAppearances" };
        static readonly HashSet<string> PageKeys = new(StringComparer.Ordinal) { "/Annots" };

        static class PdfAcroFormKeys
        {
            internal const string Fields = "/Fields";
        }

        readonly int _permission;
        readonly bool _certified;
        readonly List<FieldLock> _locks;
    }
}
