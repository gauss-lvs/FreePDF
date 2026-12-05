// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using System.Security.Cryptography;
using System.Text;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Internal;

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// Saves a document opened with <see cref="PdfDocumentOpenMode.Append"/> as an incremental update
    /// (ISO 32000-1, 7.5.6): the original bytes unchanged, then the new and changed objects, a cross-reference
    /// section for them, and a trailer that points back to the newest original one.
    /// </summary>
    sealed class PdfIncrementalUpdate
    {
        internal PdfIncrementalUpdate(byte[] original, long startXRef, bool crossReferenceStream, int size, int headerVersion)
        {
            _original = original;
            _startXRef = startXRef;
            _crossReferenceStream = crossReferenceStream;
            _size = size;
            _headerVersion = headerVersion;
        }

        /// <summary>
        /// Records how each object of the file that is reachable from the trailer would be written now. Saving
        /// writes the objects whose output differs, so changes made by the open-time preparation itself are not
        /// written unless something else changes the object.
        /// </summary>
        internal void RecordOriginalObjects(PdfDocument document, HashSet<PdfObjectID> fileObjects)
        {
            _highestFileObjectNumber = fileObjects.Count == 0 ? 0 : fileObjects.Max(id => id.ObjectNumber);
            foreach (var iref in document.IrefTable.TransitiveClosure(document.Trailer))
            {
                if (iref.Value is { } value && fileObjects.Contains(iref.ObjectID))
                    _hashes[iref.ObjectID] = TryHash(document, value);
            }
            // Some files write the document information directly into the trailer.
            if (document.Trailer.Elements[PdfTrailer.Keys.Info] is PdfDictionary directInfo)
                _directInfoHash = TryHash(document, directInfo);
            _originalModificationDate = InformationDictionary(document)?.Elements[PdfDocumentInformation.Keys.ModDate]?.ToString();
            _originalInfo = document.Trailer.Elements[PdfTrailer.Keys.Info];
            // The encryption dictionary, whether the trailer refers to it or holds it directly.
            if (EncryptionDictionary(document) is { } encryption)
                _encryptionHash = TryHash(document, encryption);
            _versionAtOpen = document.Version;
        }

        /// <summary>
        /// Gets or sets the changes the document's signatures permit; null if they restrict nothing.
        /// </summary>
        internal PdfModificationPermissions? Permissions { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the file is encrypted. Its update is then encrypted the same way.
        /// </summary>
        internal bool Encrypted { get; set; }

        /// <summary>
        /// Gets or sets the password the file was opened with, to read the original again for the permission check.
        /// </summary>
        internal string? Password { get; set; }

        /// <summary>
        /// Gets the inheritable attributes (ISO 32000-1 Table 30) each page of the tree has itself. Call before the
        /// page tree is prepared, which copies the values a page inherits onto it.
        /// </summary>
        internal static Dictionary<PdfObjectID, HashSet<string>> OwnPageAttributes(PdfDictionary pageTreeRoot)
        {
            var result = new Dictionary<PdfObjectID, HashSet<string>>();
            // A loop in the tree passes through a reference, so indirect nodes are enough to stop it.
            var visited = new HashSet<PdfObjectID>();
            var pending = new Stack<PdfDictionary>();
            pending.Push(pageTreeRoot);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node.Reference != null && !visited.Add(node.ObjectID))
                    continue;
                if (Resolve(node.Elements[PdfPages.Keys.Kids]) is PdfArray kids)
                {
                    foreach (var kid in kids.Elements)
                    {
                        if (Resolve(kid) is PdfDictionary child)
                            pending.Push(child);
                    }
                }
                else if (node.Reference != null)
                {
                    result[node.ObjectID] = new HashSet<string>(InheritablePageAttributes.Where(node.Elements.ContainsKey), StringComparer.Ordinal);
                }
            }
            return result;
        }

        /// <summary>
        /// Records the values that opening put onto each page of the file without the page having them: those
        /// copied from the page tree, and the US Letter media box a page without any gets. A value that cannot be
        /// written is not recorded, so it is written as before.
        /// </summary>
        internal void RecordInheritedPageValues(PdfDocument document, Dictionary<PdfObjectID, HashSet<string>> ownAttributes)
        {
            foreach (var pair in ownAttributes)
            {
                if (document.IrefTable[pair.Key]?.Value is not PdfDictionary page)
                    continue;
                foreach (var key in InheritablePageAttributes)
                {
                    if (pair.Value.Contains(key) || page.Elements[key] is not { } item || TryHashItem(document, item) is not { } hash)
                        continue;
                    if (!_inheritedPageValues.TryGetValue(pair.Key, out var values))
                        _inheritedPageValues[pair.Key] = values = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                    values[key] = hash;
                }
            }
        }

        /// <summary>
        /// Gets a value indicating whether the encryption dictionary changed since the file was opened, for example
        /// through new permissions or another encryption. Writing it would make the original part unreadable.
        /// </summary>
        internal bool EncryptionChanged(PdfDocument document)
        {
            if (!Encrypted)
                return false;
            if (EncryptionDictionary(document) is not { } encryption || TryHash(document, encryption) is not { } now)
                return true;
            return _encryptionHash == null || !Same(_encryptionHash, now);
        }

        // An ISO/TS 32004 message authentication code: /AuthCode in the trailer or /KDFSalt in the encryption.
        bool HasAuthenticationCode(PdfDocument document)
            => Encrypted && (document.Trailer.Elements.ContainsKey("/AuthCode")
                             || EncryptionDictionary(document)?.Elements.ContainsKey("/KDFSalt") == true);

        static PdfDictionary? EncryptionDictionary(PdfDocument document)
        {
            var item = document.Trailer.Elements[PdfTrailer.Keys.Encrypt];
            if (item is PdfReference reference)
                return reference.Value as PdfDictionary;
            return item as PdfDictionary;
        }

        /// <summary>
        /// Gets a value indicating whether the object comes from the file and was reachable when it was opened.
        /// </summary>
        internal bool IsFileObject(PdfObjectID objectID) => _hashes.ContainsKey(objectID);

        /// <summary>
        /// Gets the length of the original file, which an update starts with.
        /// </summary>
        internal int OriginalLength => _original.Length;

        /// <summary>
        /// Gets a value indicating whether the update leaves the document information as the file has it: the
        /// signatures permit no changes but validation data (P=1) and the application did not change it. Valid after
        /// <see cref="RecordDocumentInformationChange"/>.
        /// </summary>
        internal bool KeepsDocumentInformation => Permissions is { PermitsOnlyValidationData: true } && !_documentInformationChanged;

        /// <summary>
        /// Records whether the document information was changed since the file was opened. Call before
        /// PrepareForSave, which puts the producer into it.
        /// </summary>
        internal void RecordDocumentInformationChange(PdfDocument document)
        {
            _documentInformationChanged = false;
            var item = document.Trailer.Elements[PdfTrailer.Keys.Info];
            if (item is PdfDictionary directInfo)
            {
                var now = TryHash(document, directInfo);
                _documentInformationChanged = _directInfoHash == null || now == null || !Same(_directInfoHash, now);
                return;
            }
            if (item is not PdfReference { Value: { } info } reference)
                return;
            if (_hashes.TryGetValue(reference.ObjectID, out var before))
            {
                var now = TryHash(document, info);
                _documentInformationChanged = now != null && (before == null || !Same(before, now));
            }
            else if (info is PdfDictionary dictionary)
            {
                // Created since the file was opened. Reading document.Info creates one with only the default producer.
                _documentInformationChanged = dictionary.Elements.KeyNames.Any(key => key.Value != PdfDocumentInformation.Keys.Producer)
                    || dictionary.Elements.GetString(PdfDocumentInformation.Keys.Producer) != document.DefaultProducer;
            }
        }

        /// <summary>
        /// Writes the original bytes and the update. Call after PrepareForSave.
        /// </summary>
        internal void Write(PdfDocument document, PdfWriter writer)
        {
            // The header cannot change in an update. The catalog's /Version raises the version instead, when the
            // changes since the file was opened need a higher one (reading AES-256 encryption, for example, already
            // makes the document 2.0 without the file needing a new /Version).
            int version = document.Version;
            if (version > _headerVersion && version > _versionAtOpen)
            {
                var name = Invariant($"/{version / 10}.{version % 10}");
                if (String.CompareOrdinal(document.Catalog.Elements.GetName(PdfCatalog.Keys.Version), name) < 0)
                    document.Catalog.Elements.SetName(PdfCatalog.Keys.Version, name);
            }

            // Reading document.Info creates the dictionary when the file has none; such an update keeps the trailer's
            // /Info as the file had it.
            if (KeepsDocumentInformation)
            {
                if (_originalInfo == null)
                    document.Trailer.Elements.Remove(PdfTrailer.Keys.Info);
                else if (_originalInfo is PdfReference original
                         && (document.Trailer.Elements[PdfTrailer.Keys.Info] as PdfReference)?.ObjectID != original.ObjectID)
                    document.Trailer.Elements[PdfTrailer.Keys.Info] = original;
            }

            var reachable = document.IrefTable.TransitiveClosure(document.Trailer);
            Array.Sort(reachable, PdfReference.Comparer);
            var written = new List<PdfReference>();
            foreach (var iref in reachable)
            {
                if (iref.Value is not { } value)
                    continue;
                if (!_hashes.TryGetValue(iref.ObjectID, out var before))
                {
                    written.Add(iref); // New since the file was opened.
                    continue;
                }
                if (before == null)
                {
                    // It could not be written when the file was opened either. It is kept as it is in the file
                    // unless it can be written now.
                    if (TryHash(document, value) != null)
                        written.Add(iref);
                    continue;
                }
                // An object that could be written at open and cannot now throws, as a full save would.
                if (!Same(before, Hash(document, value)))
                    written.Add(iref);
            }

            // When nothing changed but what PrepareForSave puts into the document information (the producer), the
            // file is saved as it was. Otherwise the update also gets a new modification date, unless the
            // application set one.
            var stream = writer.Stream;
            var info = document.Trailer.Elements[PdfTrailer.Keys.Info] as PdfReference;
            if (!_documentInformationChanged && written.All(iref => info != null && iref.ObjectID == info.ObjectID))
            {
                stream.Write(_original, 0, _original.Length);
                return;
            }
            // FreePDF: where the signatures permit no changes but validation data (P=1), the document information keeps
            // its modification date and producer (PrepareForSave leaves it alone then) unless the application changed
            // it, which the permission check refuses.
            if (!KeepsDocumentInformation)
            {
                if (InformationDictionary(document)?.Elements[PdfDocumentInformation.Keys.ModDate]?.ToString() == _originalModificationDate)
                    document.Info.ModificationDate = DateTimeOffset.Now;
                if (info != null && written.All(iref => iref.ObjectID != info.ObjectID))
                {
                    written.Add(info);
                    written.Sort(PdfReference.Comparer);
                }
            }

            // The encryption dictionary of an encrypted file stays as it is: the update is encrypted with it.
            var handler = writer.EffectiveSecurityHandler;
            if (handler != null && (written.Any(iref => ReferenceEquals(iref.Value, handler)) || EncryptionChanged(document)))
                throw new NotSupportedException("The encryption of a document opened with PdfDocumentOpenMode.Append cannot be changed.");

            // An ISO/TS 32004 message authentication code covers the whole file and is made from the file key; an
            // update cannot extend it, and validators would then report the file as tampered with.
            if (HasAuthenticationCode(document))
            {
                throw new NotSupportedException("This encrypted document carries an integrity code (PDF MAC, ISO/TS 32004) that an " +
                    "incremental update cannot extend. Open it with PdfDocumentOpenMode.Modify to save it as a new file.");
            }

            // FreePDF: object numbers stop at 8,388,607 (ISO 32000-1 Annex C). A file that declares numbers up to there
            // has none left for the update's new objects, or for its cross-reference stream, which is an object of its
            // own. The update was written with larger numbers and a /Size that the next update refused.
            long needed = HighestObjectNumber(written) + (_crossReferenceStream ? 1 : 0);
            if (needed > PdfObjectID.MaxObjectNumber)
            {
                throw new NotSupportedException(Invariant($"This update needs object number {needed}, and the largest a PDF file can have is ") +
                    Invariant($"{PdfObjectID.MaxObjectNumber}. Open the document with PdfDocumentOpenMode.Modify to save it as a new file."));
            }

            // A change the signatures do not permit is refused before anything is written.
            Permissions?.Check(document, _original, written, Password);

            // The document's metadata stays unencrypted with EncryptMetadata false and needs the Identity crypt filter,
            // as a full save gives it, or readers decrypt the plain stream. Other metadata streams are encrypted
            // (ISO 32000-1 Table 20). Files without crypt filters (V1 to 3) have no such exemption.
            if (handler != null && document.Catalog.Elements[PdfCatalog.Keys.Metadata] is PdfReference documentMetadata)
            {
                foreach (var iref in written)
                {
                    if (iref.ObjectID == documentMetadata.ObjectID && iref.Value is PdfDictionary { Stream: not null } metadata)
                        handler.MarkUnencryptedDocumentMetadata(metadata);
                }
            }
            stream.Write(_original, 0, _original.Length);

            if (_original.Length > 0 && _original[_original.Length - 1] is not ((byte)'\n' or (byte)'\r'))
                writer.WriteRaw('\n');

            // Each object is encrypted with the key for its number (ISO 32000-1, 7.6.2).
            foreach (var iref in written)
            {
                iref.Position = writer.Position;
                handler?.EnterObject(iref.ObjectID);
                WriteWithoutInheritedValues(document, writer, iref);
            }
            handler?.LeaveObject();

            // Cross-reference streams and the trailer are not encrypted (ISO 32000-1, 7.6.1).
            writer.EffectiveSecurityHandler = null;

            // Checked above: at most PdfObjectID.MaxObjectNumber.
            int highest = (int)HighestObjectNumber(written);
            var entries = written.Select(iref => new Entry(iref.ObjectNumber, iref.GenerationNumber, iref.Position)).ToList();

            if (_crossReferenceStream)
                WriteCrossReferenceStream(document, writer, entries, highest + 1);
            else
                WriteCrossReferenceTable(document, writer, entries, highest);
        }

        /// <summary>
        /// Gets the highest object number of the file and the update: the numbers the file declares with /Size, the
        /// numbers of its objects, and those of the objects the update writes. Numbers given to objects that the
        /// update does not write, such as a page added and removed again, are not in the file.
        /// </summary>
        long HighestObjectNumber(List<PdfReference> written)
            => Math.Max(Math.Max(_size - 1L, _highestFileObjectNumber), written.Count == 0 ? 0 : written.Max(iref => iref.ObjectNumber));

        /// <summary>
        /// Writes an object. A page leaves out the values it inherits and that were copied onto it when the file was
        /// opened, unless they changed since or its place in the page tree now gives it others: they still apply by
        /// inheritance, and writing them would change the page's keys, which signature validators count as a change
        /// to the page. A page that lacks a value its place in the tree would give it, such as a new page under a node
        /// with /Rotate, gets the value it has without one, so that it does not inherit what it does not have.
        /// </summary>
        void WriteWithoutInheritedValues(PdfDocument document, PdfWriter writer, PdfReference iref)
        {
            var value = iref.Value;
            if (value is not PdfPage page)
            {
                value.WriteObject(writer);
                return;
            }
            _inheritedPageValues.TryGetValue(iref.ObjectID, out var inherited);
            var tree = document.Pages.InheritedValuesAt(page);
            // Read before the loop, which may leave the media box out.
            var mediaBox = AsRectangle(page.Elements[PdfPage.InheritablePageKeys.MediaBox]);
            var omitted = new List<KeyValuePair<string, PdfItem>>();
            var added = new List<string>();
            foreach (var key in InheritablePageAttributes)
            {
                var item = page.Elements[key];
                if (item == null)
                {
                    if (tree is { } values && ValueWithoutInheritance(page, mediaBox, key, values) is { } own)
                    {
                        page.Elements[key] = own;
                        added.Add(key);
                    }
                    continue;
                }
                if (StillInherited(document, key, item, inherited, tree))
                {
                    omitted.Add(new KeyValuePair<string, PdfItem>(key, item));
                    page.Elements.Remove(key);
                }
            }
            try
            {
                page.WriteObject(writer);
            }
            finally
            {
                foreach (var key in added)
                    page.Elements.Remove(key);
                foreach (var pair in omitted)
                    page.Elements[pair.Key] = pair.Value;
            }
        }

        // Whether a value that opening the file copied onto a page from the page tree still applies by inheritance:
        // unchanged since, and what the page's place in the tree gives it now. A page that is not in the tree keeps
        // leaving out what it inherited when the file was opened.
        static bool StillInherited(PdfDocument document, string key, PdfItem item, Dictionary<string, byte[]>? inheritedAtOpen,
            PdfPageTreeNode.InheritedValues? tree)
        {
            if (inheritedAtOpen == null || !inheritedAtOpen.TryGetValue(key, out var atOpen))
                return false;
            if (TryHashItem(document, item) is not { } hash || !Same(atOpen, hash))
                return false;
            if (tree is { } now)
                return SameAsTree(document, key, item, now);
            return true;
        }

        // The value a page without the key has, for when the page tree would give it another: no rotation, a crop box
        // as large as the media box, no resources (ISO 32000-1 Table 30). Null when the tree gives none or the same, and
        // for the media box, which a page always has.
        static PdfItem? ValueWithoutInheritance(PdfPage page, PdfRectangle? mediaBox, string key, PdfPageTreeNode.InheritedValues tree)
        {
            switch (key)
            {
                case "/Rotate" when tree.Rotate != null && tree.Rotate.Value % 360 != 0:
                    return new PdfInteger(0);
                case "/CropBox" when tree.CropBox != null && mediaBox != null && tree.CropBox != mediaBox:
                    return new PdfRectangle(mediaBox.X1, mediaBox.Y1, mediaBox.X2, mediaBox.Y2);
                case "/Resources" when tree.Resources is { Elements.Count: > 0 }:
                    return new PdfDictionary(page.Owner);
                default:
                    return null;
            }
        }

        // Whether a value of a page is the one its place in the page tree gives it, compared in the form opening the
        // file puts it onto the page (PdfPage.ApplyInheritedValues). A page that the tree gives no media box has the
        // one PdfPage gives a page without any.
        static bool SameAsTree(PdfDocument document, string key, PdfItem item, PdfPageTreeNode.InheritedValues tree)
        {
            switch (key)
            {
                case "/Resources":
                    if (tree.Resources is not { } resources)
                        return false;
                    if (resources.Reference != null)
                        return item is PdfReference reference && reference.ObjectID == resources.ObjectID;
                    return item is PdfDictionary && TryHashItem(document, item) is { } mine && TryHashItem(document, resources) is { } theirs
                           && Same(mine, theirs);
                case "/MediaBox":
                    return AsRectangle(item) is { } mediaBox && mediaBox == (tree.MediaBox ?? PdfPage.MediaBoxWhenMissing);
                case "/CropBox":
                    return tree.CropBox != null && AsRectangle(item) is { } cropBox && cropBox == tree.CropBox;
                case "/Rotate":
                    return tree.Rotate != null && Resolve(item) is PdfInteger rotate && rotate.Value == tree.Rotate.Value;
                default:
                    return false;
            }
        }

        static PdfRectangle? AsRectangle(PdfItem? item)
        {
            if (item == null)
                return null;
            try
            {
                return new PdfRectangle(item);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return null;
            }
        }

        void WriteCrossReferenceTable(PdfDocument document, PdfWriter writer, List<Entry> entries, int highest)
        {
            SizeType startXRef = writer.Position;
            var text = new StringBuilder("xref\n");
            // A section needs at least one subsection; only the trailer changes when the document information is
            // written directly into it.
            if (entries.Count == 0)
                text.Append("0 1\n0000000000 65535 f \n");
            foreach (var run in Runs(entries))
            {
                text.Append(Invariant($"{run[0].Number} {run.Count}\n"));
                foreach (var entry in run)
                    text.Append(Invariant($"{entry.Position:0000000000} {entry.Generation:00000} n \n"));
            }
            text.Append(Invariant($"trailer\n<< /Size {highest + 1} "));
            writer.WriteRaw(text.ToString());
            WriteTrailerEntries(document, writer);
            writer.WriteRaw(" >>\n");
            writer.WriteEof(document, startXRef);
        }

        void WriteCrossReferenceStream(PdfDocument document, PdfWriter writer, List<Entry> entries, int number)
        {
            // The stream has an entry for itself (ISO 32000-1, 7.5.8.3).
            SizeType position = writer.Position;
            entries.Add(new Entry(number, 0, position));
            int offsetWidth = position > UInt32.MaxValue ? 8 : 4;
            var data = new MemoryStream();
            var index = new StringBuilder();
            foreach (var run in Runs(entries))
            {
                if (index.Length > 0)
                    index.Append(' ');
                index.Append(Invariant($"{run[0].Number} {run.Count}"));
                foreach (var entry in run)
                {
                    data.WriteByte(1);
                    for (int shift = 8 * (offsetWidth - 1); shift >= 0; shift -= 8)
                        data.WriteByte((byte)((long)entry.Position >> shift));
                    data.WriteByte((byte)(entry.Generation >> 8));
                    data.WriteByte((byte)entry.Generation);
                }
            }
            var bytes = data.ToArray();
            writer.WriteRaw(Invariant($"{number} 0 obj\n<< /Type /XRef /Size {number + 1} /W [1 {offsetWidth} 2] /Index [{index}] "));
            WriteTrailerEntries(document, writer);
            writer.WriteRaw(Invariant($" /Length {bytes.Length} >>\nstream\n"));
            writer.Stream.Write(bytes, 0, bytes.Length);
            writer.WriteRaw("\nendstream\nendobj\n");
            writer.WriteEof(document, position);
        }

        // /Prev, every entry of the previous trailer (ISO 32000-1, 7.5.6) and a new /ID; the caller writes /Size.
        void WriteTrailerEntries(PdfDocument document, PdfWriter writer)
        {
            var trailer = document.Trailer;
            writer.WriteRaw(Invariant($"/Prev {_startXRef}"));
            foreach (var key in trailer.Elements.KeyNames)
            {
                if (NotCarriedForward.Contains(key.Value) || trailer.Elements[key.Value] is not { } item)
                    continue;
                writer.WriteRaw(" ");
                key.WriteObject(writer);
                writer.WriteRaw(" ");
                item.WriteObject(writer);
            }

            // The first identifier stays; the second one is new for this revision (ISO 32000-1, 14.4). An encrypted
            // file without /ID keeps none: RC4 and AES-128 keys are made from the first identifier, which is then
            // empty, and a new one would make every password fail.
            var identifiers = trailer.Elements.GetArray(PdfTrailer.Keys.ID);
            if (identifiers == null && Encrypted)
                return;
            PdfString? first = null;
            if (identifiers?.Elements.Count == 2)
                first = identifiers.Elements[0] as PdfString;
            writer.WriteRaw(" /ID [");
            (first ?? NewIdentifier()).WriteObject(writer);
            NewIdentifier().WriteObject(writer);
            writer.WriteRaw("]");
        }

        // Entries the update writes itself, the previous section's own pointers, and the dictionary entries of a
        // cross-reference stream that describe that stream (ISO 32000-1, Tables 5 and 17). /Encrypt is carried forward.
        static readonly HashSet<string> NotCarriedForward = new(StringComparer.Ordinal)
        {
            "/Size", "/Prev", "/XRefStm", "/ID",
            "/Type", "/W", "/Index", "/Length", "/Filter", "/DecodeParms", "/F", "/FFilter", "/FDecodeParms", "/DL",
        };

        // The document information dictionary, whether the trailer refers to it or holds it directly.
        static PdfDictionary? InformationDictionary(PdfDocument document)
            => document.Trailer.Elements[PdfTrailer.Keys.Info] switch
            {
                PdfReference reference => reference.Value as PdfDictionary,
                PdfDictionary dictionary => dictionary,
                _ => null
            };

        static PdfString NewIdentifier()
        {
            var bytes = Guid.NewGuid().ToByteArray();
            return new PdfString(PdfEncoders.RawEncoding.GetString(bytes, 0, bytes.Length), PdfStringFlags.HexLiteral);
        }

        // Consecutive object numbers form one subsection.
        static IEnumerable<List<Entry>> Runs(List<Entry> entries)
        {
            List<Entry>? run = null;
            foreach (var entry in entries.OrderBy(entry => entry.Number))
            {
                if (run != null && entry.Number == run[run.Count - 1].Number + 1)
                {
                    run.Add(entry);
                    continue;
                }
                if (run != null)
                    yield return run;
                run = [entry];
            }
            if (run != null)
                yield return run;
        }

        // ISO 32000-1 Table 30: the page attributes a page inherits from the page tree.
        static readonly string[] InheritablePageAttributes = ["/Resources", "/MediaBox", "/CropBox", "/Rotate"];

        static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

        // A hash of an item as it is written, in compact layout; null when it cannot be written.
        static byte[]? TryHashItem(PdfDocument document, PdfItem item)
        {
            try
            {
                using var buffer = new MemoryStream();
                var writer = new PdfWriter(buffer, document, null) { Layout = PdfWriterLayout.Compact };
                item.WriteObject(writer);
                using var sha = SHA256.Create();
                return sha.ComputeHash(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return null;
            }
        }

        // The object as WriteObject writes it, in compact layout so that layout comments cannot differ.
        static byte[] Hash(PdfDocument document, PdfObject value)
        {
            using var buffer = new MemoryStream();
            var writer = new PdfWriter(buffer, document, null) { Layout = PdfWriterLayout.Compact };
            value.WriteObject(writer);
            using var sha = SHA256.Create();
            return sha.ComputeHash(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        // Null when the object cannot be written.
        internal static byte[]? TryHash(PdfDocument document, PdfObject value)
        {
            try
            {
                return Hash(document, value);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return null;
            }
        }

        internal static bool Same(byte[] first, byte[] second)
        {
            if (first.Length != second.Length)
                return false;
            for (int index = 0; index < first.Length; index++)
            {
                if (first[index] != second[index])
                    return false;
            }
            return true;
        }

        readonly record struct Entry(int Number, int Generation, SizeType Position);

        readonly byte[] _original;
        readonly long _startXRef;
        readonly bool _crossReferenceStream;
        readonly int _size;
        int _highestFileObjectNumber;
        readonly int _headerVersion;
        readonly Dictionary<PdfObjectID, byte[]?> _hashes = new();
        readonly Dictionary<PdfObjectID, Dictionary<string, byte[]>> _inheritedPageValues = new();
        byte[]? _directInfoHash;
        string? _originalModificationDate;
        byte[]? _encryptionHash;
        int _versionAtOpen;
        bool _documentInformationChanged;
        // The trailer's /Info when the file was opened: a reference, a direct dictionary, or null.
        PdfItem? _originalInfo;
    }
}
