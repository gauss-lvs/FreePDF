// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    public static partial class PdfSignatureVerifier
    {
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
    }
}
