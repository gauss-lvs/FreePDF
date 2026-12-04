// Keys for the test PKI and the certificates made with them: RSA with PKCS #1 v1.5 or RSASSA-PSS, ML-DSA-65 and
// SLH-DSA-SHA2-128s. Certificates go through an X509SignatureGenerator of the key. The PKI makes ML-DSA and SLH-DSA
// certificates on net10.0 only: .NET 8's CertificateRequest writes a public key without parameters (RFC 9881) as an
// invalid empty value. Assets/PostQuantum covers the other targets. Original test code; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace FreePDF.RegressionTests;

public enum TestKeyAlgorithm
{
    /// <summary>RSA 2048 with PKCS #1 v1.5 and SHA-256.</summary>
    Rsa,
    /// <summary>RSA 2048 with RSASSA-PSS: SHA-256, MGF1 with SHA-256, a 32-byte salt (RFC 4055).</summary>
    RsaPss,
    /// <summary>ML-DSA-65 (FIPS 204, RFC 9881).</summary>
    MLDsa65,
    /// <summary>SLH-DSA-SHA2-128s (FIPS 205); net10.0 only.</summary>
    SlhDsaSha2_128s,
}

public sealed class TestKey : IDisposable
{
    public const string MLDsa65Oid = "2.16.840.1.101.3.4.3.18";
    public const string SlhDsaSha2_128sOid = "2.16.840.1.101.3.4.3.20";

    readonly RSA? _rsa;
    readonly MLDsa? _mlDsa;
#if NET10_0_OR_GREATER
    readonly SlhDsa? _slhDsa;
#endif

    TestKey(TestKeyAlgorithm algorithm)
    {
        Algorithm = algorithm;
        switch (algorithm)
        {
            case TestKeyAlgorithm.Rsa:
            case TestKeyAlgorithm.RsaPss:
                _rsa = RSA.Create(2048);
                break;
            case TestKeyAlgorithm.MLDsa65:
                _mlDsa = MLDsa.GenerateKey(MLDsaAlgorithm.MLDsa65);
                break;
#if NET10_0_OR_GREATER
            case TestKeyAlgorithm.SlhDsaSha2_128s:
                _slhDsa = SlhDsa.GenerateKey(SlhDsaAlgorithm.SlhDsaSha2_128s);
                break;
#endif
            default:
                throw new PlatformNotSupportedException($"{algorithm} keys are made on net10.0 only.");
        }
    }

    public TestKeyAlgorithm Algorithm { get; }

    public static TestKey Create(TestKeyAlgorithm algorithm) => new(algorithm);

    /// <summary>Whether this platform signs and checks with the algorithm.</summary>
    public static bool IsSupported(TestKeyAlgorithm algorithm) => algorithm switch
    {
        TestKeyAlgorithm.MLDsa65 => MLDsa.IsSupported,
#if NET10_0_OR_GREATER
        TestKeyAlgorithm.SlhDsaSha2_128s => SlhDsa.IsSupported,
#else
        TestKeyAlgorithm.SlhDsaSha2_128s => false,
#endif
        _ => true,
    };

    /// <summary>The AlgorithmIdentifier (DER) of this key's signatures.</summary>
    public byte[] SignatureAlgorithm => Algorithm switch
    {
        TestKeyAlgorithm.Rsa => AlgorithmIdentifier("1.2.840.113549.1.1.11", withNull: true),
        TestKeyAlgorithm.RsaPss => PssAlgorithmIdentifier(32),
        TestKeyAlgorithm.MLDsa65 => AlgorithmIdentifier(MLDsa65Oid, withNull: false),
        _ => AlgorithmIdentifier(SlhDsaSha2_128sOid, withNull: false),
    };

    public byte[] Sign(byte[] data)
    {
        if (_rsa != null)
            return _rsa.SignData(data, HashAlgorithmName.SHA256, Algorithm == TestKeyAlgorithm.RsaPss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
        if (_mlDsa != null)
            return _mlDsa.SignData(data);
#if NET10_0_OR_GREATER
        return _slhDsa!.SignData(data);
#else
        throw new PlatformNotSupportedException();
#endif
    }

    /// <summary>The ML-DSA public key with NULL parameters, which RFC 9881 forbids.</summary>
    public PublicKey PublicKeyWithNullParameters
        => new(new Oid(MLDsa65Oid), new AsnEncodedData([0x05, 0x00]), new AsnEncodedData(_mlDsa!.ExportMLDsaPublicKey()));

    public PublicKey PublicKey
    {
        get
        {
            if (_rsa != null)
                return new PublicKey(_rsa);
            if (_mlDsa != null)
            {
                // RFC 9881: the algorithm's OID without parameters and the raw public key.
                var writer = new AsnWriter(AsnEncodingRules.DER);
                using (writer.PushSequence())
                {
                    using (writer.PushSequence())
                        writer.WriteObjectIdentifier(MLDsa65Oid);
                    writer.WriteBitString(_mlDsa.ExportMLDsaPublicKey());
                }
                return PublicKey.CreateFromSubjectPublicKeyInfo(writer.Encode(), out _);
            }
#if NET10_0_OR_GREATER
            return PublicKey.CreateFromSubjectPublicKeyInfo(_slhDsa!.ExportSubjectPublicKeyInfo(), out _);
#else
            throw new PlatformNotSupportedException();
#endif
        }
    }

    /// <summary>Signs certificates and CRLs with this key.</summary>
    public X509SignatureGenerator Generator => new KeyGenerator(this, null);

    /// <summary>
    /// Signs with RSASSA-PSS and a 32-byte salt, but its AlgorithmIdentifier gives a 64-byte salt: a parameter set .NET, and
    /// so FreePDF, does not verify. A signature it makes is one FreePDF cannot check, whatever it holds.
    /// </summary>
    public X509SignatureGenerator UnverifiablePssGenerator => _rsa != null
        ? new KeyGenerator(this, PssAlgorithmIdentifier(64))
        : throw new InvalidOperationException("RSA keys only.");

    /// <summary>The PSS signature that <see cref="UnverifiablePssGenerator"/> makes.</summary>
    public byte[] SignPss(byte[] data) => _rsa!.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    public static byte[] UnverifiablePssAlgorithm => PssAlgorithmIdentifier(64);

    /// <summary>The certificate with this key as its private key.</summary>
    public X509Certificate2 Attach(X509Certificate2 certificate)
    {
        if (_rsa != null)
            return certificate.CopyWithPrivateKey(_rsa);
        if (_mlDsa != null)
            return certificate.CopyWithPrivateKey(_mlDsa);
#if NET10_0_OR_GREATER
        return certificate.CopyWithPrivateKey(_slhDsa!);
#else
        throw new PlatformNotSupportedException();
#endif
    }

    static byte[] AlgorithmIdentifier(string oid, bool withNull)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            if (withNull)
                writer.WriteNull();
        }
        return writer.Encode();
    }

    // id-RSASSA-PSS with SHA-256, MGF1 with SHA-256 and the given salt length (RFC 4055 3.1).
    static byte[] PssAlgorithmIdentifier(int saltLength)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.1.10");
            using (writer.PushSequence())
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    writer.WriteNull();
                }
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.1.8");
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                        writer.WriteNull();
                    }
                }
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, true)))
                    writer.WriteInteger(saltLength);
            }
        }
        return writer.Encode();
    }

    sealed class KeyGenerator(TestKey key, byte[]? pssLabel) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm) => pssLabel ?? key.SignatureAlgorithm;

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => pssLabel != null ? key.SignPss(data) : key.Sign(data);

        protected override PublicKey BuildPublicKey() => key.PublicKey;
    }

    public void Dispose()
    {
        _rsa?.Dispose();
        _mlDsa?.Dispose();
#if NET10_0_OR_GREATER
        _slhDsa?.Dispose();
#endif
    }
}

/// <summary>A fact that runs where the platform has the key algorithm; skipped elsewhere, unless the environment says it
/// must be there (FREEPDF_EXPECT_MLDSA=1, FREEPDF_EXPECT_SLHDSA=1), when it runs and fails. ML-DSA and SLH-DSA run on
/// net10.0 only (see the file comment).</summary>
public sealed class KeyAlgorithmFactAttribute : FactAttribute
{
    public KeyAlgorithmFactAttribute(TestKeyAlgorithm algorithm)
    {
#if !NET10_0_OR_GREATER
        if (algorithm is TestKeyAlgorithm.MLDsa65 or TestKeyAlgorithm.SlhDsaSha2_128s)
        {
            Skip = $"The test PKI makes {algorithm} certificates on net10.0 only; PostQuantumFixtureTests covers this target.";
            return;
        }
#endif
        if (!TestKey.IsSupported(algorithm) && !KeyAlgorithms.Expected(algorithm))
            Skip = $"This platform has no {algorithm}.";
    }
}

static class KeyAlgorithms
{
    public static bool Expected(TestKeyAlgorithm algorithm) => algorithm switch
    {
        TestKeyAlgorithm.MLDsa65 => Environment.GetEnvironmentVariable("FREEPDF_EXPECT_MLDSA") == "1",
        TestKeyAlgorithm.SlhDsaSha2_128s => Environment.GetEnvironmentVariable("FREEPDF_EXPECT_SLHDSA") == "1",
        _ => false,
    };
}
#endif
