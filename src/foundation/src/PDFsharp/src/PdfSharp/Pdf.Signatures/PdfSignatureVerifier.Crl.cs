// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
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
