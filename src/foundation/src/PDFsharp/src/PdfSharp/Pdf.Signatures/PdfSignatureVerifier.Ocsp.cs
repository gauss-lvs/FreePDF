// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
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
    }
}
