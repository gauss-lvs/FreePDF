// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using System.Collections;
using Microsoft.Extensions.Logging;
using PdfSharp.Internal;
using PdfSharp.Logging;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Advanced
{
    /// <summary>
    /// Represents the cross-reference table of a PDF document. 
    /// It contains all indirect objects of a document.
    /// </summary>
    /// <remarks>
    /// New implementation:<br/>
    /// * No deep nesting recursion anymore.<br/>
    /// * Uses a Stack&lt;PdfObject&gt;.<br/>
    /// <br/>
    /// We use Dictionary&lt;PdfReference, object?&gt; instead of Set&lt;PdfReference&gt; because a dictionary
    /// with an unused value is faster than a set.
    /// </remarks>
    sealed class PdfCrossReferenceTable(PdfDocument document) // Must not be derived from PdfObject.
    {
        /// <summary>
        /// Gets or sets a value indicating whether this table is under construction.
        /// It is true while reading a PDF file.
        /// </summary>
        internal bool IsUnderConstruction { get; set; }

        /// <summary>
        /// Gets the current number of references in the table.
        /// </summary>
        public int Count => _objectTable.Count;

        /// <summary>
        /// Adds a cross-reference entry to the table. Used when parsing a trailer.
        /// </summary>
        public void Add(PdfReference iref)
        {
#if DEBUG_
            //if (this is PdfObject { ObjectNumber: 96049 })
            //    _ = typeof(int);
            if (iref.ObjectID.ObjectNumber == 96049)
            {
                _ = typeof(int);
                var number = iref.ObjectNumber;
            }
#endif
            if (iref.ObjectID.IsEmpty)
            {
                // When happens this?
                iref.ObjectID = new(GetNewObjectNumber());
                PdfSharpLogHost.DocumentProcessingLogger.LogWarning("iRef with empty object ID found.");
            }

            // ReSharper disable once CanSimplifyDictionaryLookupWithTryAdd because it would not build with .NET Framework.
            if (_objectTable.ContainsKey(iref.ObjectID))
            {
                var oldIref = _objectTable.First(x => x.Key == iref.ObjectID).Value;

                // We remove the existing one and use the latter reference.
                // Choosing the latter reference may not be the best solution in all cases.
                // On GitHub user packdat provides a PR that orders objects. This code is not yet integrated,
                // because releasing 6.1.0 had a higher priority. We will fix this in a later release.
                // However, using the last added object and logging an error is better than throwing an exception in all cases.
                PdfSharpLogHost.PdfReadingLogger.LogError("Object '{ObjectID}' already exists in xref table’s objects, referring to position {Position}. The latter one referring to position {Position} is used. " +
                                                          $"This should not occur. If you think this is a bug in PDFsharp, please visit {UrlLiterals.LinkToCannotOpenPdfFile} for further information.", oldIref.ObjectID, oldIref.Position, iref.Position);

                _objectTable.Remove(iref.ObjectID);
                // TODO Set old object to dead.
            }
            _objectTable.Add(iref.ObjectID, iref);

            // Always adjust MaxObjectNumber when a new object is added.
            MaxObjectNumber = Math.Max(MaxObjectNumber, iref.ObjectNumber);
        }

        /// <summary>
        /// Adds a PdfObject to the table.
        /// This makes a direct object an indirect one.
        /// </summary>
        public void Add(PdfObject obj)
        {
#if DEBUG
            if (obj.ObjectID.ObjectNumber == 96049)
                _ = typeof(int);
#endif
            if (obj == null)
                throw new ArgumentNullException(nameof(obj));

            if (obj.ParentInfo != null)
                throw new InvalidOperationException(
                    "You cannot convert a PDF object to an indirect object when it was already used as a direct one.");

            // ReSharper disable once NullableWarningSuppressionIsUsed
            if (obj.Owner == null!)
            {
                PdfSharpLogHost.PdfReadingLogger.LogWarning("Object without owner gets owned by the document it was added to.");
                obj.Document = document;
            }
            else
            {
                Debug.Assert(obj.Owner == document);
                if (obj.Owner != document)
                {
                    PdfSharpLogHost.PdfReadingLogger.LogError("Object not owned by the document it was added to.");
                    throw new InvalidOperationException("PDF object does not belong to this document.");
                }
            }

            if (obj.ObjectID.IsEmpty)
            {
                // TODO: Check when this happens.
                // Create new object number and create reference.
                obj.SetObjectID(GetNewObjectNumber(), 0);
#if DEBUG_
                if (obj.ObjectNumber == 5)
                    _ = typeof(int);
#endif
            }

            if (_objectTable.ContainsKey(obj.ObjectID))
            {
                // This must not happen.
                throw new InvalidOperationException("Object already in table.");
            }

            _objectTable.Add(obj.ObjectID, obj.RequiredReference);

            // Always adjust MaxObjectNumber when a new object is added.
            MaxObjectNumber = Math.Max(MaxObjectNumber, obj.ObjectNumber);
        }

        /// <summary>
        /// Adds a PdfObject to the table if it was not already in.
        /// Returns true if it was added, false otherwise.
        /// </summary>
        public bool TryAdd(PdfObject obj)
        {
#if DEBUG
            if (obj.ObjectID.ObjectNumber == 96049)
                _ = typeof(int);
#endif
            if (obj.ObjectID.IsEmpty || !_objectTable.ContainsKey(obj.ObjectID))
            {
                Add(obj);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Removes a PdfObject from the table.
        /// </summary>
        /// <param name="iref"></param>
        public bool Remove(PdfReference iref)
        {
            // Remove the reference by its ID.
            return _objectTable.Remove(iref.ObjectID);
        }

        /// <summary>
        /// Gets a cross-reference entry from an object identifier.
        /// Returns null if no object with the specified ID exists in the object table.
        /// </summary>
        public PdfReference? this[PdfObjectID objectID]
        {
            get
            {
                _objectTable.TryGetValue(objectID, out var iref);
                return iref;
            }
        }

        /// <summary>
        /// Indicates whether the specified object identifier is in the table.
        /// </summary>
        public bool Contains(PdfObjectID objectID) => _objectTable.ContainsKey(objectID);

        /// <summary>
        /// Gets a collection of all values in the table.
        /// </summary>
        public Dictionary<PdfObjectID, PdfReference>.ValueCollection Values => _objectTable.Values;

        /// <summary>
        /// Returns the next free object number.
        /// </summary>
        public int GetNewObjectNumber()
        {
            // New objects are numbered consecutively. If a document is imported, maxObjectNumber is
            // set to the highest object number used in the document.
            return ++MaxObjectNumber;
        }

        /// <summary>
        /// Gets or sets the highest object number used in this document.
        /// </summary>
        internal int MaxObjectNumber { get; set; }

        /// <summary>
        /// Writes the xref section in PDF stream.
        /// </summary>
        internal void WriteObject(PdfWriter writer)
        {
            writer.WriteRaw("xref\n");

            var iRefs = AllReferences;

            int count = iRefs.Length;
            writer.WriteRaw(Invariant($"0 {count + 1}\n"));
            writer.WriteRaw(Invariant($"{0:0000000000} {65535:00000} f \n"));

            for (int idx = 0; idx < count; idx++)
            {
                var iref = iRefs[idx];

                // Acrobat is very pedantic; it must be exactly 20 bytes per line.
                writer.WriteRaw(Invariant($"{iref.Position:0000000000} {iref.GenerationNumber:00000} n \n"));
            }
        }

        /// <summary>
        /// Gets an array of all object identifiers. For debugging purposes only.
        /// </summary>
        internal PdfObjectID[] AllObjectIDs
        {
            get
            {
                ICollection collection = _objectTable.Keys;
                var objectIDs = new PdfObjectID[collection.Count];
                collection.CopyTo(objectIDs, 0);
                return objectIDs;
            }
        }

        /// <summary>
        /// Gets an array of all cross-references in ascending order by their object identifier.
        /// </summary>
        internal PdfReference[] AllReferences
        {
            get
            {
                var collection = _objectTable.Values;
                var list = new List<PdfReference>(collection);
                list.Sort(PdfReference.Comparer);
                var iRefs = new PdfReference[collection.Count];
                list.CopyTo(iRefs, 0);
                return iRefs;
            }
        }

        internal void HandleOrphanedReferences()
        { }

        /// <summary>
        /// Removes all objects that cannot be reached from the trailer.
        /// Returns the number of removed objects.
        /// </summary>
        internal int Compact()
        {
            // IMPROVE: remove PdfBooleanObject, PdfIntegerObject etc.
            int removed = _objectTable.Count;
            PdfReference[] irefs = TransitiveClosure(document.Trailer);

#if DEBUG_ // Turn on again
            // Have any two objects the same ID?
            Dictionary<int, int> ids = [];
            foreach (PdfObjectID objID in _objectTable.Keys)
            {
                ids.Add(objID.ObjectNumber, 0);
            }

            // Have any two irefs the same value?
            //Dictionary<int, int> ids = new Dictionary<int, int>();
            ids.Clear();
            foreach (PdfReference iref in _objectTable.Values)
            {
                ids.Add(iref.ObjectNumber, 0);
            }

            // Are all references different?
            Dictionary<PdfReference, int> refs = new Dictionary<PdfReference, int>();
            foreach (PdfReference iref in irefs)
            {
                refs.Add(iref, 0);
            }

            foreach (PdfReference value in _objectTable.Values)
            {
                if (!refs.ContainsKey(value))
                    _ = typeof(int);
            }

            foreach (PdfReference iref in _objectTable.Values)
            {
                if (iref.Value == null!)
                    _ = typeof(int);
                Debug.Assert(iref.Value != null);
            }

            foreach (PdfReference iref in irefs)
            {
                if (!_objectTable.ContainsKey(iref.ObjectID))
                    _ = typeof(int);
                Debug.Assert(_objectTable.ContainsKey(iref.ObjectID));

                if (iref.Value == null!)
                    _ = typeof(int);
                Debug.Assert(iref.Value != null);
            }
#endif

            MaxObjectNumber = 0;
            _objectTable.Clear();
            foreach (var iref in irefs)
            {
                // This if-statement is needed for corrupt PDF files from the wild.
                // Without the if-statement, an exception will be thrown if the file contains duplicate IDs ("An item with the same key has already been added to the dictionary.").
                // With the if-statement, the first object with the ID will be used and later objects with the same ID will be ignored.
                // ReSharper disable once CanSimplifyDictionaryLookupWithTryAdd because it would not build with .NET Framework.
                if (!_objectTable.ContainsKey(iref.ObjectID))
                {
                    _objectTable.Add(iref.ObjectID, iref);
                    MaxObjectNumber = Math.Max(MaxObjectNumber, iref.ObjectNumber);
                }
            }
            //CheckConsistence();
            removed -= _objectTable.Count;
            return removed;
        }

        /// <summary>
        /// Renumbers the objects starting at 1.
        /// </summary>
        internal void Renumber()
        {
            //CheckConsistence();
            PdfReference[] irefs = AllReferences;
            _objectTable.Clear();
            // Give all objects a new number.
            int count = irefs.Length;
            for (int idx = 0; idx < count; idx++)
            {
                var iref = irefs[idx];
                iref.ObjectID = new PdfObjectID(idx + 1);
                // Rehash with new number.
                _objectTable.Add(iref.ObjectID, iref);

                // Handle special case where a form field also is an annotation: its page's annotations hold a
                // view of it with a reference of its own. We have to renumber that view too.
                if (iref.Value is PdfFormField formField)
                    formField.RenumberAnnotationViews(iref.ObjectID);
            }
            MaxObjectNumber = count;
            //CheckConsistence();
        }

        /// <summary>
        /// Gets the position of the object immediately behind the specified object, or -1,
        /// if no such object exists. I.e. -1 means the object is the last one in the PDF file.
        /// </summary>
        internal SizeType GetPositionOfObjectBehind(PdfObject obj, SizeType position)
        {
#if DEBUG_
            if (obj.Reference == null)
                _ = typeof(int);
#endif
            var closestPosition = SizeType.MaxValue;
            PdfReference? closest = null;
            foreach (var iref in _objectTable.Values)
            {
                var pos = iref.Position;
                if (pos < position)
                    continue;
                if (pos < closestPosition && iref != obj.Reference)
                {
                    closestPosition = pos;
                    closest = iref;
                }
            }
            // Variable closest can be null if our object is the last one in PDF stream.
            return closest?.Position ?? -1;
        }

        /// <summary>
        /// Checks the logical consistence for debugging purposes (useful after reconstruction work).
        /// </summary>
        [Conditional("DEBUG_")]
        public void CheckConsistence()
        {
            Dictionary<PdfReference, object?> ht1 = new();
            foreach (var iref in _objectTable.Values)
            {
                Debug.Assert(!ht1.ContainsKey(iref), "Duplicate iref.");
                Debug.Assert(iref.Value != null);
                ht1.Add(iref, null);
            }

            Dictionary<PdfObjectID, object?> ht2 = new();
            foreach (var iref in _objectTable.Values)
            {
                Debug.Assert(!ht2.ContainsKey(iref.ObjectID), "Duplicate iref.");
                ht2.Add(iref.ObjectID, null);
            }

            ICollection collection = _objectTable.Values;
            int count = collection.Count;
            PdfReference[] irefs = new PdfReference[count];
            collection.CopyTo(irefs, 0);
#if DEBUG
            for (int i = 0; i < count; i++)
                for (int j = 0; j < count; j++)
                    if (i != j)
                    {
                        Debug.Assert(ReferenceEquals(irefs[i].Document, document));
                        Debug.Assert(irefs[i] != irefs[j]);
                        Debug.Assert(!ReferenceEquals(irefs[i], irefs[j]));
                        Debug.Assert(!ReferenceEquals(irefs[i].Value, irefs[j].Value));
                        Debug.Assert(!Equals(irefs[i].ObjectID, irefs[j].Value.ObjectID));
                        Debug.Assert(irefs[i].ObjectNumber != irefs[j].Value.ObjectNumber);
                        Debug.Assert(ReferenceEquals(irefs[i].Document, irefs[j].Document));
                    }
#endif
        }

        /// <summary>
        /// Gets the indirect objects reachable from the specified object, following every entry of every dictionary and
        /// array, in the order the walk finds them. The order matters: ImportClosure and DeepCopyClosure copy objects in
        /// this order, which gives the copies their object numbers, and when a damaged file has two objects with one
        /// object ID (number and generation), Compact keeps the one found first. The walk has no step budget. The walks
        /// that judge a signed file are <see cref="PdfSharp.Pdf.IO.PdfObjectWalker"/>, which counts their steps against
        /// one.
        /// </summary>
        public PdfReference[] TransitiveClosure(PdfObject pdfObject)
        {
            CheckConsistence();
            Dictionary<PdfReference, object?> references = new();
            TransitiveClosureImplementation(references, pdfObject);
            CheckConsistence();

            ICollection collection = references.Keys;
            int count = collection.Count;
            PdfReference[] irefs = new PdfReference[count];
            collection.CopyTo(irefs, 0);

            return irefs;
        }

        /// <summary>
        /// Adds the indirect objects reachable from the specified object to references. The dictionaries and arrays
        /// still to read wait on a stack, so a deeply nested file cannot overflow the call stack.
        /// </summary>
        void TransitiveClosureImplementation(Dictionary<PdfReference, object?> references, PdfObject pdfObject)
        {
            var logger = PdfSharpLogHost.DocumentProcessingLogger;
            // Initialize the stack.
            Stack<PdfObject> stack = [];
            FindReferencedItems(pdfObject);

            // Loop until no more new references are found.
            while (stack.Count > 0)
            {
                var pivot = stack.Pop();
                if (pivot.IsDead)
                    Debugger.Break();
                FindReferencedItems(pivot);
            }
            return;

            // Add all dictionaries and arrays referenced by the specified object
            // that are not already in references to the stack.
            void FindReferencedItems(PdfObject pdfObj)
            {
                // An indirect number, string or name refers to nothing; the closure of one threw
                // NullReferenceException.
                if (PdfContainer.ItemsOf(pdfObj) is not { } items)
                    return;

                foreach (PdfItem item in items)
                {
                    if (item.IsDead)
                        Debugger.Break();

                    if (item is PdfReference iref)
                    {
                        // Case: The item is an indirect object.

                        // Check if the reference belongs to the current document.
                        if (!ReferenceEquals(iref.Document, document))
                        {
                            logger.LogError($"Bad iref: {iref.ObjectID.ToString()}");
                        }

                        Debug.Assert(ReferenceEquals(iref.Document, document) || iref.Document == null,
                            "External object detected!");

                        // Is the reference not yet in the collection of referenced objects?
                        if (references.ContainsKey(iref))
                        {
                            continue;
                        }

                        var newObject = iref.Value;
                        // Handle a rare case here. If an Acro field (interactive field) has only one
                        // child (one entry in /Kids array) that is a widget annotation it can merge
                        // the widget keys with its own keys.
                        // In this case PDFsharp creates a PdfArcoFieldWidget and a PdfWidgetAnnotation
                        // object that share the same elements container. Both have their own 
                        // PdfReference, but only the reference of the PdfArcoFieldWidget is in the
                        // IRefTable, while PdfWidgetAnnotation has a reference not owned by its document.

                        // TODO: Fields with type (/FT) can also be widgets.

                        // It works, because the object IDs are the same for both references.
                        // So one PDF dictionary has two different .NET type. If you came from /Kits in
                        // PdfFormField, it is of type PdfArcoFieldWidget; if you came from /Annots in
                        // PdfPage, it is of type PdfWidgetAnnotation.
                        // The following code ensures that always the PdfReference of the PdfArcoFieldWidget
                        // is taken. This is the only use of the new internal virtual function ActualReference.
                        var newIref = newObject?.ActualReference ?? null;  // TODO newObject can be null here.
                        if (newIref != null && !ReferenceEquals(iref, newIref))
                        {
                            if (references.ContainsKey(newIref))
                                continue;
                            iref = newIref;
                        }

                        // Ignore unreachable objects.
                        if (iref.Document != null)
                        {
                            // ... from trailer hack
                            if (newObject == null!) // Can it be null?
                            {
                                logger.LogInformation("Value of a PdfReference is null.");
                                iref = _objectTable[iref.ObjectID];
                                Debug.Assert(iref.Value != null);
                                newObject = iref.Value;
                            }

                            Debug.Assert(ReferenceEquals(iref.Document, document));
                            if (newObject.ObjectID.ObjectNumber != 0)
                                references.Add(iref, null);

                            if (newObject is PdfDictionary or PdfArray) // TODO PdfContainer
                            {
                                stack.Push(newObject);
                            }
                        }
                        else
                        {
                            // Can we come here?
                            logger.LogWarning("Document has no owner.");
                        }
                    }
                    else
                    {
                        // Case: The item is a direct object.
#if DEBUG
                        // TODO: Now we have PdfContainer.
                        var f1 = item is PdfObject and (PdfDictionary or PdfArray);
                        var f2 = item is PdfContainer;
                        Debug.Assert(f1 == f2);
#endif
                        if (item is PdfObject pdfDictionaryOrArray and (PdfDictionary or PdfArray))
                        {
                            stack.Push(pdfDictionaryOrArray);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Represents the relation between PdfObjectID and PdfReference for a PdfDocument.
        /// </summary>
        readonly Dictionary<PdfObjectID, PdfReference> _objectTable = [];
    }
}
