// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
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
    }
}
