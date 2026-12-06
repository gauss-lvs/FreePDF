// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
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
    }
}
