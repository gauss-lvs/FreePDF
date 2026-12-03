// A stream without data in the document security store's /Certs (7.19.0). Before .NET 9 FreePDF loaded certificates
// with new X509Certificate2(data), which gives an empty certificate for no data where the loader of .NET 9 and later
// throws: the empty certificate was kept, and on .NET 8 Windows the check then failed with a NullReferenceException, so
// every signature of the file was Indeterminate. Original fixtures, self-signed identities; MIT, see LICENSE.
#if NET8_0_OR_GREATER
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Signatures;
using Xunit;

namespace FreePDF.RegressionTests;

public class DssEmptyCertificateTests
{
    [Fact]
    public async Task An_empty_certificate_stream_in_the_DSS_is_left_out()
    {
        using var certificate = SelfSigned();
        var signed = Update(PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(Blank()), PdfDocumentOpenMode.Append), document =>
            DigitalSignatureHandler.ForDocument(document, new PdfSharpDefaultSigner(certificate, PdfMessageDigestType.SHA256),
                new DigitalSignatureOptions()));
        var withEmpty = Update(PdfReader.Open(new MemoryStream(signed), PdfDocumentOpenMode.Append), document =>
        {
            var empty = new PdfDictionary(document);
            empty.CreateStream([]);
            document.Internals.AddObject(empty);
            var dss = new PdfDictionary(document);
            dss.Elements["/Certs"] = new PdfArray(document, empty.Reference!);
            document.Internals.AddObject(dss);
            document.Catalog.Elements["/DSS"] = dss.Reference;
        });

        var result = Assert.Single(await PdfSignatureVerifier.VerifyAsync(withEmpty, new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }));

        Assert.Equal(PdfSignatureStatus.Valid, result.Status);
    }

    static byte[] Blank()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static byte[] Update(PdfDocument document, Action<PdfDocument> change)
    {
        using (document)
        {
            change(document);
            using var output = new MemoryStream();
            document.Save(output);
            return output.ToArray();
        }
    }

    static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=FreePDF empty DSS certificate test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
#endif
