// FreePDF - MIT, see the LICENSE file in the solution root.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfSharp.Pdf.Signatures
{
    /// <summary>
    /// ML-DSA (FIPS 204) and SLH-DSA (FIPS 205) signatures through .NET, for the verifier: whether this platform checks
    /// them, and the checks of certificate, CRL and OCSP signatures made with them.
    /// <list type="bullet">
    /// <item>ML-DSA: System.Security.Cryptography.MLDsa, part of .NET 10 and, for the other targets, of
    /// Microsoft.Bcl.Cryptography, which System.Security.Cryptography.Pkcs brings. .NET 10 has it with OpenSSL 3.5 or
    /// later and on Windows versions whose CNG has it (Windows Server 2025 with current updates); the package has it on
    /// those Windows versions only. Only members .NET does not mark experimental are used.</item>
    /// <item>SLH-DSA: .NET 10's SlhDsa, which .NET 10 marks experimental (SYSLIB5006), with OpenSSL 3.5 or later only;
    /// Windows has none. Its use is kept to two methods that are not inlined, so that a later runtime that changes the
    /// type makes SLH-DSA "cannot check" instead of breaking the verifier.</item>
    /// </list>
    /// </summary>
    static class PostQuantumSupport
    {
        const string Prefix = "2.16.840.1.101.3.4.3.";

        static readonly Lazy<bool> s_mlDsa = new(() => Supported(MLDsaIsSupported));
        static readonly Lazy<bool> s_slhDsa = new(() => Supported(SlhDsaIsSupported));

        /// <summary>Whether .NET checks ML-DSA signatures on this platform.</summary>
        public static bool HasMLDsa => s_mlDsa.Value;

        /// <summary>Whether .NET checks SLH-DSA signatures on this platform.</summary>
        public static bool HasSlhDsa => s_slhDsa.Value;

        /// <summary>id-ml-dsa-44, -65 and -87 (2.16.840.1.101.3.4.3.17 to .19).</summary>
        public static bool IsMLDsa(string? oid) => Arc(oid) is >= 17 and <= 19;

        /// <summary>The twelve SLH-DSA parameter sets, SHA2 and SHAKE (2.16.840.1.101.3.4.3.20 to .31).</summary>
        public static bool IsSlhDsa(string? oid) => Arc(oid) is >= 20 and <= 31;

        /// <summary>
        /// "ML-DSA" or "SLH-DSA" when the signature algorithm is one of them and this platform cannot check it; null
        /// otherwise.
        /// </summary>
        public static string? MissingAlgorithm(string? oid)
        {
            if (IsMLDsa(oid) && !HasMLDsa)
                return "ML-DSA";
            if (IsSlhDsa(oid) && !HasSlhDsa)
                return "SLH-DSA";
            return null;
        }

        // The last arc of an OID under 2.16.840.1.101.3.4.3 (NIST signature algorithms); 0 for any other OID.
        static int Arc(string? oid)
        {
            if (oid == null || !oid.StartsWith(Prefix, StringComparison.Ordinal))
                return 0;
            return int.TryParse(oid.Substring(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int arc) ? arc : 0;
        }

        /// <summary>
        /// An ML-DSA signature by the certificate's key. RFC 9881: the key's algorithm is the signature's OID, without
        /// parameters, and its BIT STRING holds the raw public key.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool VerifyMLDsa(X509Certificate2 signer, string oid, byte[] data, byte[] signature)
        {
            if (!HasMLDsa || !KeyMatches(signer, oid))
                return false;
            var parameterSet = MLDsaAlgorithm.MLDsa87;
            if (oid == Prefix + "17")
                parameterSet = MLDsaAlgorithm.MLDsa44;
            else if (oid == Prefix + "18")
                parameterSet = MLDsaAlgorithm.MLDsa65;
            using var key = MLDsa.ImportMLDsaPublicKey(parameterSet, signer.PublicKey.EncodedKeyValue.RawData);
            return key.VerifyData(data, signature);
        }

        /// <summary>An SLH-DSA signature by the certificate's key, whose algorithm must be the signature's.</summary>
        public static bool VerifySlhDsa(X509Certificate2 signer, string oid, byte[] data, byte[] signature)
        {
#if NET10_0_OR_GREATER
            if (!HasSlhDsa || !KeyMatches(signer, oid))
                return false;
            try
            {
                return VerifySlhDsaCore(signer, data, signature);
            }
            catch (Exception ex) when (ex is MissingMemberException or TypeLoadException)
            {
                return false;
            }
#else
            return false;
#endif
        }

        // The certificate's key is of the signature's algorithm and has no parameters, as RFC 9881 requires for ML-DSA
        // keys (.NET's own SubjectPublicKeyInfo import refuses parameters for both algorithms). The ML-DSA check imports
        // the raw key, so they would go unchecked otherwise.
        static bool KeyMatches(X509Certificate2 signer, string oid)
        {
            var key = signer.PublicKey;
            return key.Oid.Value == oid && (key.EncodedParameters == null || key.EncodedParameters.RawData.Length == 0);
        }

        // False also when the type or the assembly is not there or does not have the member.
        static bool Supported(Func<bool> isSupported)
        {
            try
            {
                return isSupported();
            }
            catch (Exception ex) when (ex is MissingMemberException or TypeLoadException or FileNotFoundException or FileLoadException
                                           or PlatformNotSupportedException)
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool MLDsaIsSupported() => MLDsa.IsSupported;

#if NET10_0_OR_GREATER
#pragma warning disable SYSLIB5006 // SlhDsa is experimental in .NET 10; see the class comment.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool SlhDsaIsSupported() => SlhDsa.IsSupported;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool VerifySlhDsaCore(X509Certificate2 signer, byte[] data, byte[] signature)
        {
            using var key = SlhDsa.ImportSubjectPublicKeyInfo(signer.PublicKey.ExportSubjectPublicKeyInfo());
            return key.VerifyData(data, signature);
        }
#pragma warning restore SYSLIB5006
#else
        static bool SlhDsaIsSupported() => false;
#endif
    }
}
