// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
        // ===== Byte range =====

        static bool ByteRange(byte[] file, PdfDictionary value, out byte[] covered, out byte[] contents, out int end, out bool cleanPadding,
            out string problem, out long gapStart, out long gapEnd)
        {
            covered = [];
            contents = [];
            end = 0;
            gapStart = gapEnd = 0;
            cleanPadding = true;
            problem = "";
            var array = Resolve(value.Elements["/ByteRange"]) as PdfArray;
            var numbers = array?.Elements.Select(item => Resolve(item) switch
            {
                PdfInteger integer => (long?)integer.Value,
                PdfLongInteger longInteger => longInteger.Value,
                _ => null,
            }).ToList();
            if (numbers is not { Count: 4 } || numbers.Any(n => n is null or < 0))
            {
                problem = "The /ByteRange is not four non-negative integers.";
                return false;
            }
            long a = numbers[0]!.Value, b = numbers[1]!.Value, c = numbers[2]!.Value, d = numbers[3]!.Value;
            if (a != 0 || b < 2 || c <= b + 1 || c + d > file.Length || (c - b) % 2 != 0)
            {
                problem = "The /ByteRange does not start at 0, has no even gap, or runs past the end of the file.";
                return false;
            }
            if (file[b] != '<' || file[c - 1] != '>')
            {
                problem = "The gap in the /ByteRange is not a hexadecimal string.";
                return false;
            }
            var hex = new byte[(c - b - 2) / 2];
            for (long i = 0; i < hex.Length; i++)
            {
                int high = HexValue(file[b + 1 + 2 * i]), low = HexValue(file[b + 2 + 2 * i]);
                if (high < 0 || low < 0)
                {
                    problem = "The gap in the /ByteRange is not a hexadecimal string.";
                    return false;
                }
                hex[i] = (byte)(high << 4 | low);
            }
            // The gap must be this signature's /Contents, not another string.
            if (Resolve(value.Elements["/Contents"]) is not PdfString parsed || !parsed.GetRawBytes().AsSpan().SequenceEqual(hex))
            {
                problem = "The gap in the /ByteRange is not the signature's /Contents.";
                return false;
            }
            covered = new byte[b + d];
            Array.Copy(file, 0, covered, 0, b);
            Array.Copy(file, c, covered, b, d);
            // /Contents is padded with zeros after the DER value; anything else there is not signed.
            try
            {
                var length = new AsnReader(hex, AsnEncodingRules.BER).ReadEncodedValue().Length;
                contents = hex.AsSpan(0, length).ToArray();
                cleanPadding = hex.Skip(length).All(b => b == 0);
            }
            catch (AsnContentException)
            {
                problem = "The /Contents is not a DER value.";
                return false;
            }
            end = (int)(c + d);
            (gapStart, gapEnd) = (b, c);
            return true;
        }

        // The signed gap is this dictionary's /Contents only if it lies inside the indirect object that holds the
        // dictionary (no other object of the file starts between that object and the end of the gap), and that object and
        // the field are the ones of the signed revision. A dictionary copied or redefined in a later update, with the same
        // /ByteRange and /Contents but its own entries, is not; nor is a field added later that points at a signed
        // dictionary.
        static bool InsideSignedObject(Context context, FoundSignature signature, long gapStart, long gapEnd, int end, out string problem)
        {
            problem = "";
            var holder = signature.Holder;
            long position = holder?.Position ?? 0;
            if (holder == null || position <= 0 || position >= gapStart || !IsObjectHeader(context.File, position, holder))
            {
                problem = "The signature dictionary is not the object whose /Contents the byte range leaves out " +
                    "(it was added or redefined after the signed bytes).";
                return false;
            }
            var positions = context.ObjectPositions;
            int next = Array.BinarySearch(positions, position + 1);
            if (next < 0)
                next = ~next;
            if (next < positions.Length && positions[next] <= gapEnd)
            {
                problem = "The byte range's gap is not inside the signature dictionary's object.";
                return false;
            }
            if (!FieldIsSigned(context, signature.Field, end))
            {
                problem = "The signature field was added or redefined after the signed bytes.";
                return false;
            }
            return true;
        }

        // The field is the signed revision's: written there (its position inside the revision), or, when it sits in an
        // object stream, the same object as in the revision read on its own.
        // The revision ending there can be read on its own and, like the file, opens in Append mode, where objects keep the
        // form they are written in.
        static bool ComparableRevision(Context context, int end)
        {
            if (!context.RevisionEnds.Contains(end) || context.Document.OpenMode != PdfDocumentOpenMode.Append)
                return false;
            try
            {
                return context.Revision(end).OpenMode == PdfDocumentOpenMode.Append;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                return false;
            }
        }

        static bool FieldIsSigned(Context context, PdfReference? field, int end)
        {
            if (field == null)
                return false;
            if (field.Position > 0)
                return field.Position < end;
            if (end >= TrimmedLength(context.File))
                return true;
            try
            {
                // Compared as parsed: the same object in the revision and the file.
                return context.Revision(end).ParsedObjects is { } before && context.Document.ParsedObjects is { } after
                       && PdfParsedObjects.Same(before, after, field.ObjectID);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        // "n g obj" at the position, with any white space between the tokens (ISO 32000-1 7.3.10).
        static bool IsObjectHeader(byte[] file, long position, PdfReference reference)
        {
            int index = (int)position;
            bool Number(int expected)
            {
                int start = index;
                long value = 0;
                while (index < file.Length && file[index] is >= (byte)'0' and <= (byte)'9' && index - start < 10)
                    value = value * 10 + (file[index++] - '0');
                return index > start && value == expected;
            }
            bool Space()
            {
                int start = index;
                while (index < file.Length && file[index] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or (byte)'\f' or 0)
                    index++;
                return index > start;
            }
            return Number(reference.ObjectNumber) && Space() && Number(reference.GenerationNumber) && Space()
                   && file.AsSpan(index).StartsWith("obj"u8);
        }

        static int HexValue(byte b) => b switch
        {
            >= (byte)'0' and <= (byte)'9' => b - '0',
            >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
            _ => -1,
        };

        // The offsets just after each %%EOF marker and its end of line: where the revisions end.
        static List<int> RevisionEnds(byte[] file)
        {
            var result = new List<int>();
            var marker = "%%EOF"u8;
            for (int index = file.AsSpan().IndexOf(marker); index >= 0;)
            {
                int end = index + marker.Length;
                if (end < file.Length && file[end] == '\r')
                    end++;
                if (end < file.Length && file[end] == '\n')
                    end++;
                result.Add(end);
                int next = file.AsSpan(index + marker.Length).IndexOf(marker);
                index = next < 0 ? -1 : index + marker.Length + next;
            }
            return result;
        }

        // The file's length without trailing white space.
        static int TrimmedLength(byte[] file)
        {
            int length = file.Length;
            while (length > 0 && file[length - 1] is (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t' or 0)
                length--;
            return length;
        }
    }
}
