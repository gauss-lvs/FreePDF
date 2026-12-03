// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using System.Collections;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.Advanced;

// v7.0.0 TODO review 

namespace PdfSharp.Pdf.Annotations
{
    /// <summary>
    /// Represents the annotations array of a page.
    /// </summary>
    public sealed class PdfAnnotations : PdfArray
    {
        // Reference 2.0: /Annots key in table 31 — Entries in a page object / Page 105

        internal PdfAnnotations(PdfDocument document)
            : base(document)
        { }

        internal PdfAnnotations(PdfArray array)
            : base(array)
        { }

        /// <summary>
        /// Adds the specified annotation.
        /// </summary>
        /// <param name="annotation">The annotation.</param>
        public void Add(PdfAnnotation annotation)
        {
            annotation.Document = Owner;
            annotation.Page = Page;
            Elements.Add(annotation.RequiredReference);
        }

        /// <summary>
        /// Removes an annotation from the document.
        /// </summary>
        public void Remove(PdfAnnotation annotation)
        {
            if (annotation.Owner != Owner)
                throw new InvalidOperationException("The annotation does not belong to this document.");

            Elements.Remove(annotation.RequiredReference);
        }

        /// <summary>
        /// Removes all the annotations from the current page.
        /// </summary>
        public void Clear()
        {
            for (int idx = Count - 1; idx >= 0; idx--)
                //Page.Annotations.Remove(Page.Annotations[idx]); // ???
                Elements.RemoveAt(idx);
        }

        /// <summary>
        /// Gets the number of annotations in this collection.
        /// </summary>
        public int Count => Elements.Count;

        /// <summary>
        /// Gets the <see cref="PdfSharp.Pdf.Annotations.PdfAnnotation"/> at the specified index.
        /// </summary>
        public PdfAnnotation this[int index]
        {
            get
            {
                PdfReference? iref;
                PdfDictionary dict;
                var item = Elements[index];
                if ((iref = item as PdfReference) != null)
                {
                    Debug.Assert(iref.Value is PdfDictionary, "Reference to dictionary expected.");
                    dict = (PdfDictionary)iref.Value;
                }
                else
                {
                    Debug.Assert(item is PdfDictionary, "Dictionary expected.");
                    dict = (PdfDictionary)item;
                }
                var annotation = dict as PdfAnnotation;
                if (annotation == null)
                {
                    //annotation = new PdfGenericAnnotation(dict);
                    annotation = PdfAnnotation.CreateAnnotation(dict, Page);
                    if (iref == null)
                        Elements[index] = annotation;
                }
                return annotation;
            }
        }

        /// <summary>
        /// Gets the page the annotations belongs to.
        /// </summary>
        internal PdfPage Page
        {
            get => _page ?? NRT.ThrowOnNull<PdfPage>();
            set => _page = value;
        }
        PdfPage? _page;

        internal void DeriveInstances()
        {
            int count = Elements.Count;
            for (int idx = 0; idx < count; idx++)
            {
                var dict = Elements.GetRequiredDictionary(idx);
                if (dict is PdfAnnotation)
                    continue;
                dict = PdfAnnotation.CreateAnnotation(dict, _page);
                Elements[idx] = dict;
            }
        }

        /// <summary>
        /// Fixes the /P element in imported annotation.
        /// </summary>
        internal static void FixImportedAnnotation(PdfPage page)
        {
            var annotations = page.Elements.GetArray(PdfPage.Keys.Annots);
            if (annotations != null)
            {
                int count = annotations.Elements.Count;
                for (int idx = 0; idx < count; idx++)
                {
                    var annot = annotations.Elements.GetDictionary(idx);
                    if (annot != null && annot.Elements.ContainsKey(PdfAnnotation.Keys.P))
                        annot.Elements[PdfAnnotation.Keys.P] = page;
                }
            }
            // DELETE
            //var annots = page.Elements.GetArray(PdfPage.Keys.Annots);
            //if (annots != null)
            //{
            //    int count = annots.Elements.Count;
            //    for (int idx = 0; idx < count; idx++)
            //    {
            //        var annot = annots.Elements.GetDictionary(idx);
            //        if (annot != null && annot.Elements.ContainsKey("/P"))
            //            annot.Elements["/P"] = page.RequiredReference;
            //    }
            //}
        }

        /// <summary>
        /// Returns an enumerator that iterates through a collection.
        /// </summary>
        public override IEnumerator<PdfItem> GetEnumerator()
            => new AnnotationsIterator(this);

        class AnnotationsIterator(PdfAnnotations annotations) : IEnumerator<PdfItem /*PdfAnnotation*/>
        {
            public PdfItem/*PdfAnnotation*/ Current => annotations[_index];

            object IEnumerator.Current => Current;

            public bool MoveNext() => ++_index < annotations.Count;

            public void Reset() => _index = -1;

            public void Dispose()
            { }

            int _index = -1;
        }

        internal static class AnnotationPreparer
        {
            public static void PrepareDocument(PdfDocument doc)
            {
                CreateAnnotationObjects(doc);
            }

            static void CreateAnnotationObjects(PdfDocument doc)
                => PreparePages(doc.Catalog.Pages);

            /// <summary>
            /// Types the annotations of pages: after reading, and for pages added to a document later
            /// (PdfDocument.AppendPages).
            /// </summary>
            public static void PreparePages(IEnumerable<PdfPage> pages)
            {
                var list = pages.ToList();
                // The arrays of their own that more than one of these pages lists as its /Annots.
                var seen = new HashSet<PdfObjectID>();
                var shared = new HashSet<PdfObjectID>();
                foreach (var page in list)
                {
                    if (page.Elements.GetArray(PdfPage.Keys.Annots) is { IsIndirect: true } annots && !seen.Add(annots.ObjectID))
                        shared.Add(annots.ObjectID);
                }
                foreach (var page in list)
                    PreparePage(page, shared);
            }

            static void PreparePage(PdfPage page, HashSet<PdfObjectID> sharedArrays)
            {
                var annots = page.Elements.GetArray(PdfPage.Keys.Annots);
                if (annots == null)
                    return;

                // An array of its own that holds numbers, names or strings may have another role as well, for example
                // the page's /MediaBox: dropping them from the array itself would change that role too, and saving
                // would write it so. The page gets a new array with only the annotations; the file's array stays. An
                // array that several pages list is cleaned up in place, as before: a copy for each page would cost
                // pages x entries.
                if (annots.IsIndirect && !sharedArrays.Contains(annots.ObjectID) && HoldsOtherValues(annots))
                {
                    var own = new PdfArray(page.Owner);
                    foreach (var item in annots.Elements)
                    {
                        if (Resolve(item) is PdfDictionary)
                            own.Elements.Add(Copy(item, page.Owner));
                    }
                    page.Elements[PdfPage.Keys.Annots] = own;
                    annots = own;
                }

                for (int idx = 0; idx < annots.Elements.Count; idx++)
                {
                    var annot = annots.Elements.GetDictionary(idx);

                    // Entries that are not dictionaries (null, numbers, strings, missing objects) cannot be
                    // annotations. Drop them, so that the page's Annotations hold only annotations.
                    if (annot == null)
                    {
                        annots.Elements.RemoveAt(idx--);
                        continue;
                    }

                    // Typed dictionaries were already created elsewhere, for example widget annotations
                    // together with their form fields.
                    if (annot.GetType() != typeof(PdfDictionary))
                        continue;

                    var annotation = PdfAnnotation.CreateAnnotation(annot);

                    // An indirect annotation's reference now points at the typed object. A direct one lives in
                    // the array slot, which would otherwise keep the dictionary the transformation retired.
                    if (!annot.IsIndirect)
                        annots.Elements[idx] = annotation;
                }
            }

            // Entries other than annotations and null (a deleted annotation, a missing object).
            static bool HoldsOtherValues(PdfArray array)
                => array.Elements.Any(item => Resolve(item) is not (null or PdfNull or PdfNullObject or PdfDictionary));

            static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

            // A direct dictionary or array belongs to one container, so it is copied; references and other values are
            // shared.
            static PdfItem Copy(PdfItem item, PdfDocument document)
            {
                switch (item)
                {
                    case PdfDictionary { Reference: null } dictionary:
                        var dictionaryCopy = new PdfDictionary(document);
                        foreach (var key in dictionary.Elements.Keys)
                        {
                            if (dictionary.Elements[key] is { } value)
                                dictionaryCopy.Elements[key] = Copy(value, document);
                        }
                        return dictionaryCopy;
                    case PdfArray { Reference: null } array:
                        var arrayCopy = new PdfArray(document);
                        foreach (var element in array.Elements)
                            arrayCopy.Elements.Add(Copy(element, document));
                        return arrayCopy;
                    default:
                        return item;
                }
            }
        }
    }
}
