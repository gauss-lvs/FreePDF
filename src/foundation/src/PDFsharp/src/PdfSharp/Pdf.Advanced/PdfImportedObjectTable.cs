// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

namespace PdfSharp.Pdf.Advanced
{
    /// <summary>
    /// Represents the imported objects of an external document. Used to cache objects that are
    /// already imported when a PdfFormXObject is added to a page.
    /// </summary>
    sealed class PdfImportedObjectTable  // TODO review
    {
        /// <summary>
        /// Initializes a new instance of this class with the document the objects are imported from.
        /// </summary>
        public PdfImportedObjectTable(PdfDocument owner, PdfDocument externalDocument)
        {
            if (externalDocument == null)
                throw new ArgumentNullException(nameof(externalDocument));
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _externalDocumentHandle = externalDocument.Handle;
            _xObjects = new PdfFormXObject[externalDocument.PageCount];
        }

        readonly PdfFormXObject[] _xObjects;

        /// <summary>
        /// Gets the document this table belongs to.
        /// </summary>
        public PdfDocument Owner { get; }

        /// <summary>
        /// Gets the external document, or null if the external document is garbage collected.
        /// </summary>
        public PdfDocument? ExternalDocument => _externalDocumentHandle.IsAlive ? _externalDocumentHandle.Target : null;

        readonly PdfDocument.DocumentHandle _externalDocumentHandle;

        public PdfFormXObject GetXObject(int pageNumber)
        {
            return _xObjects[pageNumber - 1];
        }

        public void SetXObject(int pageNumber, PdfFormXObject xObject)
        {
            _xObjects[pageNumber - 1] = xObject;
        }

        /// <summary>
        /// Indicates whether the specified object is already imported.
        /// </summary>
        public bool Contains(PdfObjectID externalID)
        {
            return _externalIDs.ContainsKey(externalID.ToString());
        }

        /// <summary>
        /// Adds a cloned object to this table.
        /// </summary>
        /// <param name="externalID">The object identifier in the foreign object.</param>
        /// <param name="iref">The cross-reference to the clone of the foreign object, which belongs to
        /// this document. In general, the clone has a different object identifier.</param>
        public void Add(PdfObjectID externalID, PdfReference iref)
        {
            _externalIDs[externalID.ToString()] = iref;
        }

        /// <summary>
        /// Gets the cloned object that corresponds to the specified external identifier.
        /// </summary>
        public PdfReference this[PdfObjectID externalID] => _externalIDs[externalID.ToString()];

        /// <summary>
        /// Saves the table's entries, for an import that restores them if it fails.
        /// </summary>
        internal Dictionary<string, PdfReference> CreateSnapshot() => new(_externalIDs);

        /// <summary>
        /// Restores the entries saved by <see cref="CreateSnapshot"/>.
        /// </summary>
        internal void RestoreSnapshot(Dictionary<string, PdfReference> snapshot)
        {
            _externalIDs.Clear();
            foreach (var entry in snapshot)
                _externalIDs.Add(entry.Key, entry.Value);
        }

        /// <summary>
        /// Maps external object identifiers to cross-reference entries of the importing document
        /// {PdfObjectID -> PdfReference}.
        /// </summary>
        /// <summary>
        /// FreePDF: a table for copying the annotations of the pages that an import has just added, for that import
        /// alone. It maps the objects of this table whose copies are in <paramref name="keep"/> (the pages of the import,
        /// their resources and content) and the shared resources, which lead to no page. It leaves out the
        /// annotations, actions and fields that an earlier import of the same document copied: they lead to the pages
        /// of that import.
        /// </summary>
        internal PdfImportedObjectTable ForAnnotations(HashSet<PdfReference> keep)
        {
            var table = new PdfImportedObjectTable(Owner, ExternalDocument ?? throw new InvalidOperationException("The imported document was closed."));
            foreach (var entry in _externalIDs)
            {
                if (keep.Contains(entry.Value) || PdfPageImporter.IsSharedResource(entry.Value.Value))
                    table._externalIDs.Add(entry.Key, entry.Value);
            }
            return table;
        }

        /// <summary>
        /// FreePDF: takes over the shared resources that a table made by <see cref="ForAnnotations"/> copied, so that a
        /// later import shares them too.
        /// </summary>
        internal void AddSharedResources(PdfImportedObjectTable annotations)
        {
            foreach (var entry in annotations._externalIDs)
            {
                if (!_externalIDs.ContainsKey(entry.Key) && PdfPageImporter.IsSharedResource(entry.Value.Value))
                    _externalIDs.Add(entry.Key, entry.Value);
            }
        }

        readonly Dictionary<string, PdfReference> _externalIDs = [];
    }
}
