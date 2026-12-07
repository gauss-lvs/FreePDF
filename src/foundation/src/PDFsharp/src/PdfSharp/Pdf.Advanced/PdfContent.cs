// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Drawing.Pdf;
using PdfSharp.Pdf.Filters;
using System.Text;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Advanced
{
    /// <summary>
    /// Represents the content of a page. PDFsharp supports only one content stream per page.
    /// If an imported page has an array of content streams, the streams are concatenated to
    /// one single stream.
    /// </summary>
    public sealed class PdfContent : PdfDictionary
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PdfContent"/> class.
        /// </summary>
        public PdfContent(PdfDocument document)
            : base(document, true)
        { }

        /// <summary>
        /// Initializes a new instance of the <see cref="PdfContent"/> class.
        /// </summary>
        internal PdfContent(PdfPage page)
            : base(page != null! ? page.Owner : null!)  // NRT can page be null?
        {
            //_pageContent = new PageContent(page);
        }

        /// <summary>
        /// Initializes a new instance of this class using the elements of the specified dictionary.
        /// After this type transformation the specified dictionary is dead and cannot be used anymore.
        /// The stream's decoded data comes from <see cref="DecodeToKeep"/>; null for data without a filter.
        /// </summary>
        internal PdfContent(PdfDictionary dict, byte[]? decoded) // HACK_OLD PdfContent
            : base(dict)
        {
            // A PdfContent dictionary is always unfiltered.
            if (decoded != null && Stream is not null)
            {
                var encoded = Stream.Value;
                var filter = Elements[PdfStream.Keys.Filter]!;
                var parameters = Elements[PdfStream.Keys.DecodeParms];
                var length = Elements[PdfStream.Keys.Length];
                Stream.Value = decoded;
                Elements.Remove(PdfStream.Keys.Filter);
                // FreePDF: decoded data has no parameters. A predictor's /DecodeParms stayed, so content compressed
                // again on save was read back through the predictor.
                Elements.Remove(PdfStream.Keys.DecodeParms);
                Elements.SetInteger(PdfStream.Keys.Length, Stream.Length);
                // FreePDF: what the file had, put back by PutBackEncoding when the stream is saved unchanged. Only a
                // document that can be saved keeps it. Not a stream with a crypt filter: a reset of the crypt filter
                // (ResetCryptFilter, or a save that changes the encryption) finds nothing left to reset, and the
                // put-back would bring the crypt filter back.
                if (Owner is { CanModify: true } && Resolved(filter) is { } filters && !filters.Contains("/Crypt ")
                    && Snapshot(filter, parameters) is { } snapshot)
                {
                    _asRead = new(encoded, Hash(encoded), filter, parameters, length, decoded, Hash(decoded), snapshot);
                    Owner.RecordDecodedOnRead(this);
                }
            }
        }

        /// <summary>
        /// FreePDF: puts back the encoded data, /Filter, /DecodeParms and /Length that the stream had in the file, when
        /// nothing changed since it was read: its decoded data is the same array with the same content, its encoded data
        /// has the same content, its dictionary, filter and parameters read the same with every reference followed, and
        /// the filter and parameters are not used elsewhere. A stream that was only decoded so that the page's content
        /// could be read is then saved as the file had it: an Append save wrote it again, decoded, and a certified file
        /// refused the save; a Modify save encoded it again.
        /// </summary>
        internal void PutBackEncoding()
        {
            if (_asRead is not { } asRead)
                return;
            _asRead = null;
            if (Stream is null || !ReferenceEquals(Stream.Value, asRead.Decoded)
                || UsedElsewhere(asRead.Filter) || UsedElsewhere(asRead.Parameters)
                || !PdfIncrementalUpdate.Same(Hash(asRead.Decoded), asRead.DecodedHash)
                || !PdfIncrementalUpdate.Same(Hash(asRead.Encoded), asRead.EncodedHash)
                || Snapshot(asRead.Filter, asRead.Parameters) is not { } snapshot
                || !PdfIncrementalUpdate.Same(snapshot, asRead.SnapshotHash))
            {
                return;
            }
            Stream.Value = asRead.Encoded;
            Elements[PdfStream.Keys.Filter] = asRead.Filter;
            if (asRead.Parameters != null)
                Elements[PdfStream.Keys.DecodeParms] = asRead.Parameters;
            if (asRead.Length != null)
                Elements[PdfStream.Keys.Length] = asRead.Length;

            static bool UsedElsewhere(PdfItem? item) => item is PdfObject { IsDead: true } or PdfObject { ParentInfo: not null };
        }

        /// <summary>
        /// FreePDF: a copy of the content is not the stream that was read, so it has nothing to put back.
        /// </summary>
        protected override object Copy()
        {
            var copy = (PdfContent)base.Copy();
            copy._asRead = null;
            return copy;
        }

        // A digest of the dictionary, the filter and the parameters as text with every reference followed: a caller that
        // changes any of them, also in an object they refer to, changes the meaning of the encoded data. Many streams can
        // lead to one value, so each keeps the digest and not the text. Null when they are too large to compare.
        byte[]? Snapshot(PdfItem filter, PdfItem? parameters)
        {
            if (Resolved(this) is not { } dictionary || Resolved(filter) is not { } filters || Resolved(parameters) is not { } rest)
                return null;
            var text = dictionary + "|" + filters + "|" + rest;
            // Each character as its two bytes: an encoding could map different text to the same bytes.
            var bytes = new byte[text.Length * 2];
            for (int index = 0; index < text.Length; index++)
            {
                bytes[2 * index] = (byte)text[index];
                bytes[2 * index + 1] = (byte)(text[index] >> 8);
            }
            return Hash(bytes);
        }

        static string? Resolved(PdfItem? item)
        {
            const int limit = 65536;
            var text = new StringBuilder();
            var visited = new HashSet<PdfObjectID>();
            return Append(item, 0) ? text.ToString() : null;

            // The limits are checked after each part is added, so that one large value cannot pass them, and before a
            // part whose size is known is written out or sorted, so that a large value shared by many streams is not
            // written out for each of them. A dictionary entry adds at least two characters, an array element at least
            // one (an empty literal adds only its space), and a string or a name at least its length.
            bool Append(PdfItem? item, int depth)
            {
                if (depth > 32 || visited.Count > 256 || text.Length > limit)
                    return false;
                switch (item)
                {
                    case PdfReference reference:
                        text.Append(reference.ObjectID.ToString()).Append(" R ");
                        return (!visited.Add(reference.ObjectID) || Append(reference.Value, depth + 1)) && text.Length <= limit;
                    case PdfDictionary dictionary:
                        if (text.Length + 2L * dictionary.Elements.Count > limit)
                            return false;
                        text.Append("<< ");
                        foreach (var key in dictionary.Elements.KeyNames.Select(name => name.Value).OrderBy(key => key, StringComparer.Ordinal))
                        {
                            text.Append(key).Append(' ');
                            if (!Append(dictionary.Elements[key], depth + 1))
                                return false;
                        }
                        text.Append(">> ");
                        return text.Length <= limit;
                    case PdfArray array:
                        if (text.Length + (long)array.Elements.Count > limit)
                            return false;
                        text.Append("[ ");
                        foreach (var element in array.Elements)
                        {
                            if (!Append(element, depth + 1))
                                return false;
                        }
                        text.Append("] ");
                        return text.Length <= limit;
                    default:
                        var known = item switch
                        {
                            PdfString value => value.Value.Length,
                            PdfStringObject value => value.Value.Length,
                            PdfName value => value.Value.Length,
                            PdfNameObject value => value.Value.Length,
                            _ => 0
                        };
                        if (text.Length + (long)known > limit)
                            return false;
                        text.Append(item?.ToString() ?? "null").Append(' ');
                        return text.Length <= limit;
                }
            }
        }

        static byte[] Hash(byte[] data)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return sha.ComputeHash(data);
        }

        // A class, not a record: records need IsExternalInit, which .NET Framework 4.7.2 lacks.
        sealed class AsRead(byte[] encoded, byte[] encodedHash, PdfItem filter, PdfItem? parameters, PdfItem? length,
            byte[] decoded, byte[] decodedHash, byte[] snapshotHash)
        {
            public byte[] Encoded { get; } = encoded;
            public byte[] EncodedHash { get; } = encodedHash;
            public PdfItem Filter { get; } = filter;
            public PdfItem? Parameters { get; } = parameters;
            public PdfItem? Length { get; } = length;
            public byte[] Decoded { get; } = decoded;
            public byte[] DecodedHash { get; } = decodedHash;
            public byte[] SnapshotHash { get; } = snapshotHash;
        }

        AsRead? _asRead;

        /// <summary>
        /// The decoded data of content streams that the document is to keep decoded as PdfContent, for drawing on its
        /// pages; null for a stream without a filter, and a stream listed twice is decoded once. Each stream decodes to at
        /// most <see cref="PdfDocument.MaxDecodedStreamBytes"/>, all its filter stages together, and what the document
        /// keeps decoded (every stage counted), these streams
        /// included, to at most that, or 64 times the encoded size of what it keeps if that is more: a page's content
        /// usually compresses by far less, a small stream that inflates to gigabytes by far more. The document is charged
        /// only when every stream is decoded, so a refusal (<see cref="PdfLimitExceededException"/>) leaves it as it was.
        /// </summary>
        internal static Dictionary<PdfDictionary, byte[]?> DecodeToKeep(PdfDocument document, IEnumerable<PdfDictionary> streams)
        {
            long limit = document.MaxDecodedStreamBytes;
            long kept = document.KeptDecoded;
            long encoded = document.KeptEncoded;
            var result = new Dictionary<PdfDictionary, byte[]?>(SameObject.Instance);
            foreach (var dict in streams)
            {
                if (result.ContainsKey(dict))
                    continue;
                if (dict.Stream is not { } stream || dict.Elements.GetValue(PdfStream.Keys.Filter) == null)
                {
                    result.Add(dict, null);
                    continue;
                }
                // All filter stages of the stream together at most the limit, as for any operation.
                long budget = Math.Max(limit, 64 * (encoded + stream.Length));
                long left = Math.Max(0, Math.Min(limit, budget - kept));
                var decodeLimit = new DecodeLimit(limit, left);
                byte[] bytes;
                try
                {
                    bytes = stream.Decode(decodeLimit);
                }
                // What the document keeps is to blame only when it left less than one operation may decode.
                catch (PdfReaderException ex) when (Parser.IsLimitExceeded(ex) && decodeLimit.Spent > left && left < limit)
                {
                    throw stream.Refused($"the content streams the document keeps decoded would pass {budget} bytes, "
                                         + $"the larger of {limit} and 64 times their encoded size.", ex);
                }
                result.Add(dict, bytes);
                kept += decodeLimit.Spent;
                encoded += stream.Length;
            }
            document.KeptDecoded = kept;
            document.KeptEncoded = encoded;
            return result;
        }

        /// <summary>
        /// Compares objects by reference.
        /// </summary>
        sealed class SameObject : IEqualityComparer<PdfDictionary>
        {
            internal static readonly SameObject Instance = new();

            public bool Equals(PdfDictionary? x, PdfDictionary? y) => ReferenceEquals(x, y);

            // Any hash that stays the same for one object fits comparison by reference. (RuntimeHelpers is hidden by a
            // polyfill of the same name in the netstandard2.0 build.)
            public int GetHashCode(PdfDictionary obj) => obj.GetHashCode();
        }

        /// <summary>
        /// Sets a value indicating whether the content is compressed with the ZIP algorithm.
        /// </summary>
        public bool Compressed
        {
            set
            {
                if (value)
                {
                    var filter = Elements.GetValue(PdfStream.Keys.Filter); // #US373
                    if (filter == null && Stream is not null)
                    {
                        byte[] bytes = Filtering.FlateDecode.Encode(Stream.Value, Document.Options.FlateEncodeMode);
                        Stream.Value = bytes;
                        Elements.SetName(PdfStream.Keys.Filter, "/FlateDecode");
                        Elements.SetInteger(PdfStream.Keys.Length, Stream.Length);
                    }
                }
            }
        }

        /// <summary>
        /// Surround content with q/Q operations if necessary.
        /// </summary>
        internal void PreserveGraphicsState()
        {
            // If a content stream is touched by PDFsharp it is typically because graphical operations are
            // prepended or appended. Some nasty PDF tools do not preserve the graphical state correctly.
            // Therefore, we try to relieve the problem by surrounding the content stream with push/restore 
            // graphic state operation.
            if (Stream != null!)
            {
                var value = Stream.Value;
                if (value != null!)  // NRT
                {
                    int length = value.Length;
                    if (length > 1 && ((value[0] != (byte)'q' || value[1] != (byte)'\n')))
                    {
                        var newValue = new byte[length + 2 + 3];
                        newValue[0] = (byte)'q';
                        newValue[1] = (byte)'\n';
                        Array.Copy(value, 0, newValue, 2, length);
                        newValue[length + 2] = (byte)' ';
                        newValue[length + 3] = (byte)'Q';
                        newValue[length + 4] = (byte)'\n';
                        Stream.Value = newValue;
                        Elements.SetInteger("/Length", Stream.Length);
                    }
                }
            }
        }

        internal override void WriteObject(PdfWriter writer)
        {
            if (_pdfRenderer != null)
            {
                // GetContent also disposes the underlying XGraphics object, if one exists
                //Stream = new PdfStream(PdfEncoders.RawEncoding.GetBytes(pdfRenderer.GetContent()), this);
                if (_pdfRenderer is XGraphicsPdfRenderer xgfxRenderer)
                {
                    xgfxRenderer.Close();
                }
                else
                {
                    // Case: Renderer is a PDFsharp Graphics DrawingContext for PDF.
                    // No automatic close, throw.
                    throw new InvalidOperationException(
                        $"A renderer of type {_pdfRenderer.GetType().FullName} is still open for this content stream.");
                }
                Debug.Assert(_pdfRenderer == null);
            }

            if (Stream != null! && Owner.IncrementalUpdate?.IsFileObject(ObjectID) == true)
            {
                // A content stream of the file opened in Append mode keeps its encoding; it only gets the right
                // length if its data changed, so that an unchanged stream is not written again.
                if (!Elements.TryGetInteger(PdfStream.Keys.Length, out var length) || length != Stream.Length)
                    Elements.SetInteger(PdfStream.Keys.Length, Stream.Length);
            }
            else if (Stream != null!)
            {
                // Acrobat crashes if a PDF file contains an empty stream that is compressed and
                // therefore about 2 to 4 bytes long. So we do not compress very short streams
                // at all.
                const int streamLengthCompressionThreshold = 32;

                // Compress the stream if it has a minimum length and has no filter set yet.
                // Short streams are smaller without compression.
                if (Owner.Options.CompressContentStreams && !Elements.HasValue(PdfStream.Keys.Filter) &&
                    Stream.Value.Length > streamLengthCompressionThreshold)
                {
                    Stream.Value = Filtering.FlateDecode.Encode(Stream.Value, Document.Options.FlateEncodeMode);
                    Elements.SetName(PdfStream.Keys.Filter, "/FlateDecode");
                }
                Elements.SetInteger(PdfStream.Keys.Length, Stream.Length);
            }

            base.WriteObject(writer);
        }

        // Sets the renderer that currently renders this content stream.
        internal void SetRenderer(IPageContentRenderer? renderer) => _pdfRenderer = renderer;

        internal IPageContentRenderer? Renderer => _pdfRenderer;

        IPageContentRenderer? _pdfRenderer;

        /// <summary>
        /// Predefined keys of this dictionary.
        /// </summary>
        public sealed class Keys : PdfStream.Keys
        {
            /// <summary>
            /// Gets the KeysMeta for these keys.
            /// </summary>
            internal static DictionaryMeta Meta => _meta ??= CreateMeta(typeof(Keys));

            static DictionaryMeta? _meta;
        }

        /// <summary>
        /// Gets the KeysMeta of this dictionary type.
        /// </summary>
        internal override DictionaryMeta Meta => Keys.Meta;
    }
}
