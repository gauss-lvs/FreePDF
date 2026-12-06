// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Pdf.Advanced;

namespace PdfSharp.Pdf.IO
{
    sealed partial class PdfModificationPermissions
    {
        // The objects of a document the rules tell apart, by object identifier.
        sealed class Snapshot
        {
            // forExemptions: the snapshot before the update, whose objects the exemptions are given to.
            internal Snapshot(View view, PdfObjectWalker walker, bool forExemptions)
            {
                View = view;
                _walker = walker;
                Catalog = view.Catalog.ObjectID;
                Structure = StructureIDs(view, walker);
                Info = (view.Trailer.Elements[PdfTrailer.Keys.Info] as PdfReference)?.ObjectID;
                Metadata = (view.Catalog.Elements[PdfCatalog.Keys.Metadata] as PdfReference)?.ObjectID;
                // The indirect objects of the document security store: the DSS, its arrays and VRI dictionaries, and the
                // streams of certificates, OCSP responses and CRLs.
                walker.Walk([view.Catalog.Elements["/DSS"]], reference => DssObjects.Add(reference.ObjectID));
                // An object the document also reaches without the DSS (a page's content, a field) is not validation
                // data, whatever the DSS refers to.
                var catalog = Catalog;
                if (DssObjects.Count > 0)
                    DssObjects.ExceptWith(ReachableWithout((dictionary, key) => key == "/DSS" && dictionary.Reference?.ObjectID == catalog));
                var formItem = view.Catalog.Elements[PdfCatalog.Keys.AcroForm];
                Form = (formItem as PdfReference)?.ObjectID;
                FieldArray = ((Resolve(formItem) as PdfDictionary)?.Elements[PdfAcroFormKeys.Fields] as PdfReference)?.ObjectID;

                foreach (var field in Fields(view.Catalog, walker))
                {
                    if (field.Reference != null)
                        Fields[field.Reference.ObjectID] = field;
                    var subtype = NameValue(field.Dictionary.Elements["/Subtype"]);
                    if (subtype == "/Widget")
                        CollectAppearanceObjects(field.Dictionary);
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
                    walker.Step();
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
                        walker.Step();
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
                CollectDrawn([view.Catalog.Elements["/OCProperties"], view.Catalog.Elements["/OutputIntents"]]);
                if (!forExemptions)
                    return;

                // An exemption for a role (a field's or an annotation's appearance, an annotation, the document
                // information or metadata) holds only for an object that the document reaches through that role alone.
                // Reached any other way, it may also be a page tree's /Kids, an annotation's flags or anything else the
                // exemption must not cover, and its change falls under the other rules.
                if (Appearances.Count > 0)
                {
                    Appearances.ExceptWith(ReachableWithout((dictionary, key) => key == "/AP" && AnnotationSubtype(dictionary) == "/Widget"));
                }
                if (AnnotationAppearances.Count > 0)
                {
                    AnnotationAppearancesOnly.UnionWith(AnnotationAppearances.Keys);
                    AnnotationAppearancesOnly.ExceptWith(ReachableWithout(
                        (dictionary, key) => key == "/AP" && AnnotationSubtype(dictionary) is { } subtype && subtype != "/Widget"));
                }
                if (AnnotationArrays.Count > 0 || Annotations.Values.Any(annotation => !annotation.IsWidget))
                {
                    // Left out: the pages' /Annots, and the structure tree's references to annotations (an object
                    // reference's /Obj), which show nothing. The structure tree itself is walked: its root may also lie
                    // in /Annots.
                    var otherwise = ReachableWithout((dictionary, key) =>
                        key == "/Annots" && dictionary.Reference is { } reference && Pages.ContainsKey(reference.ObjectID)
                        || key == "/Obj" && NameValue(dictionary.Elements["/Type"]) is null or "/OBJR");
                    AnnotationsReachedOtherwise.UnionWith(Annotations.Keys.Where(otherwise.Contains));
                    AnnotationsReachedOtherwise.UnionWith(AnnotationArrays.Keys.Where(otherwise.Contains));
                }
                var trailer = view.Trailer;
                InfoOnly = Info is { } info && !ReachableWithout((dictionary, key) => key == "/Info" && ReferenceEquals(dictionary, trailer)).Contains(info);
                MetadataOnly = Metadata is { } metadata
                               && !ReachableWithout((dictionary, key) => key == "/Metadata" && dictionary.Reference?.ObjectID == catalog).Contains(metadata);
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
            HashSet<PdfObjectID> ReachableWithout(Func<PdfDictionary, string, bool> skip)
            {
                var result = new HashSet<PdfObjectID>();
                _walker.Walk([View.Trailer], reference => result.Add(reference.ObjectID), skip);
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

            // The indirect objects of a widget's appearance (ISO 32000-1 12.5.5): the /AP dictionary, its /N, /R and /D
            // entries, and the streams of a dictionary of states. Widgets may share an /AP dictionary or a dictionary of
            // states; each is listed once in each role (one object may be one widget's /AP and another's states).
            void CollectAppearanceObjects(PdfDictionary annotation)
            {
                var apItem = annotation.Elements["/AP"];
                if (apItem is PdfReference apReference)
                {
                    Appearances.Add(apReference.ObjectID);
                    if (!_appearanceDictionaries.Add(apReference.ObjectID))
                        return;
                }
                if (Resolve(apItem) is not PdfDictionary appearances)
                    return;
                foreach (var key in new[] { "/N", "/R", "/D" })
                {
                    var item = appearances.Elements[key];
                    if (item is PdfReference reference)
                    {
                        Appearances.Add(reference.ObjectID);
                        if (!_stateDictionaries.Add(reference.ObjectID))
                            continue;
                    }
                    if (Resolve(item) is not PdfDictionary { Stream: null } states)
                        continue;
                    foreach (var state in states.Elements.Keys)
                    {
                        _walker.Step();
                        if (states.Elements[state] is PdfReference stateReference)
                            Appearances.Add(stateReference.ObjectID);
                    }
                }
            }
            // Everything an annotation other than a widget draws, with its page: its appearance dictionary and streams and
            // whatever they reach, followed to the end. Such an object may change only where annotations may (P=3),
            // whatever else it also is: a stream a stamp shares with an editable field's appearance changes the stamp too.
            internal Dictionary<PdfObjectID, int> AnnotationAppearances { get; } = new();
            // Fields whose /Subtype names an annotation other than a widget.
            internal HashSet<PdfObjectID> AnnotationFields { get; } = new();
            void CollectAnnotationDrawn(PdfItem appearance, int page)
                => _walker.Walk([appearance], reference => AnnotationAppearances.TryAdd(reference.ObjectID, page));

            // Everything a page draws: its content, its resources (its own or inherited) and transparency group, and
            // whatever they reach, through form XObjects, fonts, patterns and soft masks, followed to the end whatever it
            // is: a resource may be called /P, and a page, the page tree or the catalog may serve as resources, so no
            // name and no kind of object stops the walk. An appearance stream among them is also drawn by the page. The
            // catalog's optional content properties and output intents count too: they decide how every page shows.
            internal HashSet<PdfObjectID> PageObjects { get; } = new();

            void CollectPageObjects(PdfDictionary page)
            {
                var drawn = new List<PdfItem?>();
                // Every entry of the page but its place in the document and what it does rather than shows: its content,
                // resources and group, and also its boxes, rotation and anything else on it (a box may hold an indirect
                // number that, changed, crops what was signed). Left out: the page tree, annotations, beads, actions and
                // presentation steps, separations of the same page and the document part (both point at pages), and
                // private application data; followed, they reach pages and from there the fields on them.
                foreach (var key in page.Elements.Keys)
                {
                    if (key is not ("/Parent" or "/Annots" or "/B" or "/AA" or "/PresSteps" or "/SeparationInfo" or "/DPart" or "/PieceInfo"))
                        drawn.Add(page.Elements[key]);
                }
                // The attributes it inherits (ISO 32000-1 7.7.3.4) when it does not set them: from the nearest node above.
                foreach (var key in new[] { "/Resources", "/MediaBox", "/CropBox", "/Rotate" })
                {
                    if (page.Elements.ContainsKey(key))
                        continue;
                    var seenNodes = new HashSet<PdfDictionary> { page };
                    for (var node = Resolve(page.Elements["/Parent"]) as PdfDictionary; node != null && seenNodes.Add(node);
                         node = Resolve(node.Elements["/Parent"]) as PdfDictionary)
                    {
                        _walker.Step();
                        if (node.Elements[key] is { } inherited)
                        {
                            // A direct value that other pages inherit too was walked for the first of them: what it reaches
                            // is in PageObjects already.
                            if (inherited is PdfReference || _inheritedWalked.Add(inherited))
                                drawn.Add(inherited);
                            break;
                        }
                    }
                }
                CollectDrawn(drawn);
            }

            // Follows every reference from the given items to the end, adding each object to PageObjects.
            void CollectDrawn(IEnumerable<PdfItem?> items) => _walker.Walk(items, reference => PageObjects.Add(reference.ObjectID));

            internal Dictionary<PdfObjectID, int> Pages { get; } = new();
            internal Dictionary<PdfObjectID, int> AnnotationArrays { get; } = new();
            internal Dictionary<PdfObjectID, AnnotationNode> Annotations { get; } = new();
            internal HashSet<PdfObjectID> DssObjects { get; } = new();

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

            readonly PdfObjectWalker _walker;
            // Direct values of page-tree nodes that pages inherit, by identity.
            readonly HashSet<PdfItem> _inheritedWalked = new();
            // The appearance dictionaries, and the entries of them (dictionaries of states or streams), listed so far.
            readonly HashSet<PdfObjectID> _appearanceDictionaries = new();
            readonly HashSet<PdfObjectID> _stateDictionaries = new();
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
    }
}
