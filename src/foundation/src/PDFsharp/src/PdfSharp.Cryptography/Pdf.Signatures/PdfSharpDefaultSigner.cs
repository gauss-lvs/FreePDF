// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    /// <summary>
    /// Signer implementation that uses .NET classes only.
    /// FreePDF: <see cref="Format"/> selects a PAdES baseline signature, and <see cref="TimeStampClient"/> replaces the
    /// HTTP call to the time-stamp authority. Time-stamps need .NET 8 or later.
    /// </summary>
    public class PdfSharpDefaultSigner : IDigitalSigner, IDigitalSignerFormat
    {
        static readonly Oid SignatureTimeStampOid = new("1.2.840.113549.1.9.16.2.14");
        // id-aa-signingCertificateV2 (RFC 5035).
        static readonly Oid SigningCertificateV2Oid = new("1.2.840.113549.1.9.16.2.47");
        // id-aa-CMSAlgorithmProtection (RFC 6211).
        static readonly Oid AlgorithmProtectionOid = new("1.2.840.113549.1.9.52");

        /// <summary>
        /// Creates a new instance of the PdfSharpDefaultSigner class.
        /// </summary>
        /// <param name="certificate">The signer's certificate, with its private key.</param>
        /// <param name="digestType">The message digest algorithm. An ML-DSA or SLH-DSA key needs one with at least twice
        /// as many bits as its security level (RFC 9882, RFC 9814): SHA-512 suits all of them.</param>
        /// <param name="timeStampAuthorityUri">The RFC 3161 time-stamp authority to post requests to, or null.</param>
        public PdfSharpDefaultSigner(X509Certificate2 certificate, PdfMessageDigestType digestType, Uri? timeStampAuthorityUri = null)
        {
            Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
            var (keyName, level) = PostQuantumKey(certificate.PublicKey.Oid.Value);
            if (keyName != null && DigestBits(digestType) < 2 * level)
            {
                throw new ArgumentException($"A digest for an {keyName} key needs at least {2 * level} bits (RFC 9882, RFC 9814). " +
                    "Use SHA-512, which suits every ML-DSA and SLH-DSA key.", nameof(digestType));
            }
            _postQuantumKey = keyName != null;
            DigestType = digestType;
#if !NET8_0_OR_GREATER
            // The RFC 3161 types of System.Security.Cryptography.Pkcs exist only for .NET 8 and later here.
            if (timeStampAuthorityUri != null)
                throw new ArgumentException(nameof(timeStampAuthorityUri) + " must be null when using .NET Framework or .NET Standard.");
#endif
            TimeStampAuthorityUri = timeStampAuthorityUri;
        }

        /// <summary>
        /// Gets the name of the certificate.
        /// </summary>
        public string CertificateName => Certificate.GetNameInfo(X509NameType.SimpleName, false) ?? "(undefined)";

        /// <summary>
        /// Gets the format of the signatures; set it when creating the signer. The default,
        /// <see cref="PdfSignatureFormat.Pkcs7Detached"/>, writes the CMS as before 7.10.
        /// <see cref="PdfSignatureFormat.Pades"/> writes a PAdES baseline signature (ETSI.CAdES.detached): B-B, or B-T
        /// with a time-stamp authority. PAdES needs SHA-256 or a stronger digest.
        /// </summary>
        public PdfSignatureFormat Format
        {
            get => _format;
            init
            {
                if (value is not (PdfSignatureFormat.Pkcs7Detached or PdfSignatureFormat.Pades))
                    throw new ArgumentOutOfRangeException(nameof(value), "This signer writes adbe.pkcs7.detached or PAdES signatures.");
                if (value == PdfSignatureFormat.Pades && DigestType == PdfMessageDigestType.SHA1)
                    throw new ArgumentException("PAdES signatures need SHA-256 or a stronger digest; validators reject SHA-1.", nameof(value));
                _format = value;
            }
        }
        readonly PdfSignatureFormat _format = PdfSignatureFormat.Pkcs7Detached;

        /// <summary>
        /// Gets the function that sends an RFC 3161 time-stamp request (a DER-encoded TimeStampReq) to a time-stamp
        /// authority and returns its reply (a DER-encoded TimeStampResp); set it when creating the signer. When it is
        /// set, the signature gets a signature time-stamp from it instead of an HTTP POST to the URI given to the
        /// constructor, for example to add authentication or to use a test authority. It is called once per signature.
        /// Time-stamps need .NET 8 or later. The synchronous <c>Save</c> waits for it: use <c>SaveAsync</c>, or
        /// <c>ConfigureAwait(false)</c> inside it, in applications with a synchronization context (WinForms, WPF).
        /// </summary>
        public Func<byte[], Task<byte[]>>? TimeStampClient
        {
            get => _timeStampClient;
            init
            {
#if !NET8_0_OR_GREATER
                if (value != null)
                    throw new NotSupportedException("Signature time-stamps need .NET 8 or later.");
#endif
                _timeStampClient = value;
            }
        }
        readonly Func<byte[], Task<byte[]>>? _timeStampClient;

        /// <summary>
        /// Gets the number of bytes reserved for the signature time-stamp token; set it when creating the signer. The
        /// default, 16384, holds a token with its authority's certificate chain. Saving fails if a token is larger. A
        /// token with SLH-DSA signatures can be: about 17 KB when the authority's certificate is also signed with
        /// SLH-DSA-SHA2-128s.
        /// </summary>
        public int TimeStampReserve
        {
            get => _timeStampReserve;
            init => _timeStampReserve = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }
        readonly int _timeStampReserve = 16384;

        /// <summary>
        /// Determines the size of the contents to be reserved in the PDF file for the signature.
        /// </summary>
        public async Task<int> GetSignatureSizeAsync()
        {
            if (_signatureSize == 0)
            {
                // The signature size varies with the digest and the certificate: sign an empty stream once, without a
                // time-stamp, so the authority is asked only for the real signature.
                _signatureSize = (await SignAsync([0], timeStamp: false).ConfigureAwait(false)).Length;
                // DSA and ECDSA signature values vary in length (an ECDSA value's two DER integers by up to 4 bytes
                // together), so a few bytes are kept to spare.
                _signatureSize += 8;
            }
            // The token is unsigned data: its size depends on the authority, so a fixed reserve is added.
            return MustAddTimeStamp ? _signatureSize + TimeStampReserve : _signatureSize;
        }
        int _signatureSize;

        /// <summary>
        /// Creates the signature for a stream containing the PDF file.
        /// </summary>
        /// <param name="stream"></param>
        /// <exception cref="InvalidOperationException"></exception>
        /// <exception cref="NotImplementedException"></exception>
        public async Task<byte[]> GetSignatureAsync(Stream stream)
        {
            var content = new byte[stream.Length];
            stream.Position = 0;
            var read = 0;
            while (read < content.Length)
            {
                // A stream may return a partial buffer before reaching EOF.
                // ReSharper disable once MethodHasAsyncOverload
                var count = stream.Read(content, read, content.Length - read);
                if (count == 0)
                    throw new InvalidOperationException($"Tried to read {content.Length} bytes but got {read} bytes.");
                read += count;
            }
            var signature = await SignAsync(content, MustAddTimeStamp).ConfigureAwait(false);
            if (MustAddTimeStamp && _signatureSize > 0 && signature.Length > _signatureSize + TimeStampReserve)
            {
                throw new InvalidOperationException($"The time-stamp authority's token needs {signature.Length - _signatureSize} bytes, " +
                    $"more than the {TimeStampReserve} reserved for it. Create the signer with a larger {nameof(TimeStampReserve)}.");
            }
            return signature;
        }

        async Task<byte[]> SignAsync(byte[] content, bool timeStamp)
        {
            // Sign the byte range.
            var contentInfo = new ContentInfo(content);
            var signedCms = new SignedCms(contentInfo, true);
            var signer = new CmsSigner(Certificate) { DigestAlgorithm = DigestOid() };
            if (_postQuantumKey)
                signer.SignedAttributes.Add(AlgorithmProtection(DigestOid(), Certificate.PublicKey.Oid.Value!));
            if (Format == PdfSignatureFormat.Pades)
            {
                // PAdES baseline (ETSI EN 319 142-1 5.2): signing-certificate-v2 binds the signer's certificate; there is
                // no signing-time attribute, the claimed signing time is the signature dictionary's /M. SignedCms adds
                // content-type and message-digest because there are signed attributes.
                signer.SignedAttributes.Add(SigningCertificateV2(Certificate));
            }
            else
            {
                signer.UnsignedAttributes.Add(new Pkcs9SigningTime());
            }

            signedCms.ComputeSignature(signer, true);

            if (timeStamp)
                await AddTimeStampAsync(signedCms).ConfigureAwait(false);
            return signedCms.Encode();
        }

        X509Certificate2 Certificate { get; }

        PdfMessageDigestType DigestType { get; }

        readonly bool _postQuantumKey;

        Uri? TimeStampAuthorityUri { get; }

        bool MustAddTimeStamp => TimeStampAuthorityUri is not null || TimeStampClient is not null;

        Oid DigestOid() => DigestType switch
        {
            PdfMessageDigestType.SHA1 => Oid.FromFriendlyName("sha1", OidGroup.HashAlgorithm),
            PdfMessageDigestType.SHA256 => Oid.FromFriendlyName("sha256", OidGroup.HashAlgorithm),
            PdfMessageDigestType.SHA384 => Oid.FromFriendlyName("sha384", OidGroup.HashAlgorithm),
            PdfMessageDigestType.SHA512 => Oid.FromFriendlyName("sha512", OidGroup.HashAlgorithm),
            _ => throw new NotSupportedException($"Digest type {DigestType} not supported by this signer.")
        };

        static int DigestBits(PdfMessageDigestType digestType) => digestType switch
        {
            PdfMessageDigestType.SHA1 => 160,
            PdfMessageDigestType.SHA256 => 256,
            PdfMessageDigestType.SHA384 => 384,
            PdfMessageDigestType.SHA512 => 512,
            _ => 0
        };

        /// <summary>
        /// The parameter set and the security level in bits of an ML-DSA or SLH-DSA key; no name for any other key. The
        /// OIDs are 2.16.840.1.101.3.4.3.17 to .19 for ML-DSA-44, -65 and -87 (RFC 9882), and .20 to .31 for SLH-DSA:
        /// SHA2, then SHAKE, each with 128s, 128f, 192s, 192f, 256s and 256f (RFC 9814).
        /// </summary>
        static (string? Name, int Level) PostQuantumKey(string? oid)
        {
            const string prefix = "2.16.840.1.101.3.4.3.";
            if (oid == null || !oid.StartsWith(prefix, StringComparison.Ordinal)
                || !int.TryParse(oid.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int arc))
            {
                return (null, 0);
            }
            switch (arc)
            {
                case 17:
                    return ("ML-DSA-44", 128);
                case 18:
                    return ("ML-DSA-65", 192);
                case 19:
                    return ("ML-DSA-87", 256);
                case >= 20 and <= 31:
                    int index = arc - 20;
                    int level = 128 + 64 * (index % 6 / 2);
                    string family = index < 6 ? "SHA2" : "SHAKE";
                    char variant = index % 2 == 0 ? 's' : 'f';
                    return ($"SLH-DSA-{family}-{level}{variant}", level);
                default:
                    return (null, 0);
            }
        }

        HashAlgorithmName HashAlgorithm() => DigestType switch
        {
            PdfMessageDigestType.SHA1 => HashAlgorithmName.SHA1,
            PdfMessageDigestType.SHA256 => HashAlgorithmName.SHA256,
            PdfMessageDigestType.SHA384 => HashAlgorithmName.SHA384,
            PdfMessageDigestType.SHA512 => HashAlgorithmName.SHA512,
            _ => throw new NotSupportedException($"Digest type {DigestType} not supported by this signer.")
        };

        /// <summary>
        /// The signing-certificate-v2 attribute (RFC 5035 5.4): one ESSCertIDv2 with the SHA-256 hash of the certificate
        /// (the default algorithm, so it is not written) and the issuer and serial number.
        /// </summary>
        static AsnEncodedData SigningCertificateV2(X509Certificate2 certificate)
        {
            byte[] hash;
            using (var sha256 = SHA256.Create())
                hash = sha256.ComputeHash(certificate.RawData);
            // GetSerialNumber is little-endian two's complement; a BigInteger also takes serials that a non-conforming
            // CA encoded with redundant leading bytes, which the DER writer would refuse as raw bytes.
            var serial = new System.Numerics.BigInteger(certificate.GetSerialNumber());

            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())           // SigningCertificateV2
            using (writer.PushSequence())           // certs: SEQUENCE OF ESSCertIDv2
            using (writer.PushSequence())           // ESSCertIDv2
            {
                writer.WriteOctetString(hash);
                using (writer.PushSequence())       // issuerSerial: IssuerSerial
                {
                    using (writer.PushSequence())   // issuer: GeneralNames
                    {
                        // directoryName [4] Name; Name is a CHOICE, so the tag is explicit.
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
                            writer.WriteEncodedValue(certificate.IssuerName.RawData);
                    }
                    writer.WriteInteger(serial);
                }
            }
            return new AsnEncodedData(SigningCertificateV2Oid, writer.Encode());
        }

        /// <summary>
        /// The CMSAlgorithmProtection attribute (RFC 6211), which RFC 9882 says should be signed with ML-DSA: a copy of
        /// the SignerInfo's digestAlgorithm and, tagged [1] IMPLICIT, of its signatureAlgorithm. For ML-DSA and SLH-DSA
        /// keys, .NET writes the key's own OID as the signature algorithm, and neither identifier has parameters
        /// (RFC 9882, RFC 9814). It is signed for these keys only, so other signatures stay as they were.
        /// </summary>
        static AsnEncodedData AlgorithmProtection(Oid digestAlgorithm, string signatureAlgorithm)
        {
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                    writer.WriteObjectIdentifier(digestAlgorithm.Value!);
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                    writer.WriteObjectIdentifier(signatureAlgorithm);
            }
            return new AsnEncodedData(AlgorithmProtectionOid, writer.Encode());
        }

        /// <summary>
        /// Adds a signature time-stamp (RFC 3161, the signature-time-stamp unsigned attribute of RFC 5126 / EN 319 122-1)
        /// over the signature value.
        /// </summary>
        async Task AddTimeStampAsync(SignedCms signedCms)
        {
#if !NET8_0_OR_GREATER
            await Task.CompletedTask.ConfigureAwait(false);
            throw new NotSupportedException("Signature time-stamps need .NET 8 or later.");
#else
            // A nonce pairs the request with the reply.
            var nonce = new byte[8];
            using (var random = RandomNumberGenerator.Create())
                random.GetBytes(nonce);

            var signerInfo = signedCms.SignerInfos[0];
            var request = Rfc3161TimestampRequest.CreateFromSignerInfo(
                signerInfo,
                HashAlgorithm(),
                requestSignerCertificates: true, // Ask the TSA to embed its signing certificate in the token.
                nonce: nonce);

            byte[] reply;
            if (TimeStampClient is not null)
                reply = await TimeStampClient(request.Encode()).ConfigureAwait(false);
            else
                reply = await TimeStampAuthority.PostAsync(TimeStampAuthorityUri!, request.Encode()).ConfigureAwait(false);
            var token = request.ProcessResponse(reply, out _);

            // The time-stamp token goes into the signer's unsigned attributes.
            signerInfo.AddUnsignedAttribute(new AsnEncodedData(SignatureTimeStampOid, token.AsSignedCms().Encode()));
#endif
        }
    }
}
