// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using System.Security.Cryptography;
using PdfSharp.Pdf.Advanced;

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// The objects of a file as the reader parsed them, copied before anything gives them a type: what the signature
    /// verifier compares across revisions, entry by entry, and walks to find what reaches what. A typed object can differ
    /// from the file: a box read as a rectangle no longer refers to the object the file names, and reading the bookmarks
    /// sets their /Parent, /Prev and /Last, so that a change to such a value would not show. Stream data is kept as a hash.
    /// </summary>
    sealed class PdfParsedObjects
    {
        PdfParsedObjects(PdfDocument document)
        {
            Document = document;
        }

        /// <summary>
        /// Copies the objects of a document whose file the reader has just read, before they are typed.
        /// </summary>
        internal static PdfParsedObjects Record(PdfDocument document)
        {
            var result = new PdfParsedObjects(document);
            foreach (var reference in document.IrefTable.AllReferences)
            {
                if (reference.Value is not { } value)
                    continue;
                // Numbers, names and strings that are objects of their own are copied as they are.
                var copy = value is PdfDictionary or PdfArray ? (PdfObject)result.Copy(value) : value.Clone();
                result.ReferenceTo(reference.ObjectID).Value = copy;
                if (value is PdfDictionary { Stream: { } stream })
                    result._streams[reference.ObjectID] = Hash(stream.Value);
            }
            // In a file with cross-reference streams the trailer is an object of its own.
            var trailer = document.Trailer;
            result.Trailer = trailer.Reference is { } own && result.Get(own.ObjectID) is PdfDictionary copied
                ? copied
                : (PdfDictionary)result.Copy(trailer);
            return result;
        }

        /// <summary>
        /// The document the objects were read for.
        /// </summary>
        internal PdfDocument Document { get; }

        /// <summary>
        /// The trailer as parsed: the last one of the file.
        /// </summary>
        internal PdfDictionary Trailer { get; private set; } = null!;

        /// <summary>
        /// The object with the given identifier as parsed, or null if the file has none.
        /// </summary>
        internal PdfObject? Get(PdfObjectID id) => _references.TryGetValue(id, out var reference) ? reference.Value : null;

        /// <summary>
        /// The hash of a stream's data as read (still encoded), or null for an object without a stream.
        /// </summary>
        internal byte[]? StreamHash(PdfObjectID id) => _streams.TryGetValue(id, out var hash) ? hash : null;

        /// <summary>
        /// Every object the trailer reaches, also one that a reference names but the file lacks.
        /// </summary>
        internal HashSet<PdfObjectID> Reachable()
        {
            var result = new HashSet<PdfObjectID>();
            var pending = new Stack<PdfItem>();
            pending.Push(Trailer);
            while (pending.Count > 0)
            {
                var item = pending.Pop();
                if (item is PdfReference reference)
                {
                    if (!result.Add(reference.ObjectID) || reference.Value is not { } value)
                        continue;
                    item = value;
                }
                if (item is PdfDictionary dictionary)
                {
                    foreach (var child in dictionary.Elements.Values)
                    {
                        if (child != null)
                            pending.Push(child);
                    }
                }
                else if (item is PdfArray array)
                {
                    foreach (var child in array.Elements)
                        pending.Push(child);
                }
            }
            return result;
        }

        /// <summary>
        /// Whether an object is the same in two readings: its every entry as written, and its stream data. False when only
        /// one of them has it.
        /// </summary>
        internal static bool Same(PdfParsedObjects before, PdfParsedObjects after, PdfObjectID id)
        {
            if (before.Get(id) is not { } old || after.Get(id) is not { } now)
                return false;
            var oldStream = before.StreamHash(id);
            var newStream = after.StreamHash(id);
            if (oldStream != null || newStream != null)
            {
                if (oldStream == null || newStream == null || !PdfIncrementalUpdate.Same(oldStream, newStream))
                    return false;
            }
            return PdfIncrementalUpdate.Same(Serialize(before.Document, old), Serialize(after.Document, now));
        }

        /// <summary>
        /// An item as it is written, in compact layout, references as "n g R".
        /// </summary>
        internal static byte[] Serialize(PdfDocument document, PdfItem item)
        {
            using var buffer = new MemoryStream();
            var writer = new PdfWriter(buffer, document, null) { Layout = PdfWriterLayout.Compact };
            item.WriteObject(writer);
            return buffer.ToArray();
        }

        // A direct copy of a dictionary or an array, every reference replaced by this copy's reference to the same object.
        // Direct objects are nested at most Parser.MaxNesting levels deep.
        PdfItem Copy(PdfItem item)
        {
            switch (item)
            {
                case PdfReference reference:
                    return ReferenceTo(reference.ObjectID);

                case PdfDictionary dictionary:
                    var dictionaryCopy = new PdfDictionary();
                    foreach (var key in dictionary.Elements.Keys)
                    {
                        if (dictionary.Elements[key] is { } value)
                            dictionaryCopy.Elements[key] = Copy(value);
                    }
                    return dictionaryCopy;

                case PdfArray array:
                    var arrayCopy = new PdfArray();
                    foreach (var element in array.Elements)
                        arrayCopy.Elements.Add(Copy(element));
                    return arrayCopy;

                default:
                    // Numbers, names, strings, booleans and null: typing replaces such an entry, but does not change it.
                    return item;
            }
        }

        PdfReference ReferenceTo(PdfObjectID id)
        {
            if (!_references.TryGetValue(id, out var reference))
            {
                reference = PdfReference.CreateForObjectID(id, 0);
                _references[id] = reference;
            }
            return reference;
        }

        static byte[] Hash(byte[] data)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(data);
        }

        readonly Dictionary<PdfObjectID, PdfReference> _references = new();
        readonly Dictionary<PdfObjectID, byte[]> _streams = new();
    }
}
