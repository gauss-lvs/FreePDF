// A stream's /Filter may be an indirect reference (ISO 32000-1 7.3.10 allows any value to be indirect). In a file
// encrypted with crypt filters (encryption V4 or V5) whose stream names its filter through a reference to a later
// object, opening threw an InvalidOperationException ("Indirect reference without value") with every password, while
// the same file without encryption opened. FreePDF writes such a file itself. Found on 7.20.0.
// Original fixtures; MIT, see LICENSE.
using System.Diagnostics;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Filters;
using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Security;
using Xunit;

namespace FreePDF.RegressionTests;

public class EncryptedIndirectFilterTests
{
    const string Text = "The data behind an indirect /Filter.";

    static byte[] Compressed() => Filtering.FlateDecode.Encode(Encoding.ASCII.GetBytes(Text), PdfFlateEncodeMode.Default);

    // A stream object whose /Filter refers to a name object written after it.
    static byte[] FileWithIndirectFilter(PdfDefaultEncryption encryption)
    {
        using var document = new PdfDocument();
        document.AddPage();
        var holder = new PdfDictionary(document);
        document.Internals.AddObject(holder);
        holder.CreateStream(Compressed());
        var filter = new PdfNameObject(document, "/FlateDecode");
        holder.Elements["/Filter"] = filter.Reference;
        document.Internals.Catalog.Elements["/ProbeStream"] = holder.Reference;
        Assert.True(filter.Reference!.ObjectNumber > holder.Reference!.ObjectNumber);
        if (encryption != PdfDefaultEncryption.None)
        {
            document.SecurityHandler.SetEncryption(encryption);
            document.SecuritySettings.UserPassword = "user";
            document.SecuritySettings.OwnerPassword = "owner";
        }
        var saved = new MemoryStream();
        document.Save(saved);
        return saved.ToArray();
    }

    public static TheoryData<PdfDefaultEncryption, PdfDocumentOpenMode, string> Cases()
    {
        var data = new TheoryData<PdfDefaultEncryption, PdfDocumentOpenMode, string>();
        foreach (var encryption in new[] { PdfDefaultEncryption.None, PdfDefaultEncryption.V1, PdfDefaultEncryption.V2With128Bits,
                     PdfDefaultEncryption.V4UsingRC4, PdfDefaultEncryption.V4UsingAES, PdfDefaultEncryption.V5 })
        {
            data.Add(encryption, PdfDocumentOpenMode.Import, "user");
            data.Add(encryption, PdfDocumentOpenMode.Modify, "owner");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stream_whose_filter_is_an_indirect_reference_opens_and_reads(PdfDefaultEncryption encryption, PdfDocumentOpenMode mode, string password)
    {
        var bytes = FileWithIndirectFilter(encryption);

        using var document = encryption == PdfDefaultEncryption.None
            ? PdfReader.Open(new MemoryStream(bytes), mode)
            : PdfReader.Open(new MemoryStream(bytes), password, mode);
        var stream = document.Internals.Catalog.Elements.GetDictionary("/ProbeStream")!.Stream!;

        Assert.Equal(Text, Encoding.ASCII.GetString(stream.UnfilteredValue));
    }

    // Decryption reads a stream's own /Type too (cross-reference, metadata and embedded file streams), so a /Type that
    // refers to an object written after the stream must be read first. With "after crypt", /Filter is [/Crypt R] with
    // the Identity filter and R also refers to a later object; only that reference made the stream wait before.
    [Theory]
    [InlineData(PdfDefaultEncryption.V4UsingRC4, "/Holder", false)]
    [InlineData(PdfDefaultEncryption.V4UsingAES, "/Holder", false)]
    [InlineData(PdfDefaultEncryption.V5, "/Holder", false)]
    [InlineData(PdfDefaultEncryption.V4UsingAES, "/EmbeddedFile", false)]
    [InlineData(PdfDefaultEncryption.V5, "/EmbeddedFile", false)]
    [InlineData(PdfDefaultEncryption.V4UsingAES, "/Metadata", false)]
    [InlineData(PdfDefaultEncryption.V5, "/Metadata", false)]
    [InlineData(PdfDefaultEncryption.V4UsingAES, "/Holder", true)]
    [InlineData(PdfDefaultEncryption.V5, "/Holder", true)]
    public void A_stream_whose_type_is_an_indirect_reference_opens_and_reads(PdfDefaultEncryption encryption, string type, bool afterCrypt)
    {
        byte[] bytes;
        using (var document = new PdfDocument())
        {
            document.AddPage();
            var holder = new PdfDictionary(document);
            document.Internals.AddObject(holder);
            holder.CreateStream(Encoding.ASCII.GetBytes(Text));
            var typeName = new PdfNameObject(document, type);
            holder.Elements["/Type"] = typeName.Reference;
            if (afterCrypt)
            {
                holder.Elements["/Filter"] = new PdfArray(document, new PdfName("/Crypt"),
                    new PdfNameObject(document, "/ASCIIHexDecode").Reference!);
                var identity = new PdfDictionary(document);
                identity.Elements["/Name"] = new PdfName("/Identity");
                holder.Elements["/DecodeParms"] = new PdfArray(document, identity, PdfNull.Value);
            }
            document.Internals.Catalog.Elements["/ProbeStream"] = holder.Reference;
            Assert.True(typeName.Reference!.ObjectNumber > holder.Reference!.ObjectNumber);
            document.SecurityHandler.SetEncryption(encryption);
            document.SecuritySettings.UserPassword = "user";
            document.SecuritySettings.OwnerPassword = "owner";
            var saved = new MemoryStream();
            document.Save(saved);
            bytes = saved.ToArray();
        }

        using var opened = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import);
        var stream = opened.Internals.Catalog.Elements.GetDictionary("/ProbeStream")!.Stream!;

        Assert.Equal(Text, Encoding.ASCII.GetString(stream.Value));
    }

    // Saved again with its encryption, in Modify mode and as an incremental update in Append mode.
    [Theory]
    [InlineData(PdfDefaultEncryption.V4UsingRC4, PdfDocumentOpenMode.Modify)]
    [InlineData(PdfDefaultEncryption.V4UsingAES, PdfDocumentOpenMode.Modify)]
    [InlineData(PdfDefaultEncryption.V5, PdfDocumentOpenMode.Modify)]
    [InlineData(PdfDefaultEncryption.V4UsingAES, PdfDocumentOpenMode.Append)]
    [InlineData(PdfDefaultEncryption.V5, PdfDocumentOpenMode.Append)]
    public void Saving_again_encrypted_keeps_the_stream_readable(PdfDefaultEncryption encryption, PdfDocumentOpenMode mode)
    {
        var bytes = FileWithIndirectFilter(encryption);
        var resaved = new MemoryStream();
        using (var document = PdfReader.Open(new MemoryStream(bytes), "owner", mode, new PdfReaderOptions { DoNotResetEncryption = true }))
        {
            document.Info.Title = "Saved again";
            document.Save(resaved);
        }

        Assert.Throws<PdfReaderException>(() => PdfReader.Open(new MemoryStream(resaved.ToArray()), PdfDocumentOpenMode.Import));
        using var reopened = PdfReader.Open(new MemoryStream(resaved.ToArray()), "user", PdfDocumentOpenMode.Import);
        Assert.Equal("Saved again", reopened.Info.Title);
        var stream = reopened.Internals.Catalog.Elements.GetDictionary("/ProbeStream")!.Stream!;
        Assert.Equal(Text, Encoding.ASCII.GetString(stream.UnfilteredValue));
    }

    // A stream that names a crypt filter (ISO 32000-1 7.6.5), with the name or its parameters in a later object.
    // "name": /Filter refers to the name /Crypt. "name in array": /Filter is an array that refers to it.
    // "parameters": /Filter is /Crypt and /DecodeParms refers to the parameters. "parameter name": /Filter is an array
    // that refers to the name /Crypt, and the /Name of the parameters refers to the crypt filter's name.
    // The default crypt filter for streams is the other one (StdCF for a stream that names Identity, Identity for one
    // that names StdCF), so a reader or writer that does not see the named filter gets the stream wrong.
    static byte[] FileWithCryptFilter(PdfDefaultEncryption encryption, string shape, string cryptFilterName)
    {
        using var document = new PdfDocument();
        document.AddPage();
        var holder = new PdfDictionary(document);
        document.Internals.AddObject(holder);
        holder.CreateStream(Encoding.ASCII.GetBytes(Text));
        var parameters = new PdfDictionary(document);
        parameters.Elements["/Type"] = new PdfName("/CryptFilterDecodeParms");
        parameters.Elements["/Name"] = new PdfName(cryptFilterName);
        switch (shape)
        {
            case "name":
                holder.Elements["/Filter"] = new PdfNameObject(document, "/Crypt").Reference;
                holder.Elements["/DecodeParms"] = parameters;
                break;
            case "name in array":
                holder.Elements["/Filter"] = new PdfArray(document, new PdfNameObject(document, "/Crypt").Reference!);
                holder.Elements["/DecodeParms"] = new PdfArray(document, parameters);
                break;
            case "parameters":
                holder.Elements["/Filter"] = new PdfName("/Crypt");
                document.Internals.AddObject(parameters);
                holder.Elements["/DecodeParms"] = parameters.Reference;
                break;
            case "parameter name":
                holder.Elements["/Filter"] = new PdfArray(document, new PdfNameObject(document, "/Crypt").Reference!);
                parameters.Elements["/Name"] = new PdfNameObject(document, cryptFilterName).Reference;
                holder.Elements["/DecodeParms"] = new PdfArray(document, parameters);
                break;
        }
        document.Internals.Catalog.Elements["/ProbeStream"] = holder.Reference;
        document.SecurityHandler.SetEncryption(encryption);
        if (cryptFilterName != "/Identity")
        {
            document.SecurityHandler.GetOrAddStandardCryptFilter();
            document.SecurityHandler.SetCryptFilterAsDefaultForStreams("Identity");
        }
        document.SecuritySettings.UserPassword = "user";
        document.SecuritySettings.OwnerPassword = "owner";
        var saved = new MemoryStream();
        document.Save(saved);
        return saved.ToArray();
    }

    public static TheoryData<PdfDefaultEncryption, string> CryptFilterCases()
    {
        var data = new TheoryData<PdfDefaultEncryption, string>();
        foreach (var encryption in new[] { PdfDefaultEncryption.V4UsingRC4, PdfDefaultEncryption.V4UsingAES, PdfDefaultEncryption.V5 })
        {
            foreach (var shape in new[] { "name", "name in array", "parameters", "parameter name" })
                data.Add(encryption, shape);
        }
        return data;
    }

    // The crypt filter Identity leaves the stream as it is: the reader must see it before it decrypts, or it
    // decrypts data that was never encrypted.
    [Theory]
    [MemberData(nameof(CryptFilterCases))]
    public void An_identity_crypt_filter_in_a_later_object_leaves_the_stream_unencrypted(PdfDefaultEncryption encryption, string shape)
    {
        var bytes = FileWithCryptFilter(encryption, shape, "/Identity");
        Assert.Contains(Text, Encoding.ASCII.GetString(bytes));

        using var document = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import);
        var stream = document.Internals.Catalog.Elements.GetDictionary("/ProbeStream")!.Stream!;

        Assert.Equal(Text, Encoding.ASCII.GetString(stream.Value));
    }

    // The crypt filter StdCF encrypts the stream, while the default for streams is Identity: the reader must see the
    // named filter to decrypt the stream with it.
    [Theory]
    [MemberData(nameof(CryptFilterCases))]
    public void A_named_crypt_filter_in_a_later_object_decrypts_the_stream(PdfDefaultEncryption encryption, string shape)
    {
        var bytes = FileWithCryptFilter(encryption, shape, "/StdCF");
        Assert.DoesNotContain(Text, Encoding.ASCII.GetString(bytes));

        using var document = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import);
        var stream = document.Internals.Catalog.Elements.GetDictionary("/ProbeStream")!.Stream!;

        Assert.Equal(Text, Encoding.ASCII.GetString(stream.Value));
    }

    // Many streams may share one long value: a /DecodeParms array, or a long name as /Filter. Finding a stream's crypt
    // filter, and whether its decryption waits, must not walk, copy or rebuild that value for each stream: /DecodeParms
    // is read only at the place of a /Crypt, and names are compared as they are. Opening took up to 27 s here before.
    // The shared value is added first, so the parser reads it before the streams.
    [Theory]
    [InlineData("parameters")]
    [InlineData("crypt parameters")]
    [InlineData("long name")]
    [InlineData("long name, empty streams")]
    public void Streams_that_share_a_long_value_open_quickly(string shape)
    {
        const int entries = 1_000_000;
        const int streams = 4_000;
        // RC4 keeps empty data empty; AES writes an initialization vector for it.
        bool empty = shape == "long name, empty streams";
        byte[] bytes;
        using (var document = new PdfDocument())
        {
            document.AddPage();
            PdfReference shared;
            if (shape.StartsWith("long name", StringComparison.Ordinal))
                shared = new PdfNameObject(document, "/" + new string('A', entries)).Reference!;
            else
            {
                var array = new PdfArray(document);
                if (shape == "crypt parameters")
                {
                    var identity = new PdfDictionary(document);
                    identity.Elements["/Type"] = new PdfName("/CryptFilterDecodeParms");
                    identity.Elements["/Name"] = new PdfName("/Identity");
                    array.Elements.Add(identity);
                }
                while (array.Elements.Count < entries)
                    array.Elements.Add(PdfNull.Value);
                document.Internals.AddObject(array);
                shared = array.Reference!;
            }
            var holders = new PdfArray(document);
            for (int index = 0; index < streams; index++)
            {
                var holder = new PdfDictionary(document);
                document.Internals.AddObject(holder);
                holder.CreateStream(empty ? [] : Encoding.ASCII.GetBytes(Text));
                if (shape.StartsWith("long name", StringComparison.Ordinal))
                    holder.Elements["/Filter"] = shared;
                else
                    holder.Elements["/DecodeParms"] = shared;
                if (shape == "crypt parameters")
                    holder.Elements["/Filter"] = new PdfName("/Crypt");
                holders.Elements.Add(holder.Reference!);
            }
            document.Internals.Catalog.Elements["/Holders"] = holders;
            document.SecurityHandler.SetEncryption(empty ? PdfDefaultEncryption.V4UsingRC4 : PdfDefaultEncryption.V4UsingAES);
            document.SecuritySettings.UserPassword = "user";
            document.SecuritySettings.OwnerPassword = "owner";
            var saved = new MemoryStream();
            document.Save(saved);
            bytes = saved.ToArray();
        }

        var watch = Stopwatch.StartNew();
        using var opened = PdfReader.Open(new MemoryStream(bytes), "user", PdfDocumentOpenMode.Import);
        var elapsed = watch.Elapsed;

        var last = opened.Internals.Catalog.Elements.GetArray("/Holders")!.Elements.GetDictionary(streams - 1)!;
        Assert.Equal(empty ? "" : Text, Encoding.ASCII.GetString(last.Stream!.Value));
        Assert.True(elapsed < TimeSpan.FromSeconds(20), $"Opening took {elapsed}.");
    }
}
