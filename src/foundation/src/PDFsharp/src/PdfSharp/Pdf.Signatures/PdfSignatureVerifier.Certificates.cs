// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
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
    }
}
