// Signed files made once with ML-DSA-65 and SLH-DSA-SHA2-128s (Assets/PostQuantum, written by the generator below), so
// that every target checks the same bytes, net472 and net8.0 included, where the test PKI cannot make these certificates.
// Where .NET has the algorithm the signature is Valid with its CRLs used (FreePDF checks their signatures itself), and
// Invalid with one byte changed; where it does not, both are Indeterminate. Before, FreePDF did not use CRLs signed with
// ML-DSA or SLH-DSA, and on .NET Framework a genuine SLH-DSA signature was Invalid. With FREEPDF_EXPECT_MLDSA=1 or
// FREEPDF_EXPECT_SLHDSA=1 a platform without the algorithm fails instead. Original test code; MIT, see LICENSE.
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class PostQuantumFixtureTests
{
    static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "PostQuantum", name);

    static bool HasMLDsa => MLDsa.IsSupported;

#if NET10_0_OR_GREATER
    static bool HasSlhDsa => SlhDsa.IsSupported;
#else
    static bool HasSlhDsa => false;   // FreePDF checks SLH-DSA on .NET 10 only
#endif

    [Theory]
    [InlineData("mldsa65", "ML-DSA")]
    [InlineData("slhdsa-sha2-128s", "SLH-DSA")]
    public async Task A_post_quantum_signature_is_valid_where_the_platform_checks_it_and_indeterminate_elsewhere(string name, string algorithm)
    {
        bool supported = Supported(algorithm);
        var pdf = File.ReadAllBytes(Asset(name + ".pdf"));

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(pdf, Options(name)));

        if (supported)
        {
            Assert.True(result.Status == PdfSignatureStatus.Valid, string.Join(" | ", result.Reasons));
            Assert.True(result.Intact);
            Assert.Equal(PdfRevocationStatus.Good, result.Revocation);
        }
        else
        {
            Assert.Equal(PdfSignatureStatus.Indeterminate, result.Status);
            Assert.False(result.Intact);
            Assert.Contains(result.Reasons, reason => reason.Contains(algorithm));
        }
    }

    [Theory]
    [InlineData("mldsa65", "ML-DSA")]
    [InlineData("slhdsa-sha2-128s", "SLH-DSA")]
    public async Task A_changed_post_quantum_signature_is_invalid_where_the_platform_checks_it_and_indeterminate_elsewhere(string name,
        string algorithm)
    {
        bool supported = Supported(algorithm);
        var pdf = ChangeSignatureValue(File.ReadAllBytes(Asset(name + ".pdf")));

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(pdf, Options(name)));

        Assert.Equal(supported ? PdfSignatureStatus.Invalid : PdfSignatureStatus.Indeterminate, result.Status);
    }

    // A document time-stamp made with the algorithm: Valid where it is checked, which needs .NET 8 or later as well,
    // Indeterminate elsewhere. Before, every document time-stamp was Invalid on .NET Framework (netstandard2.0).
    [Theory]
    [InlineData("mldsa65", "ML-DSA")]
    [InlineData("slhdsa-sha2-128s", "SLH-DSA")]
    public async Task A_post_quantum_document_time_stamp_is_valid_where_the_platform_checks_it_and_indeterminate_elsewhere(string name,
        string algorithm)
    {
#if NET8_0_OR_GREATER
        bool checks = Supported(algorithm);
#else
        bool checks = false;   // document time-stamps are checked on .NET 8 or later
#endif
        var pdf = File.ReadAllBytes(Asset(name + "-document-timestamp.pdf"));

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(pdf, Options(name, PdfRevocationCheck.None)));

        Assert.True(result.Status == (checks ? PdfSignatureStatus.Valid : PdfSignatureStatus.Indeterminate), string.Join(" | ", result.Reasons));
    }

    // Whether the platform has the algorithm; a failure when the environment says it must.
    static bool Supported(string algorithm)
    {
        bool supported = algorithm == "ML-DSA" ? HasMLDsa : HasSlhDsa;
        string expect = algorithm == "ML-DSA" ? "FREEPDF_EXPECT_MLDSA" : "FREEPDF_EXPECT_SLHDSA";
        Assert.True(supported || Environment.GetEnvironmentVariable(expect) != "1", $"{expect}=1, but this platform has no {algorithm}.");
        return supported;
    }

    // The fixture's root; the intermediate and, in the signed files, the CRLs are in the file's DSS.
    static PdfSignatureVerificationOptions Options(string name, PdfRevocationCheck revocation = PdfRevocationCheck.Document) => new()
    {
        TrustedRoots = [Load(File.ReadAllBytes(Asset(name + "-root.cer")))],
        Revocation = revocation,
    };

    static X509Certificate2 Load(byte[] der)
    {
#if NET10_0_OR_GREATER
        return X509CertificateLoader.LoadCertificate(der);
#else
        return new X509Certificate2(der);
#endif
    }

    // One byte of the CMS signature value changed. The fixtures have no unsigned attributes, so the signature value is
    // the last field of the SignerInfo and so of the CMS; the rest of /Contents is zero padding.
    internal static byte[] ChangeSignatureValue(byte[] pdf)
    {
        var text = System.Text.Encoding.GetEncoding("ISO-8859-1").GetString(pdf);
        var match = System.Text.RegularExpressions.Regex.Match(text, @"/Contents\s*<([0-9A-Fa-f]+)>");
        var hex = match.Groups[1].Value;
        var cms = new byte[hex.Length / 2];
        for (int i = 0; i < cms.Length; i++)
            cms[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
        int length = new System.Formats.Asn1.AsnReader(cms, System.Formats.Asn1.AsnEncodingRules.DER).ReadEncodedValue().Length;
        int at = match.Groups[1].Index + 2 * (length - 5);
        var changed = (byte[])pdf.Clone();
        changed[at] = (byte)(changed[at] == (byte)'0' ? '1' : '0');
        return changed;
    }

#if NET10_0_OR_GREATER
    // Writes the fixtures into the source tree: FREEPDF_WRITE_PQ_FIXTURES=1 dotnet test -f net10.0 --filter
    // "FullyQualifiedName~PostQuantumFixtureTests.Write_the_fixtures" on a platform with both algorithms (Linux with
    // OpenSSL 3.5 or later). A B-B signature with SHA-512 in a PKI of one algorithm whose certificates run to 2036; the
    // intermediate, the root and their CRLs go in the DSS. And a document time-stamp by the PKI's authority.
    [WriteFixturesFact]
    public void Write_the_fixtures()
    {
        TestFonts.Initialize();
        var folder = Path.Combine(SourceFolder(), "Assets", "PostQuantum");
        Directory.CreateDirectory(folder);
        foreach (var (algorithm, name) in new[] { (TestKeyAlgorithm.MLDsa65, "mldsa65"), (TestKeyAlgorithm.SlhDsaSha2_128s, "slhdsa-sha2-128s") })
        {
            using var pki = new TestPki(TimeSpan.FromDays(3650), algorithm);
            var signed = PostQuantumSignatureTests.SignForFixture(pki);
            File.WriteAllBytes(Path.Combine(folder, name + ".pdf"), signed);
            File.WriteAllBytes(Path.Combine(folder, name + "-document-timestamp.pdf"), PostQuantumSignatureTests.DocumentTimeStampForFixture(pki));
            File.WriteAllBytes(Path.Combine(folder, name + "-root.cer"), pki.Root.RawData);
        }
    }

    static string SourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    sealed class WriteFixturesFactAttribute : FactAttribute
    {
        public WriteFixturesFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FREEPDF_WRITE_PQ_FIXTURES") != "1")
                Skip = "Writes Assets/PostQuantum; set FREEPDF_WRITE_PQ_FIXTURES=1 to run.";
        }
    }
#endif
}
