// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Internal;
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
    public static partial class PdfSignatureVerifier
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
            var budget = new Parser.SharedBudget(
                FreePdfLimits.Signatures.OpeningsPerVerification * Parser.StructuralBudget(file.Length));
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
                throw Parser.LimitExceeded($"The file has {context.RevisionEnds.Count} revisions (%%EOF markers), more than " +
                    $"MaxRevisions ({context.Options.MaxRevisions}); raise it to check this file.",
                    option: $"{nameof(PdfSignatureVerificationOptions)}.{nameof(PdfSignatureVerificationOptions.MaxRevisions)}");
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
    }
}
