// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
        // ===== Document =====

        sealed record FoundSignature(string Name, PdfDictionary Value, int? CertificationLevel, PdfReference? Holder, PdfReference? Field,
            bool Removed = false);

        // The signatures of the final document, and those of earlier revisions that a later update took out of the form
        // (each revision is read on its own; a signature is known by its /ByteRange, or by its field name without one).
        static List<FoundSignature> AllSignatures(Context context)
        {
            int limit = context.Options.MaxSignatures;
            var result = Signatures(context.Document, limit);
            var known = new HashSet<string>(result.Select(Key));
            foreach (var end in context.RevisionEnds)
            {
                if (end >= TrimmedLength(context.File))
                    continue;
                context.CancellationToken.ThrowIfCancellationRequested();
                PdfDocument? revision = null;
                bool kept = false;
                try
                {
                    // One revision at a time: kept only when a removed signature's dictionary lives in it.
                    revision = Open(context.File, end, context.Options.Password, context.Budget);
                    foreach (var signature in Signatures(revision, limit))
                    {
                        if (known.Add(Key(signature)))
                        {
                            result.Add(signature with { Removed = true });
                            kept = true;
                            if (result.Count > limit)
                                throw TooManySignatures(result.Count, limit);
                        }
                    }
                    if (kept)
                        context.Keep(end, revision);
                }
                catch (PdfLimitExceededException ex) when (ex.Data.Contains(TooManySignaturesKey))
                {
                    // More signatures than MaxSignatures: the refusal leaves discovery as it is.
                    throw;
                }
                catch (Exception ex) when (Parser.FindLimitExceeded(ex) is { } refusal)
                {
                    // A revision FreePDF refuses (nesting, field depth) is not a %%EOF that is no revision: skipping it would
                    // leave out the signatures in it. No answer, rather than one that could miss a removed signature.
                    throw Parser.LimitExceeded($"An earlier revision exceeds FreePDF's limits ({ex.Message}); the signatures in it cannot be looked for.",
                        ex, refusal.Option);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    // Not a revision that can be read on its own (for example a %%EOF inside a stream).
                }
                finally
                {
                    if (!kept)
                        revision?.Dispose();
                }
            }
            return result;

            // A /ByteRange of numbers, else the field name (bounded): never the text of whatever a malformed range holds.
            static string Key(FoundSignature signature)
                => Resolve(signature.Value.Elements["/ByteRange"]) is PdfArray { Elements.Count: <= 8 } range
                   && range.Elements.Select(e => Number(Resolve(e))).ToList() is var numbers && numbers.All(n => n != null)
                    ? "range:" + string.Join(",", numbers.Select(n => n!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                    : "field:" + signature.Name;
        }

        const int MaxNameLength = 1000;

        // Marks the refusal that must leave discovery as it is, rather than be taken for an earlier revision that FreePDF
        // refuses.
        const string TooManySignaturesKey = "FreePDF.TooManySignatures";

        static PdfLimitExceededException TooManySignatures(int count, int limit)
        {
            var exception = Parser.LimitExceeded(
                $"The file has more than {limit} signatures and document time-stamps (MaxSignatures); raise it to check this file.",
                option: $"{nameof(PdfSignatureVerificationOptions)}.{nameof(PdfSignatureVerificationOptions.MaxSignatures)}");
            exception.Data[TooManySignaturesKey] = true;
            return exception;
        }

        // The signature fields with a value, with fully qualified names, and the certification level of the one the
        // catalog's /Perms /DocMDP names or whose /Reference has the DocMDP transform.
        static List<FoundSignature> Signatures(PdfDocument document, int limit)
        {
            var result = new List<FoundSignature>();
            var docMdp = Resolve((Resolve(document.Catalog.Elements["/Perms"]) as PdfDictionary)?.Elements["/DocMDP"]) as PdfDictionary;
            var fields = (Resolve(document.Catalog.Elements["/AcroForm"]) as PdfDictionary)?.Elements["/Fields"];
            if (Resolve(fields) is not PdfArray roots)
                return result;
            var walker = PdfObjectWalker.For(document);
            var visited = new HashSet<PdfDictionary>();
            var pending = new Stack<(PdfItem Item, string Parent)>();
            for (int index = roots.Elements.Count - 1; index >= 0; index--)
                pending.Push((roots.Elements[index], ""));
            while (pending.Count > 0)
            {
                walker.Step();
                var (item, parent) = pending.Pop();
                if (Resolve(item) is not PdfDictionary field || !visited.Add(field))
                    continue;
                var fieldReference = item as PdfReference ?? field.Reference;
                var partial = Resolve(field.Elements["/T"]) is PdfString t ? t.Value : "";
                var name = partial.Length == 0 ? parent : parent.Length == 0 ? partial : parent + "." + partial;
                // Names are built along the field tree from names the file chooses: bounded, or they could grow without end.
                if (name.Length > MaxNameLength)
                    name = name.Substring(0, MaxNameLength);
                // Any signature dictionary, also one without a /ByteRange, which is then reported as not intact.
                if (Resolve(field.Elements["/V"]) is PdfDictionary value
                    && (value.Elements.ContainsKey("/ByteRange") || value.Elements.ContainsKey("/Contents")
                        || NameOf(value, "/Type") is "/Sig" or "/DocTimeStamp" || NameOf(field, "/FT") == "/Sig"))
                {
                    int? level = ReferenceEquals(value, docMdp) || HasDocMdpReference(value) ? DocMdpLevel(value) : null;
                    // The indirect object whose bytes hold the signature dictionary: its own, or the field's.
                    var holder = field.Elements["/V"] as PdfReference ?? fieldReference;
                    result.Add(new FoundSignature(name, value, level, holder, fieldReference));
                    if (result.Count > limit)
                        throw TooManySignatures(result.Count, limit);
                }
                if (Resolve(field.Elements["/Kids"]) is PdfArray kids)
                {
                    for (int index = kids.Elements.Count - 1; index >= 0; index--)
                        pending.Push((kids.Elements[index], name));
                }
            }
            return result;
        }

        static string NameOf(PdfDictionary dictionary, string key) => NameValue(dictionary.Elements[key]) ?? "";

        // A name, also one stored as an indirect object; null for anything else.
        static string? NameValue(PdfItem? item) => PdfModificationPermissions.NameValue(item);

        static bool HasDocMdpReference(PdfDictionary value)
            => Resolve(value.Elements["/Reference"]) is PdfArray references
               && references.Elements.Any(r => Resolve(r) is PdfDictionary reference && NameOf(reference, "/TransformMethod") == "/DocMDP");

        static int DocMdpLevel(PdfDictionary value)
        {
            if (Resolve(value.Elements["/Reference"]) is PdfArray references)
            {
                foreach (var item in references.Elements)
                {
                    if (Resolve(item) is PdfDictionary reference && NameOf(reference, "/TransformMethod") == "/DocMDP")
                    {
                        var parameters = Resolve(reference.Elements["/TransformParams"]) as PdfDictionary;
                        var p = Resolve(parameters?.Elements["/P"]) is PdfInteger integer ? integer.Value : 2;
                        return p is >= 1 and <= 3 ? p : 1;
                    }
                }
            }
            return 2;
        }

        sealed class Dss
        {
            internal bool Present { get; init; }
            // Not all of its data was read (the inflation budget ran out).
            internal bool Incomplete { get; set; }
            internal List<X509Certificate2> Certificates { get; } = [];
            internal List<byte[]> OcspResponses { get; } = [];
            internal List<byte[]> Crls { get; } = [];

            internal bool Holds(X509Certificate2 certificate)
                => Certificates.Any(c => c.RawData.AsSpan().SequenceEqual(certificate.RawData));
        }

        static Dss ReadDss(PdfDocument document)
        {
            if (Resolve(document.Catalog.Elements["/DSS"]) is not PdfDictionary dictionary)
                return new Dss();
            var dss = new Dss { Present = true };
            var budget = new DssBudget();
            foreach (var data in Streams(dictionary, "/Certs", budget))
            {
                try
                {
                    dss.Certificates.Add(PdfDocumentSecurityStore.LoadCertificate(data));
                }
                catch (CryptographicException)
                {
                }
            }
            dss.OcspResponses.AddRange(Streams(dictionary, "/OCSPs", budget));
            dss.Crls.AddRange(Streams(dictionary, "/CRLs", budget));
            dss.Incomplete = budget.Incomplete;
            return dss;
        }

        // A certificate, OCSP response or CRL larger than this is not read, nor more than the total for the whole DSS: its
        // data is chosen by whoever wrote the file.
        const int MaxDssItem = 16 * 1024 * 1024;
        const int MaxDssTotal = 64 * 1024 * 1024;

        static IEnumerable<byte[]> Streams(PdfDictionary dss, string key, DssBudget budget)
        {
            if (Resolve(dss.Elements[key]) is not PdfArray array)
                yield break;
            // Each stream once per kind of entry, inflated once whatever kinds list it, and every byte inflated counts against
            // the budget, also when the result is not used: otherwise one small stream that inflates to just over the limit,
            // referred to thousands of times, costs gigabytes of work. A stream listed under two kinds is read as both (a CRL
            // that is also listed as a certificate is still a CRL).
            // An OCSP response or CRL left unread for its size, or because the budget ran out, may be the one that revokes: the
            // DSS then no longer shows anything not revoked. (An unread certificate cannot revoke; at worst a chain is not
            // found.)
            bool revocationData = key is "/OCSPs" or "/CRLs";
            var listed = new HashSet<PdfDictionary>();
            foreach (var item in array.Elements)
            {
                if (Resolve(item) is not PdfDictionary { Stream: { } } stream || !listed.Add(stream))
                    continue;
                if (!budget.Decoded.TryGetValue(stream, out var decoded))
                {
                    if (budget.Left <= 0)
                    {
                        if (revocationData)
                            budget.Incomplete = true;
                        continue;
                    }
                    decoded = Decode(stream, Math.Min(MaxDssItem, budget.Left), out var inflated);
                    budget.Left -= Math.Max(inflated, decoded?.Length ?? 0);
                    budget.Decoded[stream] = decoded;
                }
                // Any OCSP response or CRL that is not read (too large, or a filter or parameters FreePDF does not read here)
                // may be the one that revokes.
                if (decoded == null && revocationData)
                    budget.Incomplete = true;
                if (decoded != null)
                    yield return decoded;
            }
        }

        sealed class DssBudget
        {
            internal int Left = MaxDssTotal;
            internal bool Incomplete;
            // The data of each stream read so far, null when it was not read. PdfDictionary compares by reference.
            internal readonly Dictionary<PdfDictionary, byte[]?> Decoded = new();
        }

        // The stream's data when it is unfiltered or plain Flate (what a DSS uses), inflated with a size limit; any other
        // filter, Flate with parameters, or data larger than the limit is not read. Inflated: how many bytes were produced,
        // also when it was too many.
        static byte[]? Decode(PdfDictionary stream, int limit, out int inflated)
        {
            inflated = 0;
            var raw = stream.Stream!.Value;
            var filter = Resolve(stream.Elements["/Filter"]);
            // A null filter, or an empty array of them, is none (ISO 32000-1 7.3.9).
            if (filter is PdfNull or PdfNullObject or PdfArray { Elements.Count: 0 })
                filter = null;
            if (filter == null)
                return raw.Length > limit ? null : raw;
            bool flate = NameValue(filter) == "/FlateDecode"
                         || filter is PdfArray { Elements.Count: 1 } single && NameValue(single.Elements[0]) == "/FlateDecode";
            // Parameters that change nothing (none, null, an empty dictionary, predictor 1) are plain Flate; predictors are
            // not read.
            var parameterItem = Resolve(stream.Elements["/DecodeParms"]);
            // The parameters of a one-filter array may be in a one-element array, and null means none.
            if (parameterItem is PdfArray { Elements.Count: 1 } oneParameter)
                parameterItem = Resolve(oneParameter.Elements[0]);
            if (parameterItem is PdfNull or PdfNullObject)
                parameterItem = null;
            // Parameters that change nothing: no predictor or predictor 1, with only the row description beside it.
            if (parameterItem is PdfDictionary parameters
                && (parameters.Elements.Keys.Any(k => k is not ("/Predictor" or "/Colors" or "/BitsPerComponent" or "/Columns"))
                    || parameters.Elements.ContainsKey("/Predictor") && Number(Resolve(parameters.Elements["/Predictor"])) != 1))
            {
                return null;
            }
            if (!flate || parameterItem is not (null or PdfDictionary) || raw.Length < 2)
                return null;
            try
            {
                // zlib: a two-byte header, then deflate data.
                using var input = new MemoryStream(raw, 2, raw.Length - 2, false);
                using var inflater = new System.IO.Compression.DeflateStream(input, System.IO.Compression.CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0)
                {
                    inflated += read;
                    if (output.Length + read > limit)
                        return null;
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return null;
            }
        }

        static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;
    }
}
