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
    /// The copy holds what a viewer reads: an object that a newer cross-reference section frees or gives another
    /// generation is left out, and a string keeps the bytes it had in the file, which decoding it as text can lose.
    /// </summary>
    sealed class PdfParsedObjects
    {
        PdfParsedObjects(PdfDocument document)
        {
            Document = document;
        }

        /// <summary>
        /// Copies the objects of a document whose file the reader has just read, before they are typed and before its
        /// strings are decoded as text. Objects that a newer cross-reference section shadows are left out
        /// (<see cref="Parser.ShadowedObjects"/>).
        /// </summary>
        internal static PdfParsedObjects Record(PdfDocument document, IReadOnlyCollection<PdfObjectID> shadowed)
        {
            var result = new PdfParsedObjects(document);
            foreach (var reference in document.IrefTable.AllReferences)
            {
                if (reference.Value is not { } value || shadowed.Contains(reference.ObjectID))
                    continue;
                // Numbers, names and strings that are objects of their own are copied as they are.
                PdfObject copy;
                if (value is PdfDictionary or PdfArray)
                    copy = (PdfObject)result.Copy(value);
                else
                {
                    copy = value.Clone();
                    result.Entries++;
                    if (value is PdfStringObject text && copy is PdfStringObject textCopy)
                    {
                        result._strings[textCopy] = text.GetRawBytes();
                        textCopy.TryRereadAsUnicode();
                    }
                }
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
        /// The entries of the objects: each object, and each entry, element and nested dictionary or array in it, the
        /// trailer's too. The walks of a check get a budget by it (<see cref="PdfObjectWalker"/>).
        /// </summary>
        internal long Entries { get; private set; }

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
        internal HashSet<PdfObjectID> Reachable(PdfObjectWalker walker)
        {
            var result = new HashSet<PdfObjectID>();
            walker.Walk([Trailer], reference => result.Add(reference.ObjectID));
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
            return SameValue(before.Document, old, after.Document, now);
        }

        /// <summary>
        /// Whether two items have the same value, as a viewer reads them: references by the object they name, numbers by
        /// their value (an integer and a real alike), strings by their bytes as parsed, names, booleans and nulls by value,
        /// dictionaries by their entries in any order, arrays element by element. Another item, or a string not copied
        /// from a file, is compared as it is written.
        /// </summary>
        internal static bool SameValue(PdfDocument firstDocument, PdfItem first, PdfDocument secondDocument, PdfItem second)
        {
            switch (first, second)
            {
                case (PdfReference firstReference, PdfReference secondReference):
                    return firstReference.ObjectID == secondReference.ObjectID;

                case (PdfDictionary firstDictionary, PdfDictionary secondDictionary):
                    if (firstDictionary.Elements.Count != secondDictionary.Elements.Count)
                        return false;
                    foreach (var key in firstDictionary.Elements.Keys)
                    {
                        if (firstDictionary.Elements[key] is not { } firstValue || secondDictionary.Elements[key] is not { } secondValue
                            || !SameValue(firstDocument, firstValue, secondDocument, secondValue))
                            return false;
                    }
                    return true;

                case (PdfArray firstArray, PdfArray secondArray):
                    if (firstArray.Elements.Count != secondArray.Elements.Count)
                        return false;
                    for (int index = 0; index < firstArray.Elements.Count; index++)
                    {
                        if (!SameValue(firstDocument, firstArray.Elements[index], secondDocument, secondArray.Elements[index]))
                            return false;
                    }
                    return true;

                case (PdfNumber or PdfNumberObject, PdfNumber or PdfNumberObject):
                    return SameNumber(first, second);

                case (PdfName or PdfNameObject, PdfName or PdfNameObject):
                    return String.Equals(first.ToString(), second.ToString(), StringComparison.Ordinal);

                case (PdfBoolean or PdfBooleanObject, PdfBoolean or PdfBooleanObject):
                    return BooleanValue(first) == BooleanValue(second);

                case (PdfNull or PdfNullObject, PdfNull or PdfNullObject):
                    return true;

                case (PdfString or PdfStringObject, PdfString or PdfStringObject)
                    when firstDocument.ParsedObjects?.RawString(first) is { } firstBytes
                         && secondDocument.ParsedObjects?.RawString(second) is { } secondBytes:
                    return PdfIncrementalUpdate.Same(firstBytes, secondBytes);

                case (PdfReference or PdfDictionary or PdfArray or PdfNumber or PdfNumberObject or PdfName or PdfNameObject
                    or PdfBoolean or PdfBooleanObject or PdfNull or PdfNullObject, _):
                case (_, PdfReference or PdfDictionary or PdfArray or PdfNumber or PdfNumberObject or PdfName or PdfNameObject
                    or PdfBoolean or PdfBooleanObject or PdfNull or PdfNullObject):
                    // Items of two kinds differ, unless one is a kind this comparison does not know.
                    if (IsKnown(first) && IsKnown(second))
                        return false;
                    break;
            }
            return PdfIncrementalUpdate.Same(Serialize(firstDocument, first), Serialize(secondDocument, second));
        }

        static bool IsKnown(PdfItem item) => item is PdfReference or PdfDictionary or PdfArray or PdfNumber or PdfNumberObject
            or PdfName or PdfNameObject or PdfBoolean or PdfBooleanObject or PdfNull or PdfNullObject or PdfString or PdfStringObject;

        static bool SameNumber(PdfItem first, PdfItem second)
        {
            var firstInteger = Integer(first);
            var secondInteger = Integer(second);
            if (firstInteger != null && secondInteger != null)
                return firstInteger == secondInteger;
            // An integer and a real are the same only when the real is that integer exactly: as a double, an integer
            // above 2^53 rounds to a neighbour.
            if (firstInteger != null || secondInteger != null)
            {
                var integer = (firstInteger ?? secondInteger)!.Value;
                return Real(firstInteger != null ? second : first) is { } real && real == Math.Floor(real)
                       && real >= -9.2233720368547758E18 && real < 9.2233720368547758E18 && (long)real == integer;
            }
            return Real(first) is { } firstReal && Real(second) is { } secondReal && firstReal.Equals(secondReal);

            static long? Integer(PdfItem item) => item switch
            {
                PdfInteger number => number.Value,
                PdfIntegerObject number => number.Value,
                PdfLongInteger number => number.Value,
                PdfLongIntegerObject number => number.Value,
                _ => null,
            };

            static double? Real(PdfItem item) => item switch
            {
                PdfReal number => number.Value,
                PdfRealObject number => number.Value,
                _ => Integer(item),
            };
        }

        static bool BooleanValue(PdfItem item) => item is PdfBoolean { Value: true } or PdfBooleanObject { Value: true };

        /// <summary>
        /// The bytes of a string of this copy as the file has them, or null for an item this copy did not make.
        /// </summary>
        internal byte[]? RawString(PdfItem item) => _strings.TryGetValue(item, out var bytes) ? bytes : null;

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
        // Direct objects are nested at most FreePdfLimits.Reader.MaxNesting levels deep.
        PdfItem Copy(PdfItem item)
        {
            Entries++;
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

                case PdfString text:
                    // A copy that keeps the bytes as parsed; it is decoded as text the way the document's string is.
                    var textCopy = (PdfString)text.Clone();
                    _strings[textCopy] = text.GetRawBytes();
                    textCopy.TryRereadAsUnicode();
                    return textCopy;

                default:
                    // Numbers, names, booleans and null: typing replaces such an entry, but does not change it.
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
        // Strings by identity: PdfString and PdfStringObject keep object equality.
        readonly Dictionary<PdfItem, byte[]> _strings = new();
    }
}
