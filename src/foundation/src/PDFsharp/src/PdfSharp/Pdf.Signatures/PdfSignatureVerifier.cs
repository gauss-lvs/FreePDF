// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Signatures
{
    /// <summary>
    /// Checks the signatures and document time-stamps of a PDF file: that the bytes they cover are intact, who signed
    /// and when, whether the signer's chain ends at a trusted root, revocation, later changes, and the PAdES level
    /// (ISO 32000-2 12.8, ETSI EN 319 142-1, RFC 5652, RFC 3161, RFC 6960, RFC 5280). It reports facts and a technical
    /// status, not the legal effect of a signature; EU trusted lists and qualified status are not checked.
    /// </summary>
    public static class PdfSignatureVerifier
    {
        /// <summary>
        /// Checks every signature and document time-stamp of the file, in the order their fields are found. A file that
        /// cannot be opened throws; a signature that cannot be checked is reported as Indeterminate.
        /// </summary>
        public static async Task<IReadOnlyList<PdfSignatureVerification>> VerifyAsync(Stream file, PdfSignatureVerificationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, 81920, cancellationToken).ConfigureAwait(false);
            return await VerifyAsync(buffer.ToArray(), options, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Checks every signature and document time-stamp of the file, in the order their fields are found. A file that
        /// cannot be opened throws; a signature that cannot be checked is reported as Indeterminate.
        /// </summary>
        public static async Task<IReadOnlyList<PdfSignatureVerification>> VerifyAsync(byte[] file, PdfSignatureVerificationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));
            options ??= new PdfSignatureVerificationOptions();
            // The file and each earlier revision read on its own decode the same streams again: all of them together may
            // decode four times what one opening may.
            var budget = new Parser.SharedBudget(OpeningsPerVerification * Parser.StructuralBudget(file.Length));
            using var document = Open(file, file.Length, options.Password, budget);
            var context = new Context(file, document, options, budget, cancellationToken);
            try
            {
                return await VerifyAllAsync(context, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                foreach (var revision in context.Revisions)
                    revision.Dispose();
            }
        }

        static async Task<IReadOnlyList<PdfSignatureVerification>> VerifyAllAsync(Context context, CancellationToken cancellationToken)
        {
            // A complete answer or none: a list that left out signatures a later update removed could read as all valid.
            if (context.RevisionEnds.Count > context.Options.MaxRevisions)
                throw new InvalidOperationException($"The file has {context.RevisionEnds.Count} revisions (%%EOF markers), more than " +
                    $"MaxRevisions ({context.Options.MaxRevisions}); raise it to check this file.");
            // Throws as soon as discovery finds more than MaxSignatures.
            var signatures = AllSignatures(context);

            var results = new List<PdfSignatureVerification>();
            foreach (var signature in signatures)
            {
                var result = new PdfSignatureVerification
                {
                    FieldName = signature.Name,
                    SubFilter = NameOf(signature.Value, "/SubFilter").TrimStart('/'),
                    Revisions = context.RevisionEnds.Count,
                };
                try
                {
                    await CheckAsync(context, signature, result).ConfigureAwait(false);
                    if (signature.Removed)
                    {
                        result._reasons.Add("A later update removed this signature from the form.");
                        result.Status = PdfSignatureStatus.Invalid;
                        result.PadesLevel = PdfPadesLevel.None;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    result._reasons.Add($"The signature could not be checked: {ex.Message}");
                    result.Status = PdfSignatureStatus.Indeterminate;
                    result.PadesLevel = PdfPadesLevel.None;
                }
                results.Add(result);
            }

            // A later signature field that holds no intact signature (an empty value, a broken one) may cover what an
            // earlier signature signed: the earlier one is then not Valid.
            foreach (var result in results.Where(r => r.Status == PdfSignatureStatus.Valid))
            {
                if (results.Any(other => !other.Intact && (other.End == 0 || other.End > result.End)))
                {
                    result._reasons.Add("A later signature field holds no intact signature; it may cover what was signed.");
                    result.Status = PdfSignatureStatus.Indeterminate;
                    result.PadesLevel = PdfPadesLevel.None;
                }
            }

            // B-LTA: a valid document time-stamp in a later revision covers a DSS that holds the validation data. Each
            // time-stamp's revision is read once, for every signature it may lift, and let go before the next.
            var waiting = results.Where(r => r.PadesLevel == PdfPadesLevel.BaselineLT).ToList();
            foreach (var stampEnd in results.Where(s => s.Kind == PdfSignatureKind.DocumentTimeStamp && s.Status == PdfSignatureStatus.Valid)
                         .Select(s => s.End).Distinct().OrderBy(end => end))
            {
                var candidates = waiting.Where(r => stampEnd > r.End).ToList();
                if (candidates.Count == 0)
                    continue;
                if (CoveredDss(context, stampEnd) is not { Present: true } dss)
                    continue;
                foreach (var result in candidates)
                {
                    if (result.LongTermChains.All(c => DssCovers(dss, c, context.ValidationTime)))
                    {
                        result.PadesLevel = PdfPadesLevel.BaselineLTA;
                        waiting.Remove(result);
                    }
                }
                if (waiting.Count == 0)
                    break;
            }
            return results;
        }

        const int OpeningsPerVerification = 4;

        // A file, or its first bytes, opened for reading only, with its objects as parsed, on which later changes are
        // compared. Append mode, which reads the file as an update would leave it; Import mode for a file Append mode does
        // not take (the check of later changes then gives no answer), unless a limit refused it, which Import mode would
        // only reach again.
        static PdfDocument Open(byte[] file, int length, string? password, Parser.SharedBudget budget, bool keepParsedObjects = true)
        {
            var options = new PdfReaderOptions { KeepParsedObjects = keepParsedObjects, SharedOpeningBudget = budget };
            try
            {
                return PdfReader.Open(new MemoryStream(file, 0, length, false), password, PdfDocumentOpenMode.Append, options);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException && !Parser.IsLimitExceeded(ex))
            {
                // Whatever keeps a file from opening in Append mode (which prepares it for saving), read it as it is: a
                // revision that cannot be read hides the signatures in it.
                return PdfReader.Open(new MemoryStream(file, 0, length, false), password, PdfDocumentOpenMode.Import, options);
            }
        }

        sealed class Context
        {
            internal Context(byte[] file, PdfDocument document, PdfSignatureVerificationOptions options, Parser.SharedBudget budget,
                CancellationToken cancellationToken)
            {
                File = file;
                Document = document;
                Budget = budget;
                Options = options;
                CancellationToken = cancellationToken;
                ValidationTime = options.ValidationTime ?? DateTimeOffset.UtcNow;
                TrustedRoots = options.TrustedRoots?.ToList();
                RevisionEnds = RevisionEnds(file);
                Dss = ReadDss(document);
                Extra = options.Online?.ExtraCertificates?.ToList() ?? [];
                Fetcher = options.Revocation == PdfRevocationCheck.Online
                    ? new PdfDocumentSecurityStore.Fetcher(options.Online ?? new PdfValidationDataOptions(), cancellationToken)
                    : null;
            }

            internal byte[] File { get; }
            internal PdfDocument Document { get; }
            // What the file and its revisions read on their own may decode while they are opened, together.
            internal Parser.SharedBudget Budget { get; }
            internal PdfSignatureVerificationOptions Options { get; }
            internal CancellationToken CancellationToken { get; }
            internal DateTimeOffset ValidationTime { get; }
            internal List<X509Certificate2>? TrustedRoots { get; }
            internal List<int> RevisionEnds { get; }
            internal Dss Dss { get; }
            internal List<X509Certificate2> Extra { get; }
            internal PdfDocumentSecurityStore.Fetcher? Fetcher { get; }

            // Earlier revisions read on their own, whose dictionaries the results may still use; disposed at the end.
            internal List<PdfDocument> Revisions { get; } = [];
            readonly Dictionary<int, PdfDocument> _revisionsByEnd = new();

            // The file up to the end of a revision, read on its own once. Only the end of a revision (a %%EOF marker) is
            // read: a byte range may end anywhere, and copies of the file up to arbitrary points would cost without bound.
            internal PdfDocument Revision(int end)
            {
                if (!_revisionsByEnd.TryGetValue(end, out var revision))
                {
                    if (!RevisionEnds.Contains(end))
                        throw new InvalidOperationException("The signed bytes do not end at the end of a revision.");
                    revision = Open(File, end, Options.Password, Budget);
                    Keep(end, revision);
                }
                return revision;
            }

            // A revision read on its own that results will use, disposed at the end.
            internal void Keep(int end, PdfDocument revision)
            {
                _revisionsByEnd[end] = revision;
                Revisions.Add(revision);
            }


            // Where the objects of the file start, sorted, for the signature dictionary's boundary check.
            internal long[] ObjectPositions => _objectPositions ??= Document.IrefTable.AllReferences
                .Select(r => (long)r.Position).Where(p => p > 0).OrderBy(p => p).ToArray();
            long[]? _objectPositions;
        }

        static async Task CheckAsync(Context context, FoundSignature signature, PdfSignatureVerification result)
        {
            var value = signature.Value;
            result.Kind = NameOf(value, "/Type") == "/DocTimeStamp" ? PdfSignatureKind.DocumentTimeStamp
                : signature.CertificationLevel != null ? PdfSignatureKind.Certification
                : PdfSignatureKind.Approval;
            result.CertificationLevel = signature.CertificationLevel;
            try
            {
                result.ClaimedSigningTime = value.Elements.GetDateTime("/M");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result._reasons.Add("The /M signing time is not a PDF date.");
            }
            // Anything that keeps the status from Valid without making it Invalid.
            bool doubtful = false;

            // The byte range: from 0, one gap that is exactly this signature's /Contents.
            if (!ByteRange(context.File, value, out var covered, out var contents, out var end, out var cleanPadding, out var problem,
                    out var gapStart, out var gapEnd))
            {
                result._reasons.Add(problem);
                result.Status = PdfSignatureStatus.Invalid;
                return;
            }
            // A field in an object stream is compared with the signed revision read on its own, which is read only where a
            // revision ends, and compared only when both open in Append mode: otherwise unknown, not broken.
            if (signature.Field is { Position: <= 0 } && end < TrimmedLength(context.File) && !ComparableRevision(context, end))
            {
                result._reasons.Add("The signature field cannot be compared with the signed revision: it does not end at the end of a revision or does not open for comparison.");
                result.Status = PdfSignatureStatus.Indeterminate;
                return;
            }
            if (!InsideSignedObject(context, signature, gapStart, gapEnd, end, out problem))
            {
                result._reasons.Add(problem);
                result.Status = PdfSignatureStatus.Invalid;
                return;
            }
            result.End = end;
            if (!cleanPadding)
            {
                result._reasons.Add("The /Contents holds data after the signature, which the signature does not cover.");
                doubtful = true;
            }
            result.CoversWholeFile = end >= TrimmedLength(context.File);
            int revision = context.RevisionEnds.FindIndex(e => e >= end);
            result.Revision = revision < 0 ? context.RevisionEnds.Count : revision + 1;
            if (!context.RevisionEnds.Contains(end) && !result.CoversWholeFile)
            {
                result._reasons.Add("The byte range does not end at the end of a revision.");
                doubtful = true;
            }

            // Integrity and the signer; a time-stamp's time is only a candidate until its authority is checked.
            SignerInfo? signerInfo = null;
            SignedCms? cms = null;
            (DateTimeOffset Time, X509Certificate2 Authority, string HashOid, List<X509Certificate2> Certificates)? stamp = null;
            bool documentTimeStamp = result.Kind == PdfSignatureKind.DocumentTimeStamp || result.SubFilter == "ETSI.RFC3161";
            bool notCheckable = false;
            if (documentTimeStamp)
            {
                stamp = CheckDocumentTimeStamp(contents, covered, result, out notCheckable);
            }
            else if (result.SubFilter is "adbe.pkcs7.detached" or "ETSI.CAdES.detached" or "adbe.pkcs7.sha1")
            {
                (cms, signerInfo, stamp) = CheckCms(contents, covered, result, out notCheckable);
            }
            else
            {
                result._reasons.Add($"The /SubFilter {result.SubFilter} is not supported.");
                result.Status = PdfSignatureStatus.Indeterminate;
                return;
            }
            if (!result.Intact)
            {
                // Not checkable here (ML-DSA or SLH-DSA without .NET support) is neither intact nor broken.
                result.Status = notCheckable ? PdfSignatureStatus.Indeterminate : PdfSignatureStatus.Invalid;
                return;
            }
            var signer = result.Signer!;
            // A signature time-stamp that is there but cannot be verified is a claim without proof.
            if (stamp == null && signerInfo != null
                && signerInfo.UnsignedAttributes.Cast<CryptographicAttributeObject>().Any(a => a.Oid.Value == "1.2.840.113549.1.9.16.2.14"))
            {
                doubtful = true;
            }

            // Digests that no longer resist collisions.
            var digest = documentTimeStamp ? stamp?.HashOid : signerInfo?.DigestAlgorithm.Value;
            if (result.SubFilter == "adbe.pkcs7.sha1" || digest is "1.3.14.3.2.26" or "1.2.840.113549.2.5")
            {
                result._reasons.Add("The signature uses a weak digest (SHA-1 or MD5).");
                doubtful = true;
            }

            var available = new List<X509Certificate2>(context.Extra);
            available.AddRange(context.Dss.Certificates);
            if (cms != null)
                available.AddRange(cms.Certificates.Cast<X509Certificate2>());
            if (context.TrustedRoots != null)
                available.AddRange(context.TrustedRoots);
            if (stamp is { } withCertificates)
                available.AddRange(withCertificates.Certificates);

            // What the certificate may be used for.
            bool usable = documentTimeStamp ? IsTimeStampAuthority(signer, result) : IsSigningCertificate(signer, result);

            // The signing-certificate attribute (RFC 5035) must name the signer when it is there; PAdES requires it.
            var binding = signerInfo == null ? CertificateBinding.Absent : SigningCertificateBinding(signerInfo, signer, result);
            bool bindingBroken = binding == CertificateBinding.Mismatch;
            if (binding == CertificateBinding.Unreadable
                || (binding == CertificateBinding.Absent && result.SubFilter == "ETSI.CAdES.detached"))
            {
                if (binding == CertificateBinding.Absent)
                    result._reasons.Add("A PAdES signature needs the signing-certificate-v2 attribute; it has none.");
                doubtful = true;
            }

            // The signature time-stamp counts only when its authority is a trusted time-stamp authority at the token's time,
            // its digest is strong, and (when revocation is checked) its authority's chain was not revoked then.
            List<X509Certificate2>? stampChain = null;
            if (!documentTimeStamp && stamp is { } candidate)
            {
                var authority = BuildChain(candidate.Authority, available, context.TrustedRoots, candidate.Time);
                string? stampProblem = null;
                if (!(authority.Trusted && authority.ValidNow && IsTimeStampAuthority(candidate.Authority, result)))
                    stampProblem = "its authority is not a trusted time-stamp authority" + (authority.Problem != null ? $" ({authority.Problem})" : "");
                else if (candidate.HashOid is "1.3.14.3.2.26" or "1.2.840.113549.2.5")
                    stampProblem = "it uses a weak digest (SHA-1 or MD5)";
                else if (context.Options.Revocation != PdfRevocationCheck.None)
                {
                    var authorityRevocation = await ChainRevocationAsync(context, authority.Chain, candidate.Time, false, result, authority: true).ConfigureAwait(false);
                    if (authorityRevocation == PdfRevocationStatus.Revoked)
                        stampProblem = "its authority's certificate was revoked";
                    else if (authorityRevocation == PdfRevocationStatus.Unknown)
                        stampProblem = "there is no usable revocation data for its authority's chain";
                }
                if (stampProblem == null)
                {
                    result.TimeStampTime = candidate.Time;
                    result.TimeStampAuthority = candidate.Authority;
                    stampChain = authority.Chain;
                }
                else
                {
                    result._reasons.Add($"The signature time-stamp is not used: {stampProblem}.");
                    doubtful = true;
                }
            }
            else if (documentTimeStamp && stamp is { } token)
            {
                result.TimeStampTime = token.Time;
                result.TimeStampAuthority = token.Authority;
            }

            // The chain at the validation time; for a signature, else at its trusted time-stamp, which proves it existed then.
            var (chain, trusted, chainProblem, validNow) = BuildChain(signer, available, context.TrustedRoots, context.ValidationTime);
            if (!validNow && !documentTimeStamp && result.TimeStampTime is { } stampTime)
            {
                var atStamp = BuildChain(signer, available, context.TrustedRoots, stampTime);
                if (atStamp.ValidNow)
                {
                    (chain, trusted, chainProblem, validNow) = atStamp;
                    result._reasons.Add($"The certificate is not valid at the validation time; it was at the time-stamp ({stampTime:u}).");
                }
            }
            if (!validNow)
                result._reasons.Add($"The certificate is not valid at {(result.TimeStampTime ?? context.ValidationTime):u}.");
            result.Chain = chain;
            result.Trusted = trusted && validNow && usable;
            if (chainProblem != null)
                result._reasons.Add(chainProblem);

            // Revocation below the roots: the signer's chain at the time its time-stamp proves; a document time-stamp, and
            // a signature without one, at the validation time.
            bool proven = !documentTimeStamp && result.TimeStampTime != null;
            var bestTime = proven ? result.TimeStampTime!.Value : context.ValidationTime;
            if (context.Options.Revocation != PdfRevocationCheck.None)
                result.Revocation = await ChainRevocationAsync(context, chain, bestTime, proven, result, authority: documentTimeStamp).ConfigureAwait(false);

            // Later revisions: what the signature's permissions forbid, or what changes the signed content.
            if (!result.CoversWholeFile)
            {
                var (forbidden, unexpected, laterProblem) = LaterChanges(context, end);
                result.ForbiddenChange = forbidden;
                result.UnexpectedChange = unexpected;
                if (forbidden != null)
                    result._reasons.Add($"A later update makes a change the signatures forbid: {forbidden}.");
                if (unexpected != null)
                    result._reasons.Add($"A later update changes more than form fields, signatures and validation data: {unexpected}.");
                if (laterProblem != null)
                {
                    result._reasons.Add(laterProblem);
                    doubtful = true;
                }
            }

            result.Status = result.ForbiddenChange != null || result.Revocation == PdfRevocationStatus.Revoked || bindingBroken
                ? PdfSignatureStatus.Invalid
                : result.Trusted && result.Revocation != PdfRevocationStatus.Unknown && !doubtful && result.UnexpectedChange == null
                    ? PdfSignatureStatus.Valid
                    : PdfSignatureStatus.Indeterminate;

            // The PAdES level of a valid signature. B-LT needs the DSS alone to hold the chains and their revocation data;
            // B-LTA is decided once the document time-stamps are known.
            if (result.Status != PdfSignatureStatus.Valid || result.SubFilter != "ETSI.CAdES.detached" || binding != CertificateBinding.Matches)
                return;
            result.PadesLevel = PdfPadesLevel.BaselineB;
            if (result.TimeStampTime is not { } signedAt || stampChain == null)
                return;
            result.PadesLevel = PdfPadesLevel.BaselineT;
            result.LongTermChains = [(chain, bestTime, true, false), (stampChain, signedAt, false, true)];
            if (context.Dss.Present && result.LongTermChains.All(c => DssCovers(context.Dss, c, context.ValidationTime)))
                result.PadesLevel = PdfPadesLevel.BaselineLT;
        }

        // The DSS holds every certificate of the chain and revocation data that shows it not revoked at the time.
        static bool DssCovers(Dss dss, (List<X509Certificate2> Chain, DateTimeOffset Time, bool Proven, bool Authority) chain, DateTimeOffset validationTime)
            => chain.Chain.All(dss.Holds)
               && DssRevocation(chain.Chain, dss, chain.Time, chain.Proven, validationTime, chain.Authority) == PdfRevocationStatus.Good;

        // The DSS of the revision a document time-stamp covers; null when that is not the end of a revision or not readable.
        static Dss? CoveredDss(Context context, int stampEnd)
        {
            if (!context.RevisionEnds.Contains(stampEnd))
                return null;
            try
            {
                using var revision = Open(context.File, stampEnd, context.Options.Password, context.Budget, keepParsedObjects: false);
                return ReadDss(revision);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                return null;
            }
        }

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

        // ===== CMS signatures =====

        // notCheckable: the signature is in an algorithm this platform cannot check (see PostQuantumSupport).
        static (SignedCms? Cms, SignerInfo? SignerInfo, (DateTimeOffset, X509Certificate2, string, List<X509Certificate2>)? Stamp) CheckCms(byte[] contents,
            byte[] covered, PdfSignatureVerification result, out bool notCheckable)
        {
            notCheckable = false;
            SignedCms cms;
            try
            {
                if (result.SubFilter == "adbe.pkcs7.sha1")
                {
                    // The CMS signs the SHA-1 digest of the covered bytes as its encapsulated content.
                    cms = new SignedCms();
                    cms.Decode(contents);
                    if (!cms.ContentInfo.Content.AsSpan().SequenceEqual(Hash(HashAlgorithmName.SHA1, covered)))
                    {
                        result._reasons.Add("The signed SHA-1 digest does not match the covered bytes.");
                        return (cms, null, null);
                    }
                }
                else
                {
                    cms = new SignedCms(new ContentInfo(covered), detached: true);
                    cms.Decode(contents);
                }
            }
            catch (CryptographicException ex)
            {
                result._reasons.Add($"The signature is not a CMS SignedData FreePDF can read: {ex.Message}");
                return (null, null, null);
            }
            if (cms.SignerInfos.Count != 1)
            {
                result._reasons.Add($"The CMS has {cms.SignerInfos.Count} signers; PDF signatures have one.");
                return (cms, null, null);
            }
            var signerInfo = cms.SignerInfos[0];
            result.Signer = signerInfo.Certificate;
            if (result.Signer == null)
            {
                result._reasons.Add("The signer's certificate is not in the CMS.");
                return (cms, signerInfo, null);
            }
            // A mismatch fails the signature whether or not this platform can check its algorithm.
            if (AlgorithmProtectionMismatch(contents, "The signature") is { } mismatch)
            {
                result._reasons.Add(mismatch);
                return (cms, signerInfo, null);
            }
            if (PostQuantumSupport.MissingAlgorithm(SignerSignatureAlgorithm(contents)) is { } missing)
            {
                result._reasons.Add(NotCheckableReason("The signature", missing));
                notCheckable = true;
                return (cms, signerInfo, null);
            }
            try
            {
                // The message digest over the covered bytes and the signature with the signer's key.
                signerInfo.CheckSignature(verifySignatureOnly: true);
                result.Intact = true;
            }
            catch (CryptographicException ex)
            {
                result._reasons.Add($"The signature does not verify over the covered bytes: {ex.Message}");
                return (cms, signerInfo, null);
            }
            catch (PlatformNotSupportedException ex)
            {
                result._reasons.Add($"The signature cannot be checked on this platform: {ex.Message}");
                notCheckable = true;
                return (cms, signerInfo, null);
            }
            return (cms, signerInfo, SignatureTimeStamp(signerInfo, result));
        }

        // The signature time-stamp (RFC 3161 token over the signature value), when there is one and it verifies.
        static (DateTimeOffset, X509Certificate2, string, List<X509Certificate2>)? SignatureTimeStamp(SignerInfo signerInfo, PdfSignatureVerification result)
        {
            var attribute = signerInfo.UnsignedAttributes.Cast<CryptographicAttributeObject>()
                .FirstOrDefault(a => a.Oid.Value == "1.2.840.113549.1.9.16.2.14");
            if (attribute == null || attribute.Values.Count == 0)
                return null;
#if NET8_0_OR_GREATER
            try
            {
                if (AlgorithmProtectionMismatch(attribute.Values[0].RawData, "The signature time-stamp") is { } mismatch)
                {
                    result._reasons.Add(mismatch);
                    return null;
                }
                if (TokenAlgorithmMissing(attribute.Values[0].RawData) is { } missing)
                {
                    result._reasons.Add(NotCheckableReason("The signature time-stamp", missing));
                    return null;
                }
                if (!Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out var token, out _))
                {
                    result._reasons.Add("The signature time-stamp is not an RFC 3161 token.");
                    return null;
                }
                if (!token.VerifySignatureForSignerInfo(signerInfo, out var authority) || authority == null)
                {
                    result._reasons.Add("The signature time-stamp does not verify against the signature.");
                    return null;
                }
                return (token.TokenInfo.Timestamp, authority, token.TokenInfo.HashAlgorithmId.Value ?? "",
                    token.AsSignedCms().Certificates.Cast<X509Certificate2>().ToList());
            }
            catch (CryptographicException ex)
            {
                result._reasons.Add($"The signature time-stamp cannot be read: {ex.Message}");
                return null;
            }
            catch (PlatformNotSupportedException ex)
            {
                result._reasons.Add($"The signature time-stamp cannot be checked on this platform: {ex.Message}");
                return null;
            }
#else
            result._reasons.Add("Time-stamps are checked on .NET 8 or later only.");
            return null;
#endif
        }

        static (DateTimeOffset, X509Certificate2, string, List<X509Certificate2>)? CheckDocumentTimeStamp(byte[] contents, byte[] covered,
            PdfSignatureVerification result, out bool notCheckable)
        {
            notCheckable = false;
#if NET8_0_OR_GREATER
            try
            {
                if (AlgorithmProtectionMismatch(contents, "The document time-stamp") is { } mismatch)
                {
                    result._reasons.Add(mismatch);
                    return null;
                }
                if (TokenAlgorithmMissing(contents) is { } missing)
                {
                    result._reasons.Add(NotCheckableReason("The document time-stamp", missing));
                    notCheckable = true;
                    return null;
                }
                if (!Rfc3161TimestampToken.TryDecode(contents, out var token, out _))
                {
                    result._reasons.Add("The document time-stamp is not an RFC 3161 token.");
                    return null;
                }
                if (!token.VerifySignatureForData(covered, out var authority) || authority == null)
                {
                    result._reasons.Add("The document time-stamp does not match the covered bytes.");
                    return null;
                }
                result.Intact = true;
                result.Signer = authority;
                return (token.TokenInfo.Timestamp, authority, token.TokenInfo.HashAlgorithmId.Value ?? "",
                    token.AsSignedCms().Certificates.Cast<X509Certificate2>().ToList());
            }
            catch (CryptographicException ex)
            {
                result._reasons.Add($"The document time-stamp cannot be read: {ex.Message}");
                return null;
            }
            catch (PlatformNotSupportedException ex)
            {
                result._reasons.Add($"The document time-stamp cannot be checked on this platform: {ex.Message}");
                notCheckable = true;
                return null;
            }
#else
            result._reasons.Add("Document time-stamps are checked on .NET 8 or later only.");
            notCheckable = true;
            return null;
#endif
        }

        // "ML-DSA" or "SLH-DSA" when an RFC 3161 token is signed with one this platform cannot check; .NET then fails in
        // Rfc3161TimestampToken.TryDecode already.
        static string? TokenAlgorithmMissing(byte[] token) => PostQuantumSupport.MissingAlgorithm(SignerSignatureAlgorithm(token));

        // The signatureAlgorithm OID of the first SignerInfo of a CMS SignedData; null when the bytes are not one.
        static string? SignerSignatureAlgorithm(byte[] contentInfo)
        {
            if (ReadSignerInfo(contentInfo) is not { } signerInfo)
                return null;
            try
            {
                return new AsnReader(signerInfo.Signature, AsnEncodingRules.BER).ReadSequence().ReadObjectIdentifier();
            }
            catch (AsnContentException)
            {
                return null;
            }
        }

        // The encoded digestAlgorithm, signedAttrs (null when there are none) and signatureAlgorithm of the first
        // SignerInfo of a CMS SignedData (RFC 5652 5.1, 5.3), read from its bytes (SignerInfo.SignatureAlgorithm is not in
        // netstandard2.0); null when the bytes are not one.
        static (ReadOnlyMemory<byte> Digest, ReadOnlyMemory<byte>? SignedAttributes, ReadOnlyMemory<byte> Signature)? ReadSignerInfo(byte[] contentInfo)
        {
            try
            {
                var outer = new AsnReader(contentInfo, AsnEncodingRules.BER, new AsnReaderOptions { SkipSetSortOrderVerification = true }).ReadSequence();
                outer.ReadObjectIdentifier();
                var signedData = outer.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
                signedData.ReadInteger();                                       // version
                signedData.ReadSetOf();                                         // digestAlgorithms
                signedData.ReadSequence();                                      // encapContentInfo
                while (signedData.HasData && signedData.PeekTag().TagClass == TagClass.ContextSpecific)
                    signedData.ReadEncodedValue();                              // certificates [0], crls [1]
                var signerInfo = signedData.ReadSetOf().ReadSequence();
                signerInfo.ReadInteger();                                       // version
                signerInfo.ReadEncodedValue();                                  // sid
                var digest = signerInfo.ReadEncodedValue();
                ReadOnlyMemory<byte>? signedAttributes = null;
                if (signerInfo.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    signedAttributes = signerInfo.ReadEncodedValue();
                return (digest, signedAttributes, signerInfo.ReadEncodedValue());
            }
            catch (AsnContentException)
            {
                return null;
            }
        }

        // id-aa-CMSAlgorithmProtection (RFC 6211).
        const string AlgorithmProtectionOid = "1.2.840.113549.1.9.52";

        // The CMSAlgorithmProtection attribute a SignerInfo signs (RFC 6211): when there is one, its digest and signature
        // algorithms must be the SignerInfo's own, or the signature fails (3.1). Null when there is none or it matches;
        // otherwise the reason, which starts with what, for example "The signature".
        static string? AlgorithmProtectionMismatch(byte[] contentInfo, string what)
        {
            if (ReadSignerInfo(contentInfo) is not { SignedAttributes: { } signedAttributes } signerInfo)
                return null;
            try
            {
                var values = new List<ReadOnlyMemory<byte>>();
                int instances = 0;
                var attributes = new AsnReader(signedAttributes, AsnEncodingRules.BER).ReadSetOf(new Asn1Tag(TagClass.ContextSpecific, 0));
                while (attributes.HasData)
                {
                    var attribute = attributes.ReadSequence();
                    if (attribute.ReadObjectIdentifier() != AlgorithmProtectionOid)
                        continue;
                    instances++;
                    var set = attribute.ReadSetOf();
                    while (set.HasData)
                        values.Add(set.ReadEncodedValue());
                }
                if (instances == 0)
                    return null;
                // One attribute with one value (RFC 6211 2).
                if (instances > 1)
                    return $"{what} has {instances} CMSAlgorithmProtection attributes; RFC 6211 allows one.";
                if (values.Count != 1)
                    return $"{what} has {values.Count} CMSAlgorithmProtection values; RFC 6211 allows one.";

                var protection = new AsnReader(values[0], AsnEncodingRules.BER).ReadSequence();
                var digest = AlgorithmKey(new AsnReader(signerInfo.Digest, AsnEncodingRules.BER).ReadSequence());
                if (AlgorithmKey(protection.ReadSequence()) != digest)
                    return $"{what}'s CMSAlgorithmProtection attribute names another digest algorithm than its SignerInfo (RFC 6211).";
                // signatureAlgorithm [1], and no macAlgorithm [2]: that one is for AuthenticatedData.
                var signatureTag = new Asn1Tag(TagClass.ContextSpecific, 1);
                var signature = AlgorithmKey(new AsnReader(signerInfo.Signature, AsnEncodingRules.BER).ReadSequence());
                if (!protection.HasData || !protection.PeekTag().HasSameClassAndValue(signatureTag)
                    || AlgorithmKey(protection.ReadSequence(signatureTag)) != signature || protection.HasData)
                {
                    return $"{what}'s CMSAlgorithmProtection attribute names another signature algorithm than its SignerInfo (RFC 6211).";
                }
                return null;
            }
            catch (AsnContentException)
            {
                return $"{what}'s CMSAlgorithmProtection attribute cannot be read.";
            }
        }

        // The contents of an AlgorithmIdentifier as a key that is the same for the same algorithm (RFC 6211 3):
        // - NULL parameters count as none: RFC 6211 leaves that to the implementer, and RFC 3370 allows both for digests.
        // - RSASSA-PSS parameters count with their defaults filled in: a default field compares as identical whether it is
        //   written out or not.
        // - Other parameters compare by their encoded bytes.
        // Parameters are read as identifiers only where RSASSA-PSS puts them (RSASSA-PSS, then MGF1, then a hash), so a
        // crafted nesting cannot recurse deeper than that.
        static string AlgorithmKey(AsnReader identifier, int depth = 0)
        {
            var oid = identifier.ReadObjectIdentifier();
            string parameters = "";
            if (identifier.HasData && identifier.PeekTag().HasSameClassAndValue(Asn1Tag.Null))
                identifier.ReadNull();
            else if (identifier.HasData && depth == 0 && oid == "1.2.840.113549.1.1.10")
                parameters = PssKey(identifier.ReadSequence());
            else if (identifier.HasData && depth == 1 && oid == "1.2.840.113549.1.1.8")
                parameters = AlgorithmKey(identifier.ReadSequence(), 2);       // MGF1: the hash's AlgorithmIdentifier
            else if (identifier.HasData)
                parameters = BitConverter.ToString(identifier.ReadEncodedValue().ToArray());
            identifier.ThrowIfNotEmpty();
            return parameters.Length == 0 ? oid : $"{oid}({parameters})";
        }

        // RSASSA-PSS-params (RFC 4055 3.1) with the defaults of the fields it leaves out: hashAlgorithm [0] SHA-1,
        // maskGenAlgorithm [1] MGF1 with SHA-1, saltLength [2] 20, trailerField [3] 1.
        static string PssKey(AsnReader fields)
        {
            var values = new[] { "1.3.14.3.2.26", "1.2.840.113549.1.1.8(1.3.14.3.2.26)", "14", "01" };
            for (int field = 0; field < values.Length; field++)
            {
                var tag = new Asn1Tag(TagClass.ContextSpecific, field, isConstructed: true);
                if (!fields.HasData || fields.PeekTag() != tag)
                    continue;
                var value = fields.ReadSequence(tag);
                if (field < 2)
                    values[field] = AlgorithmKey(value.ReadSequence(), 1);
                else
                    values[field] = BitConverter.ToString(value.ReadIntegerBytes().ToArray());
                value.ThrowIfNotEmpty();
            }
            fields.ThrowIfNotEmpty();
            return string.Join(",", values);
        }

        static string NotCheckableReason(string what, string algorithm)
            => $"{what} is made with {algorithm}, which .NET does not check on this platform (it needs .NET 10 with OpenSSL 3.5 or later, "
               + (algorithm == "ML-DSA" ? "or Windows with ML-DSA in CNG)." : "on Linux).");

        enum CertificateBinding { Absent, Matches, Mismatch, Unreadable }

        // signing-certificate-v2 (RFC 5035) and signing-certificate (RFC 2634): the first ESSCertID of each must be the
        // signer's; one that names another certificate makes the binding a mismatch whatever the others say.
        static CertificateBinding SigningCertificateBinding(SignerInfo signerInfo, X509Certificate2 signer, PdfSignatureVerification result)
        {
            var binding = CertificateBinding.Absent;
            foreach (CryptographicAttributeObject attribute in signerInfo.SignedAttributes)
            {
                bool v2 = attribute.Oid.Value == "1.2.840.113549.1.9.16.2.47";
                if (!v2 && attribute.Oid.Value != "1.2.840.113549.1.9.16.2.12")
                    continue;
                try
                {
                    if (attribute.Values.Count != 1)
                        throw new AsnContentException();
                    var certId = new AsnReader(attribute.Values[0].RawData, AsnEncodingRules.DER).ReadSequence().ReadSequence().ReadSequence();
                    HashAlgorithmName? algorithm = HashAlgorithmName.SHA1;
                    if (v2)
                    {
                        algorithm = HashAlgorithmName.SHA256;
                        if (certId.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
                            algorithm = HashFromOid(certId.ReadSequence().ReadObjectIdentifier());
                    }
                    if (algorithm is not { } hash)
                    {
                        result._reasons.Add("The signing-certificate attribute uses an unknown hash.");
                        return CertificateBinding.Unreadable;
                    }
                    if (!Hash(hash, signer.RawData).AsSpan().SequenceEqual(certId.ReadOctetString()))
                    {
                        result._reasons.Add("The signing-certificate attribute names another certificate than the signer's.");
                        return CertificateBinding.Mismatch;
                    }
                    binding = CertificateBinding.Matches;
                }
                catch (AsnContentException)
                {
                    result._reasons.Add("The signing-certificate attribute cannot be read.");
                    return CertificateBinding.Unreadable;
                }
            }
            return binding;
        }

        // ===== Certificates =====

        const string TimeStampingUsage = "1.3.6.1.5.5.7.3.8";
        const string OcspSigningUsage = "1.3.6.1.5.5.7.3.9";

        // A certificate for signing documents: digital signature or non-repudiation when key usage is given, and not one
        // whose extended key usages are only for TLS servers, code, time-stamps or OCSP.
        static bool IsSigningCertificate(X509Certificate2 certificate, PdfSignatureVerification result)
        {
            if (certificate.Extensions["2.5.29.15"] is X509KeyUsageExtension usage
                && (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0)
            {
                result._reasons.Add("The signer's certificate is not for digital signatures (key usage).");
                return false;
            }
            if (certificate.Extensions["2.5.29.37"] is X509EnhancedKeyUsageExtension extended)
            {
                var purposes = extended.EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value).ToList();
                string[] otherPurposes = ["1.3.6.1.5.5.7.3.1", "1.3.6.1.5.5.7.3.3", TimeStampingUsage, OcspSigningUsage];
                if (purposes.Count > 0 && purposes.All(p => otherPurposes.Contains(p)))
                {
                    result._reasons.Add("The signer's certificate is for other purposes (extended key usage).");
                    return false;
                }
            }
            return true;
        }

        // RFC 3161 2.3: a time-stamp authority's certificate has the timeStamping extended key usage.
        static bool IsTimeStampAuthority(X509Certificate2 certificate, PdfSignatureVerification result)
        {
            if (certificate.Extensions["2.5.29.37"] is X509EnhancedKeyUsageExtension extended
                && extended.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == TimeStampingUsage))
            {
                return true;
            }
            result._reasons.Add($"'{certificate.Subject}' is not a time-stamp authority's certificate (no timeStamping extended key usage).");
            return false;
        }

        // The chain from the certificate up, whether its root is trusted, and whether it is valid at the time.
        static (List<X509Certificate2> Chain, bool Trusted, string? Problem, bool ValidNow) BuildChain(X509Certificate2 leaf,
            List<X509Certificate2> available, List<X509Certificate2>? trustedRoots, DateTimeOffset time)
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationTime = time.UtcDateTime;
#if NET5_0_OR_GREATER
            chain.ChainPolicy.DisableCertificateDownloads = true;
            if (trustedRoots != null)
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                foreach (var trustedRoot in trustedRoots)
                    chain.ChainPolicy.CustomTrustStore.Add(trustedRoot);
            }
#else
            if (trustedRoots != null)
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
#endif
            foreach (var certificate in available)
                chain.ChainPolicy.ExtraStore.Add(certificate);
            bool built = chain.Build(leaf);
            var elements = chain.ChainElements.Cast<X509ChainElement>().Select(e => PdfDocumentSecurityStore.LoadCertificate(e.Certificate.RawData)).ToList();
            var flags = chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status);
            bool timeValid = (flags & X509ChainStatusFlags.NotTimeValid) == 0;
#if !NET5_0_OR_GREATER
            // Without custom root trust, the root must be one of the given ones.
            var root = elements.LastOrDefault();
            if (trustedRoots != null && root != null && !trustedRoots.Any(r => r.Thumbprint == root.Thumbprint))
                return (elements, false, "The chain does not end at one of the trusted roots.", timeValid);
            if (trustedRoots != null)
                flags &= ~X509ChainStatusFlags.UntrustedRoot;
#endif
            var other = flags & ~X509ChainStatusFlags.NotTimeValid;
            if (other == X509ChainStatusFlags.NoError && (built || !timeValid))
                return (elements, true, null, timeValid);
            var problems = string.Join("; ", chain.ChainStatus.Where(s => s.Status != X509ChainStatusFlags.NotTimeValid)
                .Select(s => s.StatusInformation.Trim()).Where(s => s.Length > 0).Distinct());
            return (elements, false, $"The certificate chain is not trusted: {(problems.Length > 0 ? problems : other.ToString())}.", timeValid);
        }

        // The issuer's signature on a certificate: its tbsCertificate, signatureAlgorithm and signatureValue.
        static bool IsSignedBy(X509Certificate2 certificate, X509Certificate2 issuer)
        {
            try
            {
                var outer = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
                var tbs = outer.ReadEncodedValue().ToArray();
                var algorithm = ReadSignatureAlgorithm(outer);
                var signature = outer.ReadBitString(out _);
                return certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData)
                       && VerifySignature(issuer, algorithm, tbs, signature);
            }
            catch (AsnContentException)
            {
                return false;
            }
        }

        // ===== Revocation =====

        // The revocation status of a chain below its root from the DSS alone; the problems go to the result when given.
        static PdfRevocationStatus DssRevocation(List<X509Certificate2> chain, Dss dss, DateTimeOffset bestTime, bool proven,
            DateTimeOffset validationTime, bool authority)
        {
            var status = PdfRevocationStatus.Good;
            for (int index = 0; index + 1 < chain.Count; index++)
            {
                var found = Revocation(chain[index], chain[index + 1], dss.OcspResponses, dss.Crls, dss.Certificates, bestTime, proven, validationTime, authority,
                    ca: index > 0);
                if (found.Status == PdfRevocationStatus.Revoked)
                    return PdfRevocationStatus.Revoked;
                if (found.Status == PdfRevocationStatus.Unknown || dss.Incomplete)
                    status = PdfRevocationStatus.Unknown;
            }
            return status;
        }

        // The revocation status of a chain below its root: from the DSS, and for Online also from the responders and CRLs
        // the certificates name when the DSS does not settle it; all answers are weighed together.
        static async Task<PdfRevocationStatus> ChainRevocationAsync(Context context, List<X509Certificate2> chain, DateTimeOffset bestTime,
            bool proven, PdfSignatureVerification result, bool authority)
        {
            var status = PdfRevocationStatus.Good;
            for (int index = 0; index + 1 < chain.Count; index++)
            {
                var certificate = chain[index];
                var issuer = chain[index + 1];
                bool ca = index > 0;
                var ocsps = new List<byte[]>(context.Dss.OcspResponses);
                var crls = new List<byte[]>(context.Dss.Crls);
                var found = Revocation(certificate, issuer, ocsps, crls, context.Dss.Certificates, bestTime, proven, context.ValidationTime, authority, ca,
                    out var dssUnusable, out bool current);
                // Data the DSS holds beyond what is read could revoke the certificate: not revoked is not shown.
                if (found.Status == PdfRevocationStatus.Good && context.Dss.Incomplete)
                    found = (PdfRevocationStatus.Unknown, "The DSS holds OCSP responses or CRLs that are not read (beyond the 64 MiB read in all, " +
                        "or stored in a form FreePDF does not read); what was not read could revoke the certificate.");
                // A time-stamp authority's tokens are void once its key is compromised, whenever that comes to light
                // (see Answers). DSS data that has run out shows the authority good when it was issued and no later, so
                // for an authority's chain the issuers are asked then as well.
                bool ask = found.Status == PdfRevocationStatus.Unknown || (authority && found.Status == PdfRevocationStatus.Good && !current);
                if (ask && context.Fetcher is { } fetcher)
                {
                    var fetchedOcsps = new List<byte[]>();
                    var fetchedCrls = new List<byte[]>();
                    bool askCrls = true;
                    if (await fetcher.OcspAsync(certificate, issuer).ConfigureAwait(false) is { } ocsp)
                    {
                        fetchedOcsps.Add(ocsp.Response);
                        // An OCSP answer that cannot be checked (a signature algorithm FreePDF does not verify, a
                        // responder certificate it does not accept) says nothing, and one that is not from after the
                        // signature's time does not settle it: the CRL may, as when the responder gives no answer.
                        // This is judged on the fetched answer alone, before the DSS's data is weighed in: old data
                        // there must not make an answer that says nothing look like enough.
                        askCrls = Revocation(certificate, issuer, fetchedOcsps, [], context.Dss.Certificates, bestTime, proven, context.ValidationTime,
                            authority, ca).Status == PdfRevocationStatus.Unknown;
                    }
                    if (askCrls)
                        fetchedCrls.AddRange(await fetcher.CrlsAsync(certificate).ConfigureAwait(false));
                    // From an incomplete DSS only a revocation counts (it would have shown above): what it holds cannot
                    // show the certificate not revoked, so only what was fetched can.
                    if (!context.Dss.Incomplete)
                    {
                        fetchedOcsps.AddRange(ocsps);
                        fetchedCrls.AddRange(crls);
                    }
                    found = Revocation(certificate, issuer, fetchedOcsps, fetchedCrls, context.Dss.Certificates, bestTime, proven, context.ValidationTime, authority, ca);
                    // What the DSS holds that could revoke the certificate but cannot be used still counts when the DSS's own
                    // data is left out above: a fetched answer must not lift it.
                    if (found.Status == PdfRevocationStatus.Good && dssUnusable != null)
                        found = Unusable(certificate, dssUnusable);
                    result._reasons.AddRange(fetcher.Problems);
                    fetcher.Problems.Clear();
                }
                if (found.Problem != null)
                    result._reasons.Add(found.Problem);
                if (found.Status == PdfRevocationStatus.Revoked)
                    return PdfRevocationStatus.Revoked;
                if (found.Status == PdfRevocationStatus.Unknown)
                    status = PdfRevocationStatus.Unknown;
            }
            return status;
        }

        // Revocation reasons (RFC 5280 5.3.1) that do not put a time-stamp authority's earlier tokens in doubt (RFC 3161 4):
        // unspecified (given explicitly), affiliationChanged, superseded, cessationOfOperation. No reason at all counts as
        // compromise.
        static readonly int[] RetirementReasons = [0, 3, 4, 5];

        // The status of one certificate from every verified OCSP response and CRL about it: revoked at or before the best
        // signature time wins; otherwise good when one shows the certificate not revoked then. Data shows that when it
        // was issued at or after that time, or when its validity window covers the validation time. The window counts
        // for a time that no time-stamp proves (the validation time itself), and for a CA certificate also when a
        // time-stamp proves the time: a CA's status comes from its issuer's CRL, which a root publishes a few times a
        // year, so a CRL from after the signature would leave every new signature Unknown until the next one. The
        // signer's own certificate needs data from after a proven time. For a time-stamp authority's chain, a revocation
        // for compromise or for no stated reason counts whenever it happened: a compromised key can date tokens as it
        // likes.
        // known: certificates from the DSS, among which a delegated OCSP responder's may be when its response leaves it out.
        // ca: the certificate is not the first of its chain (the signer's, or the authority's).
        static (PdfRevocationStatus Status, string? Problem) Revocation(X509Certificate2 certificate, X509Certificate2 issuer,
            List<byte[]> ocspResponses, List<byte[]> crls, List<X509Certificate2> known, DateTimeOffset bestTime, bool proven,
            DateTimeOffset validationTime, bool authority, bool ca)
            => Revocation(certificate, issuer, ocspResponses, crls, known, bestTime, proven, validationTime, authority, ca, out _, out _);

        // unusable: an OCSP response or CRL that FreePDF cannot use but that could revoke the certificate. It leaves only a
        // revocation shown: not revoked becomes Unknown.
        // current: the certificate is shown good by data whose validity window covers the validation time.
        static (PdfRevocationStatus Status, string? Problem) Revocation(X509Certificate2 certificate, X509Certificate2 issuer,
            List<byte[]> ocspResponses, List<byte[]> crls, List<X509Certificate2> known, DateTimeOffset bestTime, bool proven,
            DateTimeOffset validationTime, bool authority, bool ca, out string? unusable, out bool current)
        {
            var found = Answers(certificate, issuer, ocspResponses, crls, known, bestTime, proven, validationTime, authority, ca, out unusable, out current);
            if (found.Status == PdfRevocationStatus.Good && unusable != null)
                return Unusable(certificate, unusable);
            return found;
        }

        static (PdfRevocationStatus Status, string? Problem) Unusable(X509Certificate2 certificate, string unusable)
            => (PdfRevocationStatus.Unknown, $"The validation data holds {unusable} that FreePDF cannot use and that could revoke '{certificate.Subject}'.");

        static (PdfRevocationStatus Status, string? Problem) Answers(X509Certificate2 certificate, X509Certificate2 issuer,
            List<byte[]> ocspResponses, List<byte[]> crls, List<X509Certificate2> known, DateTimeOffset bestTime, bool proven,
            DateTimeOffset validationTime, bool authority, bool ca, out string? unusable, out bool current)
        {
            unusable = null;
            current = false;
            // A revocation that cannot be checked counts as Revocation weighs a checked one: at or before the best signature
            // time, or, for a time-stamp authority, for compromise or no stated reason at any time. One that cannot be read
            // at all has no time and always counts.
            bool CouldRevoke((DateTimeOffset? Time, int? Reason) claim)
                => claim.Time is not { } time || time <= bestTime
                   || authority && !(claim.Reason is { } code && RetirementReasons.Contains(code));
            var answers = new List<(DateTimeOffset? RevocationTime, int? Reason, DateTimeOffset ThisUpdate, DateTimeOffset? NextUpdate, string Source,
                DateTimeOffset? ExpiredCutoff)>();
            foreach (var response in ocspResponses)
            {
                if (Ocsp.Check(response, certificate, issuer, known, out var claimed) is { } answer)
                    answers.Add((answer.RevocationTime, answer.Reason, answer.ThisUpdate, answer.NextUpdate, "OCSP", answer.ArchiveCutoff));
                else if (claimed is { } claim && CouldRevoke(claim))
                    unusable ??= "an OCSP response";
            }
            foreach (var crl in crls)
            {
                if (Crl.Check(crl, certificate, issuer, out var claimed) is { } answer)
                    answers.Add((answer.RevocationTime, answer.Reason, answer.ThisUpdate, answer.NextUpdate, "CRL", answer.ExpiredCutoff));
                else if (claimed is { } claim && CouldRevoke(claim))
                    unusable ??= "a CRL";
            }
            if (answers.Count == 0)
                return (PdfRevocationStatus.Unknown, $"No revocation data for '{certificate.Subject}'.");

            if (authority && answers.FirstOrDefault(a => a.RevocationTime != null && !(a.Reason is { } r && RetirementReasons.Contains(r)))
                    is { RevocationTime: { } compromised } voided)
            {
                return (PdfRevocationStatus.Revoked, $"The time-stamp authority's certificate '{certificate.Subject}' was revoked at {compromised:u} " +
                    $"for compromise or no stated reason ({voided.Source}); its tokens cannot be trusted.");
            }
            if (answers.Where(a => a.RevocationTime <= bestTime).OrderBy(a => a.RevocationTime).FirstOrDefault() is { RevocationTime: { } revoked } early)
                return (PdfRevocationStatus.Revoked, $"'{certificate.Subject}' was revoked at {revoked:u} ({early.Source}).");
            // A CA may drop a certificate from its CRLs and responders once it has expired (RFC 5280 3.3), so data issued
            // after that shows nothing, unless the CRL keeps certificates that expired at or after its cutoff and this one did.
            var notAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
            bool Covers(DateTimeOffset thisUpdate, DateTimeOffset? expiredCutoff) => thisUpdate <= notAfter || expiredCutoff <= notAfter;
            bool Current(DateTimeOffset thisUpdate, DateTimeOffset? nextUpdate)
                => nextUpdate is { } next && thisUpdate <= validationTime && validationTime <= next;
            current = answers.Any(a => Current(a.ThisUpdate, a.NextUpdate) && Covers(a.ThisUpdate, a.ExpiredCutoff));
            if (answers.FirstOrDefault(a => a.RevocationTime != null) is { RevocationTime: { } later } after)
                return (PdfRevocationStatus.Good, $"'{certificate.Subject}' was revoked at {later:u}, after the signature ({after.Source}).");
            // The window must also reach the signature's time: a caller may set a validation time before the time-stamp,
            // and a CRL that was current then may have run out before the signature was made.
            bool Fresh(DateTimeOffset thisUpdate, DateTimeOffset? nextUpdate)
                => thisUpdate >= bestTime.AddSeconds(-1) || ((!proven || ca) && Current(thisUpdate, nextUpdate) && bestTime <= nextUpdate);
            if (answers.Any(a => Fresh(a.ThisUpdate, a.NextUpdate) && Covers(a.ThisUpdate, a.ExpiredCutoff)))
                return (PdfRevocationStatus.Good, null);
            current = false;
            return (PdfRevocationStatus.Unknown, $"The revocation data for '{certificate.Subject}' was issued before the signature's time " +
                "or after the certificate expired, and is no longer current.");
        }

        // ===== Later changes =====

        // The first change after the signed revision that its permissions forbid; else, when only the signed fields are
        // protected (an approval signature), the first change beyond P=3; or a problem that kept the check from running.
        static (string? Forbidden, string? Unexpected, string? Problem) LaterChanges(Context context, int end)
        {
            var document = context.Document;
            PdfDocument revision;
            try
            {
                revision = context.Revision(end);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (null, null, $"The signed revision cannot be read on its own: {ex.Message}");
            }
            // A file that opens only in Import mode was read with repairs, or with problems an update would not survive: what
            // its revisions hold cannot be told apart reliably.
            if (revision.OpenMode != PdfDocumentOpenMode.Append || document.OpenMode != PdfDocumentOpenMode.Append
                || revision.ParsedObjects is not { } before || document.ParsedObjects is not { } after)
            {
                return (null, null, "Later changes cannot be compared reliably: the file or its signed revision does not open for comparison.");
            }
            {
                var permissions = PdfModificationPermissions.Read(revision);
                if (permissions == null)
                    return (null, null, "The signed revision has no signed signature field.");

                // A later trailer may point at another catalog or encryption dictionary, which no changed object shows.
                string? replaced = null;
                if (!SameTrailerEntry(before, after, PdfTrailer.Keys.Root))
                    replaced = "replacing the document catalog (trailer /Root)";
                else if (!SameTrailerEntry(before, after, PdfTrailer.Keys.Encrypt))
                    replaced = "replacing the encryption dictionary (trailer /Encrypt)";

                // One budget for every walk of this check: the comparison, the rules (twice for an approval signature) and
                // the empty signature widgets.
                var walker = PdfObjectWalker.For(revision, document);
                var (changed, added) = Changes(before, after, walker);

                if (replaced != null)
                    return permissions.LimitsChanges ? (replaced, null, null) : (null, replaced, null);

                // A certification or a lock: what it does not permit is forbidden. Without one, the signed fields
                // themselves are still protected (checked first, so that a lesser change cannot hide it), and anything
                // beyond filling in fields, signing and validation data (P=2) changes what was signed.
                if (Refusal(permissions) is { } change)
                    return (change, null, null);
                if (!permissions.LimitsChanges && Refusal(permissions.AtMost(2)) is { } unexpected)
                    return (null, unexpected, null);
                // Adding or changing an empty signature field is permitted, but one that shows something can cover what
                // was signed: every such widget on the pages whose dictionary, parents or appearance changed counts.
                if (ChangedEmptySignatureWidget(document, after, [.. changed, .. added], walker) is { } widgetChange)
                    return (null, widgetChange, null);
                return (null, null, null);

                string? Refusal(PdfModificationPermissions rules)
                {
                    try
                    {
                        rules.CheckParsed(revision, document, changed, walker);
                        return null;
                    }
                    catch (InvalidOperationException ex) when (ex.Data[PdfModificationPermissions.RefusedChangeKey] is string refused)
                    {
                        return refused;
                    }
                }
            }
        }

        // Compared as parsed, the objects of the signed revision that the file holds otherwise, or no longer has while it
        // still refers to them (changed), and the objects the later revisions add (added). Every object the trailer reaches
        // in either of them counts; an object nothing refers to is no part of the document.
        static (List<PdfObjectID> Changed, List<PdfObjectID> Added) Changes(PdfParsedObjects before, PdfParsedObjects after, PdfObjectWalker walker)
        {
            var reachedBefore = before.Reachable(walker);
            var reachedAfter = after.Reachable(walker);
            var changed = new List<PdfObjectID>();
            var added = new List<PdfObjectID>();
            foreach (var id in reachedBefore.Union(reachedAfter).OrderBy(id => id.ObjectNumber).ThenBy(id => id.GenerationNumber))
            {
                walker.Step();
                bool inBefore = before.Get(id) != null, inAfter = after.Get(id) != null;
                if (!inBefore)
                {
                    if (inAfter)
                        added.Add(id);
                }
                else if (!inAfter)
                {
                    if (reachedAfter.Contains(id))
                        changed.Add(id);
                }
                else if (!PdfParsedObjects.Same(before, after, id))
                    changed.Add(id);
            }
            return (changed, added);
        }

        // A visible widget of a signature field without a signature (field type and value inherited through /Parent, ISO
        // 32000-1 12.7.3.1) that a later update added or changed: its dictionary, its parents, or anything its appearance
        // or appearance characteristics refer to. Read as parsed; the reader's page list says which objects are pages.
        static string? ChangedEmptySignatureWidget(PdfDocument document, PdfParsedObjects parsed, List<PdfObjectID> written, PdfObjectWalker walker)
        {
            var changed = new HashSet<PdfObjectID>(written);
            // What the widgets draw, walked for one widget and found unchanged, is not walked again for another.
            var unchanged = new HashSet<PdfObjectID>();
            for (int index = 0; index < document.PageCount; index++)
            {
                walker.Step();
                var page = document.Pages[index];
                if (page.Reference == null || parsed.Get(page.ObjectID) is not PdfDictionary parsedPage
                    || Resolve(parsedPage.Elements["/Annots"]) is not PdfArray annotations)
                {
                    continue;
                }
                foreach (var item in annotations.Elements)
                {
                    walker.Step();
                    if (Resolve(item) is not PdfDictionary widget || !IsVisibleEmptySignatureWidget(widget, walker))
                        continue;
                    if (DependsOnChanged(item, widget, changed, unchanged, walker))
                        return $"adding or changing a visible signature field without a signature on page {index + 1}";
                }
            }
            return null;
        }

        static bool IsVisibleEmptySignatureWidget(PdfDictionary widget, PdfObjectWalker walker)
        {
            if (NameOf(widget, "/Subtype") != "/Widget")
                return false;
            if (NameValue(Inherited(widget, "/FT", walker)) != "/Sig" || Inherited(widget, "/V", walker) is PdfDictionary)
                return false;
            int flags = Number(Resolve(widget.Elements["/F"])) is { } f ? (int)f : 0;
            if ((flags & 2) != 0)
                return false;
            bool shows = widget.Elements.ContainsKey("/AP")
                         || (Resolve(widget.Elements["/MK"]) as PdfDictionary)?.Elements.ContainsKey("/BG") == true;
            return shows && HasArea(widget);
        }

        // An inheritable field entry: the widget's, else that of its nearest parent that has it.
        static PdfItem? Inherited(PdfDictionary dictionary, string key, PdfObjectWalker walker)
        {
            // As deep as a field tree may be read (PdfFormField.MaxAncestors), each node once: a shorter limit would miss an
            // inherited /FT /Sig the reader accepts, and a widget's changed appearance with it.
            var visited = new HashSet<PdfDictionary>();
            var current = dictionary;
            for (int level = 0; current != null && level <= PdfSharp.Pdf.Forms.PdfFormField.MaxAncestors && visited.Add(current); level++)
            {
                walker.Step();
                if (Resolve(current.Elements[key]) is { } value and not PdfNull and not PdfNullObject)
                    return value;
                current = Resolve(current.Elements["/Parent"]) as PdfDictionary;
            }
            return null;
        }

        // The widget, its parents and everything its /AP and /MK refer to: one of them changed. `unchanged` holds what the
        // walks for other widgets took: each found nothing changed, to the end, so it is not walked again.
        static bool DependsOnChanged(PdfItem widgetItem, PdfDictionary widget, HashSet<PdfObjectID> changed, HashSet<PdfObjectID> unchanged,
            PdfObjectWalker walker)
        {
            // The widget and its parents changed themselves (a parent's entries are inherited values): as many parents as
            // a field tree may have (PdfFormField.MaxAncestors), each once, a /Parent that leads back ending the chain.
            // Their other entries (kids, page, actions) are not what the widget draws, so they are only checked here.
            var parents = new HashSet<PdfObjectID>();
            if (widgetItem is PdfReference self)
            {
                if (changed.Contains(self.ObjectID))
                    return true;
                parents.Add(self.ObjectID);
            }
            for (var parent = widget.Elements["/Parent"]; parent != null && parents.Count <= PdfSharp.Pdf.Forms.PdfFormField.MaxAncestors;)
            {
                walker.Step();
                if (parent is PdfReference r)
                {
                    if (!parents.Add(r.ObjectID))
                        break;
                    if (changed.Contains(r.ObjectID))
                        return true;
                }
                parent = (Resolve(parent) as PdfDictionary)?.Elements["/Parent"];
            }
            // What the widget draws (/AP, /MK) is followed to the end, whatever it reaches and whatever its entries are
            // called: a parent field, a page or the catalog may serve as resources.
            return walker.Walk([widget.Elements["/AP"], widget.Elements["/MK"]], reference => unchanged.Add(reference.ObjectID),
                stop: reference => changed.Contains(reference.ObjectID)) != null;
        }

        // A widget's /Rect with area; any entry that is not a number counts as area, to be safe.
        static bool HasArea(PdfDictionary widget)
        {
            if (Resolve(widget.Elements["/Rect"]) is not PdfArray rect || rect.Elements.Count != 4)
                return false;
            var numbers = rect.Elements.Select(e => Number(Resolve(e))).ToArray();
            if (numbers.Any(n => n == null))
                return true;
            return numbers[0] != numbers[2] && numbers[1] != numbers[3];
        }

        static double? Number(PdfItem? item) => item switch
        {
            PdfInteger i => i.Value,
            PdfIntegerObject i => i.Value,
            PdfReal r => r.Value,
            PdfRealObject r => r.Value,
            PdfLongInteger l => l.Value,
            _ => null,
        };

        // A trailer entry as parsed is the same object (by reference) or the same direct value.
        static bool SameTrailerEntry(PdfParsedObjects revision, PdfParsedObjects document, string key)
        {
            var before = revision.Trailer.Elements[key];
            var after = document.Trailer.Elements[key];
            if (before is PdfReference || after is PdfReference)
                return (before as PdfReference)?.ObjectID == (after as PdfReference)?.ObjectID;
            if (before != null && after != null)
            {
                return PdfParsedObjects.SameValue(revision.Document, before, document.Document, after);
            }
            return before == null && after == null;
        }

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
                catch (Exception ex) when (Parser.IsLimitExceeded(ex))
                {
                    // A revision FreePDF refuses (nesting, field depth) is not a %%EOF that is no revision: skipping it would
                    // leave out the signatures in it. No answer, rather than one that could miss a removed signature.
                    throw new InvalidOperationException($"An earlier revision exceeds FreePDF's limits ({ex.Message}); the signatures in it cannot be looked for.", ex);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException && !ex.Data.Contains(TooManySignaturesKey))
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

        // Marks the exception that must leave discovery rather than be taken for an unreadable revision.
        const string TooManySignaturesKey = "FreePDF.TooManySignatures";

        static InvalidOperationException TooManySignatures(int count, int limit)
        {
            var exception = new InvalidOperationException(
                $"The file has more than {limit} signatures and document time-stamps (MaxSignatures); raise it to check this file.");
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

        // ===== Hashes and signatures =====

        internal static HashAlgorithmName? HashFromOid(string oid) => oid switch
        {
            "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
            "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
            "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
            "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
            _ => null,
        };

        internal static byte[] Hash(HashAlgorithmName algorithm, byte[] data)
        {
            using var hash = IncrementalHash.CreateHash(algorithm);
            hash.AppendData(data);
            return hash.GetHashAndReset();
        }

        enum SignatureScheme { None, RsaPkcs1, RsaPss, Ecdsa, MLDsa, SlhDsa }

        // A signature algorithm VerifySignature knows, from an AlgorithmIdentifier: the scheme, the hash for RSA and
        // ECDSA, and the OID, which for ML-DSA and SLH-DSA names the parameter set. None: one it does not check.
        readonly struct SignatureAlgorithm(SignatureScheme scheme, HashAlgorithmName hash, string oid)
        {
            public SignatureScheme Scheme { get; } = scheme;
            public HashAlgorithmName Hash { get; } = hash;
            public string Oid { get; } = oid;
        }

        // The AlgorithmIdentifier the reader is at, read past.
        // - RSA with PKCS #1 v1.5 and ECDSA, with SHA-1 to SHA-512 (their parameters are not read).
        // - RSASSA-PSS (RFC 4055) as .NET verifies it: SHA-1 to SHA-512, MGF1 with the same hash, a salt as long as the
        //   hash, trailer field 1. Other parameters are signatures FreePDF cannot check, not broken ones.
        // - ML-DSA-44, -65 and -87 (RFC 9881) and the twelve SLH-DSA parameter sets, in pure mode: without parameters.
        static SignatureAlgorithm ReadSignatureAlgorithm(AsnReader reader)
        {
            var identifier = reader.ReadSequence();
            var oid = identifier.ReadObjectIdentifier();
            switch (oid)
            {
                case "1.2.840.113549.1.1.5": return new(SignatureScheme.RsaPkcs1, HashAlgorithmName.SHA1, oid);
                case "1.2.840.113549.1.1.11": return new(SignatureScheme.RsaPkcs1, HashAlgorithmName.SHA256, oid);
                case "1.2.840.113549.1.1.12": return new(SignatureScheme.RsaPkcs1, HashAlgorithmName.SHA384, oid);
                case "1.2.840.113549.1.1.13": return new(SignatureScheme.RsaPkcs1, HashAlgorithmName.SHA512, oid);
                case "1.2.840.10045.4.1": return new(SignatureScheme.Ecdsa, HashAlgorithmName.SHA1, oid);
                case "1.2.840.10045.4.3.2": return new(SignatureScheme.Ecdsa, HashAlgorithmName.SHA256, oid);
                case "1.2.840.10045.4.3.3": return new(SignatureScheme.Ecdsa, HashAlgorithmName.SHA384, oid);
                case "1.2.840.10045.4.3.4": return new(SignatureScheme.Ecdsa, HashAlgorithmName.SHA512, oid);
                case "1.2.840.113549.1.1.10": return Pss(identifier, oid);
            }
            // Pure ML-DSA and SLH-DSA; the pre-hash forms (HashML-DSA, HashSLH-DSA) are not used in X.509 and are None.
            if (identifier.HasData)
                return default;
            if (PostQuantumSupport.IsMLDsa(oid))
                return new(SignatureScheme.MLDsa, default, oid);
            if (PostQuantumSupport.IsSlhDsa(oid))
                return new(SignatureScheme.SlhDsa, default, oid);
            return default;
        }

        // RSASSA-PSS-params (RFC 4055 3.1): hashAlgorithm [0] (SHA-1), maskGenAlgorithm [1] (MGF1 with SHA-1),
        // saltLength [2] (20), trailerField [3] (1); a signature's AlgorithmIdentifier must carry them. Nothing else may
        // follow a field: the outer signatureAlgorithm of a CRL or an OCSP response is not signed.
        static SignatureAlgorithm Pss(AsnReader identifier, string oid)
        {
            try
            {
                if (!identifier.HasData)
                    return default;
                var parameters = identifier.ReadSequence();
                identifier.ThrowIfNotEmpty();
                string hashOid = "1.3.14.3.2.26";
                string maskHashOid = hashOid;
                int saltLength = 20;
                int trailer = 1;
                var hashTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
                var maskTag = new Asn1Tag(TagClass.ContextSpecific, 1, true);
                var saltTag = new Asn1Tag(TagClass.ContextSpecific, 2, true);
                var trailerTag = new Asn1Tag(TagClass.ContextSpecific, 3, true);
                if (parameters.HasData && parameters.PeekTag() == hashTag)
                {
                    var field = parameters.ReadSequence(hashTag);
                    hashOid = ReadHashAlgorithm(field);
                    field.ThrowIfNotEmpty();
                }
                if (parameters.HasData && parameters.PeekTag() == maskTag)
                {
                    var field = parameters.ReadSequence(maskTag);
                    var mask = field.ReadSequence();
                    field.ThrowIfNotEmpty();
                    if (mask.ReadObjectIdentifier() != "1.2.840.113549.1.1.8")
                        return default;
                    maskHashOid = ReadHashAlgorithm(mask);
                    mask.ThrowIfNotEmpty();
                }
                if (parameters.HasData && parameters.PeekTag() == saltTag)
                {
                    var field = parameters.ReadSequence(saltTag);
                    if (!field.TryReadInt32(out saltLength))
                        return default;
                    field.ThrowIfNotEmpty();
                }
                if (parameters.HasData && parameters.PeekTag() == trailerTag)
                {
                    var field = parameters.ReadSequence(trailerTag);
                    if (!field.TryReadInt32(out trailer))
                        return default;
                    field.ThrowIfNotEmpty();
                }
                if (parameters.HasData || maskHashOid != hashOid || trailer != 1 || HashFromOid(hashOid) is not { } hash
                    || saltLength != HashLength(hash))
                {
                    return default;
                }
                return new(SignatureScheme.RsaPss, hash, oid);
            }
            catch (AsnContentException)
            {
                return default;
            }
        }

        // A hash AlgorithmIdentifier in RSASSA-PSS-params: the OID, with NULL parameters or none (RFC 4055 2.1).
        static string ReadHashAlgorithm(AsnReader reader)
        {
            var identifier = reader.ReadSequence();
            var oid = identifier.ReadObjectIdentifier();
            if (identifier.HasData)
                identifier.ReadNull();
            identifier.ThrowIfNotEmpty();
            return oid;
        }

        static int HashLength(HashAlgorithmName hash)
        {
            if (hash == HashAlgorithmName.SHA1)
                return 20;
            if (hash == HashAlgorithmName.SHA256)
                return 32;
            return hash == HashAlgorithmName.SHA384 ? 48 : 64;
        }

        // False: a signature FreePDF cannot check here, which may be genuine: an algorithm or parameters it does not
        // verify, or ML-DSA or SLH-DSA where .NET does not have them (see PostQuantumSupport).
        static bool IsVerifiable(SignatureAlgorithm algorithm) => algorithm.Scheme switch
        {
            SignatureScheme.None => false,
            SignatureScheme.MLDsa => PostQuantumSupport.HasMLDsa,
            SignatureScheme.SlhDsa => PostQuantumSupport.HasSlhDsa,
            _ => true,
        };

        // A signature of a certificate, a CRL or an OCSP response (see ReadSignatureAlgorithm).
        static bool VerifySignature(X509Certificate2 signer, SignatureAlgorithm algorithm, byte[] data, byte[] signature)
        {
            if (!IsVerifiable(algorithm))
                return false;
            try
            {
                switch (algorithm.Scheme)
                {
                    case SignatureScheme.RsaPkcs1:
                    case SignatureScheme.RsaPss:
                    {
                        using var rsa = signer.GetRSAPublicKey();
                        return rsa != null && rsa.VerifyData(data, signature, algorithm.Hash,
                            algorithm.Scheme == SignatureScheme.RsaPss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
                    }
                    case SignatureScheme.Ecdsa:
                    {
                        using var key = signer.GetECDsaPublicKey();
                        if (key == null)
                            return false;
#if NET5_0_OR_GREATER
                        return key.VerifyData(data, signature, algorithm.Hash, DSASignatureFormat.Rfc3279DerSequence);
#else
                        return key.VerifyData(data, DerToP1363(signature, (key.KeySize + 7) / 8), algorithm.Hash);
#endif
                    }
                    case SignatureScheme.MLDsa:
                        return PostQuantumSupport.VerifyMLDsa(signer, algorithm.Oid, data, signature);
                    case SignatureScheme.SlhDsa:
                        return PostQuantumSupport.VerifySlhDsa(signer, algorithm.Oid, data, signature);
                    default:
                        return false;
                }
            }
            catch (Exception ex) when (ex is CryptographicException or AsnContentException or PlatformNotSupportedException)
            {
                return false;
            }
        }

#if !NET5_0_OR_GREATER
        // An ECDSA signature as the DER SEQUENCE of r and s, as r and s of the key's size, concatenated.
        static byte[] DerToP1363(byte[] der, int size)
        {
            var sequence = new AsnReader(der, AsnEncodingRules.DER).ReadSequence();
            var result = new byte[2 * size];
            for (int part = 0; part < 2; part++)
            {
                var value = sequence.ReadIntegerBytes().Span;
                while (value.Length > size && value[0] == 0)
                    value = value.Slice(1);
                if (value.Length > size)
                    throw new CryptographicException("The ECDSA signature does not fit the key.");
                value.CopyTo(result.AsSpan(part * size + size - value.Length));
            }
            return result;
        }
#endif

        static DateTimeOffset ReadTime(AsnReader reader)
            => reader.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? reader.ReadUtcTime() : reader.ReadGeneralizedTime();

        static bool IsTime(Asn1Tag tag) => tag.HasSameClassAndValue(Asn1Tag.UtcTime) || tag.HasSameClassAndValue(Asn1Tag.GeneralizedTime);

        // Two encoded distinguished names name the same entity: byte for byte, or, as RFC 5280 7.1 compares them, with
        // the same attributes and values whatever string type encodes them (PrintableString or UTF8String), ignoring
        // case and runs of white space.
        static bool SameName(ReadOnlySpan<byte> first, byte[] second)
        {
            if (first.SequenceEqual(second))
                return true;
            try
            {
                return Normalized(new X500DistinguishedName(first.ToArray())) == Normalized(new X500DistinguishedName(second));
            }
            catch (CryptographicException)
            {
                return false;
            }

            static string Normalized(X500DistinguishedName name)
            {
                var decoded = name.Decode(X500DistinguishedNameFlags.UseNewLines | X500DistinguishedNameFlags.DoNotUseQuotes);
                return string.Join("\n", decoded.Split('\n')
                    .Select(line => string.Join(" ", line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                        .Normalize(System.Text.NormalizationForm.FormKC).ToUpperInvariant()));
            }
        }

        static bool IsCa(X509Certificate2 certificate)
            => certificate.Extensions["2.5.29.19"] is X509BasicConstraintsExtension { CertificateAuthority: true };

        // ===== OCSP (RFC 6960) =====

        static class Ocsp
        {
            // The answer of a verified response about the certificate, or null if the response is not about it, not
            // successful, says unknown, or is not signed by the issuer or a responder the issuer authorized.
            // claimed: a revocation the response may hold but that cannot be used, with its time and reason; no time when
            // FreePDF cannot read the response at all. Otherwise it says the certificate is revoked, and FreePDF cannot use
            // it for whatever reason: an algorithm it does not verify, a responder it cannot find or does not use, a
            // signature that fails.
            internal static (DateTimeOffset? RevocationTime, int? Reason, DateTimeOffset ThisUpdate, DateTimeOffset? NextUpdate,
                DateTimeOffset? ArchiveCutoff)? Check(byte[] der, X509Certificate2 certificate, X509Certificate2 issuer,
                List<X509Certificate2> known, out (DateTimeOffset? Time, int? Reason)? claimed)
            {
                claimed = null;
                try
                {
                    var response = new AsnReader(der, AsnEncodingRules.DER).ReadSequence();
                    var status = response.ReadEnumeratedBytes().Span;
                    if (status.Length != 1 || status[0] != 0)
                        return null;
                    var responseBytes = response.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
                    if (responseBytes.ReadObjectIdentifier() != "1.3.6.1.5.5.7.48.1.1")
                        return null;
                    var basic = new AsnReader(responseBytes.ReadOctetString(), AsnEncodingRules.DER).ReadSequence();
                    var tbsData = basic.ReadEncodedValue().ToArray();
                    var algorithm = ReadSignatureAlgorithm(basic);
                    var signature = basic.ReadBitString(out _);
                    var certificates = new List<X509Certificate2>();
                    if (basic.HasData && basic.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    {
                        var certs = basic.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence();
                        while (certs.HasData)
                            certificates.Add(PdfDocumentSecurityStore.LoadCertificate(certs.ReadEncodedValue().ToArray()));
                    }

                    var data = new AsnReader(tbsData, AsnEncodingRules.DER).ReadSequence();
                    if (data.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                        data.ReadEncodedValue();   // version
                    var responderId = data.ReadEncodedValue().ToArray();
                    var producedAt = data.ReadGeneralizedTime();
                    var responses = data.ReadSequence();
                    (DateTimeOffset?, int?, DateTimeOffset, DateTimeOffset?)? answer = null;
                    DateTimeOffset? singleCutoff = null;
                    while (responses.HasData && answer == null)
                    {
                        var single = responses.ReadSequence();
                        if (!IsAbout(single.ReadSequence(), certificate, issuer))
                            continue;
                        var tag = single.PeekTag();
                        if (tag.TagClass != TagClass.ContextSpecific || tag.TagValue is not (0 or 1))
                            return null;   // unknown
                        DateTimeOffset? revocationTime = null;
                        int? reason = null;
                        if (tag.TagValue == 1)
                        {
                            // RevokedInfo: revocationTime, revocationReason [0] EXPLICIT CRLReason OPTIONAL.
                            var info = single.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true));
                            revocationTime = info.ReadGeneralizedTime();
                            if (info.HasData && info.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                            {
                                var code = info.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadEnumeratedBytes().Span;
                                reason = code.Length == 1 ? code[0] : null;
                            }
                        }
                        else
                        {
                            single.ReadNull(new Asn1Tag(TagClass.ContextSpecific, 0));
                        }
                        var thisUpdate = single.ReadGeneralizedTime();
                        DateTimeOffset? nextUpdate = null;
                        if (single.HasData && single.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                            nextUpdate = single.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadGeneralizedTime();
                        if (single.HasData && single.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
                            singleCutoff = ArchiveCutoff(single.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)).ReadSequence());
                        answer = (revocationTime, reason, thisUpdate, nextUpdate);
                    }
                    if (answer == null)
                        return null;
                    // The responder that signed it: several certificates may carry the name (a key rollover), so each is
                    // tried until one verifies the signature; the response's own certificates first, then those the DSS
                    // holds (RFC 6960 makes the response's list optional). A responder without id-pkix-ocsp-nocheck is
                    // not used: its own revocation would have to be checked (RFC 6960 4.2.2.2.1).
                    X509Certificate2? responder = null;
                    if (IsVerifiable(algorithm))
                    {
                        certificates.AddRange(known);
                        responder = Responders(responderId, issuer, certificates, producedAt)
                            .Where(candidate => candidate.NoCheck)
                            .Select(candidate => candidate.Certificate)
                            .FirstOrDefault(candidate => VerifySignature(candidate, algorithm, tbsData, signature));
                    }
                    if (responder == null)
                    {
                        // A revocation in a response that cannot be used, for whatever reason (an algorithm FreePDF does
                        // not verify, a responder it cannot find or does not use, a signature that fails), is still one
                        // FreePDF cannot rule out. (A forged one can then only make a result worse, never Valid.)
                        if (answer.Value.Item1 != null)
                            claimed = (answer.Value.Item1, answer.Value.Item2);
                        return null;
                    }
                    // archiveCutoff (RFC 6960 4.4.4): the responder keeps the status of certificates that expired at or
                    // after it. It belongs in the single response's extensions; the response's own are read too.
                    var archiveCutoff = singleCutoff;
                    while (responses.HasData)
                        responses.ReadEncodedValue();
                    if (archiveCutoff == null && data.HasData && data.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
                        archiveCutoff = ArchiveCutoff(data.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)).ReadSequence());
                    var found = answer.Value;
                    return (found.Item1, found.Item2, found.Item3, found.Item4, archiveCutoff);
                }
                catch (Exception ex) when (ex is AsnContentException or CryptographicException)
                {
                    claimed = (null, null);
                    return null;
                }
            }

            // The archiveCutoff extension's time in an Extensions SEQUENCE, if it is there.
            static DateTimeOffset? ArchiveCutoff(AsnReader extensions)
            {
                while (extensions.HasData)
                {
                    var extension = extensions.ReadSequence();
                    var oid = extension.ReadObjectIdentifier();
                    if (extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean))
                        extension.ReadBoolean();
                    var value = extension.ReadOctetString();
                    if (oid == "1.3.6.1.5.5.7.48.1.6")
                        return new AsnReader(value, AsnEncodingRules.DER).ReadGeneralizedTime();
                }
                return null;
            }

            // CertID: the issuer's name and key hashes and the serial number (RFC 6960 4.1.1).
            static bool IsAbout(AsnReader certId, X509Certificate2 certificate, X509Certificate2 issuer)
            {
                var algorithm = HashFromOid(certId.ReadSequence().ReadObjectIdentifier());
                if (algorithm == null)
                    return false;
                var nameHash = certId.ReadOctetString();
                var keyHash = certId.ReadOctetString();
                var serial = certId.ReadInteger();
                // The name hash is over the issuer name as the certificate being checked writes it (RFC 6960 4.1.1); the
                // issuer's own subject name is accepted too, for responders that hash that, as the two may be encoded
                // differently.
                return serial == new BigInteger(certificate.GetSerialNumber())
                    && (Hash(algorithm.Value, certificate.IssuerName.RawData).AsSpan().SequenceEqual(nameHash)
                        || Hash(algorithm.Value, issuer.SubjectName.RawData).AsSpan().SequenceEqual(nameHash))
                    && Hash(algorithm.Value, issuer.PublicKey.EncodedKeyValue.RawData).AsSpan().SequenceEqual(keyHash);
            }

            // The responder (RFC 6960 4.2.2.2): the issuer itself, or a certificate the issuer signed for OCSP signing
            // (id-kp-OCSPSigning), valid when the response was produced, with id-pkix-ocsp-nocheck so that its own
            // revocation need not be checked.
            // The certificates that may be the responder, the issuer first; NoCheck: it may be used without checking its own
            // revocation (the issuer itself, or a certificate with id-pkix-ocsp-nocheck).
            static IEnumerable<(X509Certificate2 Certificate, bool NoCheck)> Responders(byte[] responderId, X509Certificate2 issuer,
                List<X509Certificate2> certificates, DateTimeOffset producedAt)
            {
                if (Names(responderId, issuer))
                    yield return (issuer, true);
                foreach (var candidate in certificates)
                {
                    if (!Names(responderId, candidate))
                        continue;
                    bool authorized = candidate.Extensions["2.5.29.37"] is X509EnhancedKeyUsageExtension usage
                                      && usage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == OcspSigningUsage);
                    bool noCheck = candidate.Extensions["1.3.6.1.5.5.7.48.1.5"] != null;
                    bool keyUsage = candidate.Extensions["2.5.29.15"] is not X509KeyUsageExtension ku
                                    || (ku.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) != 0;
                    bool valid = candidate.NotBefore.ToUniversalTime() <= producedAt.UtcDateTime && producedAt.UtcDateTime <= candidate.NotAfter.ToUniversalTime();
                    if (authorized && keyUsage && valid && IsSignedBy(candidate, issuer))
                        yield return (candidate, noCheck);
                }
            }

            // ResponderID: byName [1] Name or byKey [2] KeyHash (SHA-1 of the key's BIT STRING value).
            static bool Names(byte[] responderId, X509Certificate2 candidate)
            {
                var reader = new AsnReader(responderId, AsnEncodingRules.DER);
                var tag = reader.PeekTag();
                if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)))
                {
                    var name = reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)).ReadEncodedValue();
                    return name.Span.SequenceEqual(candidate.SubjectName.RawData);
                }
                if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 2)))
                {
                    var keyHash = reader.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 2, true)).ReadOctetString();
                    return Hash(HashAlgorithmName.SHA1, candidate.PublicKey.EncodedKeyValue.RawData).AsSpan().SequenceEqual(keyHash);
                }
                return false;
            }
        }

        // ===== CRL (RFC 5280 5.1) =====

        static class Crl
        {
            // CRL extensions this reader understands; a CRL with another critical extension is not used (RFC 5280 5.2).
            static readonly string[] KnownExtensions =
                ["2.5.29.20", "2.5.29.35", "2.5.29.28", "2.5.29.27", "2.5.29.46", "2.5.29.60", "1.3.6.1.5.5.7.1.1"];

            // From a complete CRL of the certificate's issuer, signed by it, whose scope includes the certificate: when it
            // was issued, its next update, and when the certificate was revoked, if it is listed; null if the CRL cannot
            // be used for it. claimed: a revocation the CRL may hold but that cannot be used, with its time and reason; no
            // time when FreePDF cannot read the CRL at all. Otherwise the CRL is the issuer's by name and lists the
            // certificate, and FreePDF cannot use it for whatever reason: an issuer without CRL signing, an algorithm it
            // does not verify, a signature that fails, a kind it does not handle (a delta CRL, a scope or a critical
            // extension it does not read). A CRL of another issuer, or one whose scope leaves the certificate out, says
            // nothing about it.
            internal static (DateTimeOffset ThisUpdate, DateTimeOffset? NextUpdate, DateTimeOffset? RevocationTime, int? Reason,
                DateTimeOffset? ExpiredCutoff)? Check(byte[] der, X509Certificate2 certificate, X509Certificate2 issuer,
                out (DateTimeOffset? Time, int? Reason)? claimed)
            {
                claimed = null;
                bool? sameName = null;
                try
                {
                    var list = new AsnReader(der, AsnEncodingRules.DER).ReadSequence();
                    var tbsData = list.ReadEncodedValue().ToArray();
                    var algorithm = ReadSignatureAlgorithm(list);
                    var signature = list.ReadBitString(out _);

                    var tbs = new AsnReader(tbsData, AsnEncodingRules.DER).ReadSequence();
                    if (tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
                        tbs.ReadInteger();                                   // version
                    tbs.ReadSequence();                                      // signature
                    var name = tbs.ReadEncodedValue();
                    // A CRL whose name this comparison does not match to the issuer's may still be the issuer's: names may be
                    // written in ways a comparison misses. It is taken as the issuer's below when it lists the certificate
                    // and the issuer's key signed it; otherwise, and when it cannot be read further, it is another's.
                    sameName = SameName(name.Span, certificate.IssuerName.RawData) && SameName(name.Span, issuer.SubjectName.RawData);
                    // The issuer must be allowed to sign CRLs.
                    bool crlSign = issuer.Extensions["2.5.29.15"] is not X509KeyUsageExtension usage || (usage.KeyUsages & X509KeyUsageFlags.CrlSign) != 0;

                    var thisUpdate = ReadTime(tbs);
                    DateTimeOffset? nextUpdate = tbs.HasData && IsTime(tbs.PeekTag()) ? ReadTime(tbs) : null;
                    DateTimeOffset? revocationTime = null;
                    int? reason = null;
                    bool listed = false;
                    var serial = new BigInteger(certificate.GetSerialNumber());
                    if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
                    {
                        var revoked = tbs.ReadSequence();
                        while (revoked.HasData)
                        {
                            var entry = revoked.ReadSequence();
                            if (entry.ReadInteger() != serial)
                                continue;
                            var time = ReadTime(entry);
                            int? code = entry.HasData ? ReasonCode(entry.ReadSequence()) : null;
                            // removeFromCRL (8) in a delta CRL undoes a hold; it is not a revocation.
                            if (code != 8)
                                (revocationTime, reason, listed) = (time, code, true);
                        }
                    }
                    DateTimeOffset? expiredCutoff = null;
                    var scope = Scope.Included;
                    if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                        scope = ScopeOf(tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)).ReadSequence(), certificate, out expiredCutoff);

                    // A CRL whose scope leaves the certificate out says nothing about it. Otherwise the issuer must have
                    // signed it, in a form this reader handles; one that cannot be used, for whatever reason, and that
                    // lists the certificate is still a revocation FreePDF cannot rule out. (A forged one can then only
                    // make a result worse, never Valid.)
                    if (sameName != true && !listed)
                        return null;
                    bool signedByIssuer = crlSign && IsVerifiable(algorithm) && VerifySignature(issuer, algorithm, tbsData, signature);
                    if (sameName != true && !signedByIssuer)
                        return null;
                    // A CRL whose scope leaves the certificate out says nothing about it, unless it lists it anyway: serial
                    // numbers are the issuer's own, so a listing is about this certificate, and a scope this reader judged
                    // otherwise (distribution point names compared byte for byte, for one) must not drop a revocation.
                    if (scope == Scope.Excluded && !listed)
                        return null;
                    if (!signedByIssuer || scope != Scope.Included)
                    {
                        if (listed)
                            claimed = (revocationTime, reason);
                        return null;
                    }
                    return (thisUpdate, nextUpdate, revocationTime, reason, expiredCutoff);
                }
                catch (Exception ex) when (ex is AsnContentException or CryptographicException)
                {
                    // Data that cannot be read could revoke, unless its name already showed it to be another issuer's.
                    if (sameName != false)
                        claimed = (null, null);
                    return null;
                }
            }

            enum Scope { Included, Excluded, Unsupported }

            static int? ReasonCode(AsnReader extensions)
            {
                while (extensions.HasData)
                {
                    var extension = extensions.ReadSequence();
                    if (extension.ReadObjectIdentifier() != "2.5.29.21")
                        continue;
                    if (extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean))
                        extension.ReadBoolean();
                    var value = new AsnReader(extension.ReadOctetString(), AsnEncodingRules.DER).ReadEnumeratedBytes().Span;
                    return value.Length == 1 ? value[0] : null;
                }
                return null;
            }

            // Whether a CRL covers the certificate: Included for a complete CRL whose issuing distribution point, if any,
            // is for the right kind of certificate and a distribution point the certificate names; Excluded when its
            // scope leaves the certificate out; Unsupported for what this reader does not handle: a delta CRL, an unknown
            // critical extension, a reasons subset, an indirect CRL, or a distribution point given relative to the issuer.
            static Scope ScopeOf(AsnReader extensions, X509Certificate2 certificate, out DateTimeOffset? expiredCutoff)
            {
                expiredCutoff = null;
                var scope = Scope.Included;
                while (extensions.HasData)
                {
                    var extension = extensions.ReadSequence();
                    var oid = extension.ReadObjectIdentifier();
                    bool critical = extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && extension.ReadBoolean();
                    var value = extension.ReadOctetString();
                    if (oid == "2.5.29.27")
                        return Scope.Unsupported;   // deltaCRLIndicator
                    if (oid == "2.5.29.60")   // expiredCertsOnCRL: certificates that expired at or after this time stay listed
                        expiredCutoff = new AsnReader(value, AsnEncodingRules.DER).ReadGeneralizedTime();
                    if (critical && !KnownExtensions.Contains(oid))
                        return Scope.Unsupported;
                    if (oid != "2.5.29.28")
                        continue;
                    var point = new AsnReader(value, AsnEncodingRules.DER).ReadSequence();
                    var names = new List<byte[]>();
                    while (point.HasData)
                    {
                        var tag = point.PeekTag();
                        if (tag.TagClass != TagClass.ContextSpecific)
                            return Scope.Unsupported;
                        switch (tag.TagValue)
                        {
                            case 0:   // distributionPoint, with fullName [0] GeneralNames
                                var dp = point.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                                if (dp.HasData && !dp.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                                    return Scope.Unsupported;   // nameRelativeToCRLIssuer: a scope this reader does not match
                                if (dp.HasData)
                                {
                                    var full = dp.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                                    while (full.HasData)
                                        names.Add(full.ReadEncodedValue().ToArray());
                                    if (names.Count == 0)
                                        return Scope.Unsupported;
                                }
                                break;
                            case 1:   // onlyContainsUserCerts
                                if (point.ReadBoolean(new Asn1Tag(TagClass.ContextSpecific, 1)) && IsCa(certificate))
                                    scope = Scope.Excluded;
                                break;
                            case 2:   // onlyContainsCACerts
                                if (point.ReadBoolean(new Asn1Tag(TagClass.ContextSpecific, 2)) && !IsCa(certificate))
                                    scope = Scope.Excluded;
                                break;
                            default:  // onlySomeReasons, indirectCRL, onlyContainsAttributeCerts
                                return Scope.Unsupported;
                        }
                    }
                    // No match leaves the certificate out only when FreePDF read all its distribution points: one it names
                    // relative to the CRL issuer, or none at all, could still be this one.
                    if (scope == Scope.Included && names.Count > 0
                        && !CertificateNames(certificate, out bool unresolved).Any(n => names.Any(m => m.AsSpan().SequenceEqual(n))))
                    {
                        scope = unresolved ? Scope.Unsupported : Scope.Excluded;
                    }
                }
                return scope;
            }

            // The full names (GeneralName encodings) of the certificate's CRL distribution points.
            // unresolved: the certificate has no distribution points, or one that is not given by full names.
            static List<byte[]> CertificateNames(X509Certificate2 certificate, out bool unresolved)
            {
                var result = new List<byte[]>();
                unresolved = false;
                if (certificate.Extensions["2.5.29.31"] is not { } extension)
                {
                    unresolved = true;
                    return result;
                }
                var points = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
                while (points.HasData)
                {
                    var point = points.ReadSequence();
                    if (!point.HasData || !point.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    {
                        unresolved = true;
                        continue;
                    }
                    var dp = point.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                    if (!dp.HasData || !dp.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    {
                        unresolved = true;
                        continue;
                    }
                    var full = dp.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                    while (full.HasData)
                        result.Add(full.ReadEncodedValue().ToArray());
                }
                return result;
            }
        }
    }
}
