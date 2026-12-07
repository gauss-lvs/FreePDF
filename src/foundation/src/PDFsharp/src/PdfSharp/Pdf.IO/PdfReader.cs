// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using System.ComponentModel;
using Microsoft.Extensions.Logging;
using PdfSharp.Internal;
using PdfSharp.Logging;
using PdfSharp.Pdf.Forms;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.Internal;

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// Encapsulates the arguments of the PdfPasswordProvider delegate.
    /// </summary>
    public class PdfPasswordProviderArgs
    {
        /// <summary>
        /// Sets the password to open the document with.
        /// </summary>
        public string Password = "";

        /// <summary>
        /// When set to true the PdfReader.Open function returns null indicating that no PdfDocument was created.
        /// </summary>
        public bool Abort;
    }

    /// <summary>
    /// A delegate used by the PdfReader.Open function to retrieve a password if the document is protected.
    /// </summary>
    public delegate void PdfPasswordProvider(PdfPasswordProviderArgs args);

    /// <summary>
    /// Represents the functionality for reading PDF documents.
    /// </summary>
    public sealed class PdfReader
    {
        PdfReader(ILogger? logger, PdfReaderOptions? options)
        {
            _logger = logger ?? PdfSharpLogHost.PdfReadingLogger;
            _options = options ?? new();
        }

        /// <summary>
        /// Determines whether the file specified by its path is a PDF file by inspecting the first eight
        /// bytes of the data. If the file header has the form «%PDF-x.y» the function returns the version
        /// number as integer (e.g. 14 for PDF 1.4). If the file header is invalid or inaccessible
        /// for any reason, 0 is returned. The function never throws an exception. 
        /// </summary>
        public static int TestPdfFile(string path)
        {

            FileStream? stream = null;
            try
            {
                string realPath = Drawing.XPdfForm.ExtractPageNumber(path, out _ /*var pageNumber*/);
                if (File.Exists(realPath)) // Prevent unwanted exceptions during debugging.
                {
                    stream = new FileStream(realPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    byte[] bytes = new byte[1024];
                    var _ = stream.Read(bytes, 0, 1024);
                    return GetPdfFileVersion(bytes);
                }
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch
            {
            }
            finally
            {
                try
                {
                    stream?.Close();
                }
                // ReSharper disable once EmptyGeneralCatchClause
                catch
                {
                }
            }

            return 0;
        }

        /// <summary>
        /// Determines whether the specified stream is a PDF file by inspecting the first eight
        /// bytes of the data. If the data begins with «%PDF-x.y» the function returns the version
        /// number as integer (e.g. 14 for PDF 1.4). If the data is invalid or inaccessible
        /// for any reason, 0 is returned. The function never throws an exception.
        /// This method expects the stream position to point to the start of the file data to be checked.
        /// </summary>
        public static int TestPdfFile(Stream stream)
        {
            long pos = -1;
            try
            {
                pos = stream.Position;
                byte[] bytes = new byte[1024];
                var _ = stream.Read(bytes, 0, 1024);
                return GetPdfFileVersion(bytes);
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch
            {
            }
            finally
            {
                try
                {
                    if (pos != -1)
                        stream.Position = pos;
                }
                // ReSharper disable once EmptyGeneralCatchClause
                catch
                {
                }
            }
            return 0;
        }

        /// <summary>
        /// Determines whether the specified data is a PDF file by inspecting the first eight
        /// bytes of the data. If the data begins with «%PDF-x.y» the function returns the version
        /// number as integer (e.g. 14 for PDF 1.4). If the data is invalid or inaccessible
        /// for any reason, 0 is returned. The function never throws an exception. 
        /// </summary>
        public static int TestPdfFile(byte[] data)
            => GetPdfFileVersion(data);

        /// <summary>
        /// Implements scanning the PDF file version.
        /// </summary>
        internal static int GetPdfFileVersion(byte[] bytes)
        {
            try
            {
                // Acrobat accepts headers like «%!PS-Adobe-N.n PDF-M.m»...
                var header =
                    PdfEncoders.RawEncoding.GetString(bytes, 0, bytes.Length); // Encoding.ASCII.GetString(bytes);
                if (header[0] == '%' || header.Contains("%PDF"))
                {
                    var ich = header.IndexOf("PDF-", StringComparison.Ordinal);
                    if (ich > 0 && header[ich + 5] == '.')
                    {
                        var major = header[ich + 4];
                        var minor = header[ich + 6];
                        if (Char.IsDigit(major) && Char.IsDigit(minor))
                        {
                            var version = (major - '0') * 10 + (minor - '0');
                            if (version is >= 10 and <= 20)
                                return version;
                            // Later PDF 2.x minor versions (ISO 19005-4 allows "%PDF-2.n") are read as 2.0,
                            // the version FreePDF implements, and saved as such.
                            if (version is > 20 and <= 29)
                                return 20;
                        }
                    }
                }
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch
            { }
            return 0;
        }

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(string path, PdfDocumentOpenMode openMode, PdfReaderOptions? options = null)
            => Open(path, null, openMode, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(string path, PdfDocumentOpenMode openMode, PdfPasswordProvider passwordProvider,
            PdfReaderOptions? options = null)
            => Open(path, null, openMode, passwordProvider, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(string path, string password, PdfDocumentOpenMode openMode,
            PdfReaderOptions? options = null)
            => Open(path, password, openMode, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(string path, string? password, PdfDocumentOpenMode openMode,
            PdfPasswordProvider? passwordProvider, PdfReaderOptions? options = null)
        {
            var reader = new PdfReader(null, options);
            var document = reader.OpenFromFile(path, password, openMode, passwordProvider);
            return document;
        }

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(string path, PdfReaderOptions? options = null)
            => Open(path, null, PdfDocumentOpenMode.Modify, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(string path, string password, PdfReaderOptions? options = null)
            => Open(path, password, PdfDocumentOpenMode.Modify, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(Stream stream)
            => Open(stream, PdfDocumentOpenMode.Modify);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(Stream stream, string password, PdfReaderOptions? options = null)
            => Open(stream, password, PdfDocumentOpenMode.Modify, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(Stream stream, PdfDocumentOpenMode openMode, PdfReaderOptions? options = null)
            => Open(stream, null, openMode, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(Stream stream, PdfDocumentOpenMode openMode,
            PdfPasswordProvider passwordProvider, PdfReaderOptions? options = null)
            => Open(stream, null, openMode, passwordProvider, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(Stream stream, string? password, PdfDocumentOpenMode openMode,
            PdfReaderOptions? options = null)
            => Open(stream, password, openMode, null, options);

        /// <summary>
        /// Opens an existing PDF document.
        /// </summary>
        public static PdfDocument Open(Stream stream, string? password, PdfDocumentOpenMode openMode,
            PdfPasswordProvider? passwordProvider, PdfReaderOptions? options = null)
        {
            var reader = new PdfReader(null, options);
            var document = reader.OpenFromStream(stream, password, openMode, passwordProvider);
            return document;
        }

        /// <summary>
        /// Opens a PDF document from a file.
        /// </summary>
        PdfDocument OpenFromFile(string path, string? password, PdfDocumentOpenMode openMode, PdfPasswordProvider? passwordProvider)
        {
            PdfDocument document;
            try
            {
                using Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                document = OpenFromStream(stream, password, openMode, passwordProvider);

                // There is a case when document is legally null here.
                // If the PDF document is protected and the password provider sets Abort to true
                // in PdfPasswordProviderArgs. This is useful to probe a PDF document to be protected.
                if (document != null!)
                    document.FullPath = Path.GetFullPath(path);
            }
            catch (Exception ex)
            {
                PdfSharpLogHost.Logger.LogError(ex, "Opening a PDF document failed.");
                throw;
            }
            return document!;
        }

        /// <summary>
        /// Opens a PDF document from a stream.
        /// </summary>
        PdfDocument OpenFromStream(Stream stream, string? password, PdfDocumentOpenMode openMode,
            PdfPasswordProvider? passwordProvider) // MaOs4StLa Review: Removed options parameter. The parameter was not used and there is already an _options field.
        {
            Lexer? lexer = null;
            try
            {
                if (!stream.CanRead)
                    throw new PdfReaderException("PdfReader needs a stream that supports reading.");
                if (!stream.CanSeek)
                    throw new PdfReaderException("PdfReader needs a stream that supports seeking.");

                // The interrupt applies while the file is opened; the document keeps this lexer afterwards.
                lexer = new Lexer(stream, _logger) { Interrupt = _options.Interrupt };
                _document = new PdfDocument(lexer);
                _document.State |= DocumentState.Imported;
                _document.OpenMode = openMode;
                _document.MaxDecodedStreamBytes = _options.MaxDecodedStreamBytes;
                _document.SharedOpeningBudget = _options.SharedOpeningBudget;

                try
                {
#if !USE_LONG_SIZE
                    if (/*sizeof(SizeType) == 4 &&*/ stream.Length > Int32.MaxValue)
                        throw new PdfReaderException(
                            Invariant($"PDF document with size {stream.Length} cannot be opened with a 32-bit size type. ") +
                            "Recompile PDFsharp with USE_LONG_SIZE set in Directory.Build.targets");
#endif
                    _document.FileSize = stream.Length;
                }
                catch (Exception ex)
                {
                    throw new PdfReaderException("PdfReader needs a stream that supports the Length property.", ex);
                }

                // Get file version.
                // A stream may return fewer bytes than asked for; one read made such streams look like no PDF.
                byte[] header = new byte[1024];
                stream.Position = 0;
                int headerLength = 0;
                while (headerLength < header.Length)
                {
                    int count = stream.Read(header, headerLength, header.Length - headerLength);
                    if (count <= 0)
                        break;
                    headerLength += count;
                }
                _document.SetVersion(GetPdfFileVersion(header));
                if (_document.Version == 0)
                    throw new PdfReaderException(PsMsgs.InvalidPdf);

                // An incremental update starts with the original bytes, which a file opened by path no longer
                // has when the document is saved.
                byte[]? original = null;
                if (openMode == PdfDocumentOpenMode.Append)
                {
                    original = new byte[stream.Length];
                    stream.Position = 0;
                    int read = 0;
                    while (read < original.Length)
                    {
                        int count = stream.Read(original, read, original.Length - read);
                        if (count <= 0)
                            throw new PdfReaderException("The PDF stream ended before its length.");
                        read += count;
                    }
                }

                // Set IsUnderConstruction for IrefTable to true. This allows Parser.ParseObject() to insert placeholder references for objects not yet known.
                // This is necessary for documents with objects saved in objects streams, which are read and decoded after reading the file level PdfObjects.
                // After reading all objects, all documents placeholder references get replaced by references knowing their objects in FinishReferences(),
                // which finally sets IsUnderConstruction to false.
                _document.IrefTable.IsUnderConstruction = true;
                var parser = new Parser(_document, _options, _logger);

                // 1. Read all trailers or cross-reference streams, but no objects. When they cannot be read, rebuild them
                // from the objects in the file, as viewers do; a wrong 'startxref' or shifted offsets made the file fail.
                try
                {
                    _document.Trailer = parser.ReadTrailer();
                }
                // A refusal for FreePDF's limits is not damage to repair: a rebuild could choose another revision's trailer.
                catch (Exception ex) when (ex is not OutOfMemoryException && !Parser.IsLimitExceeded(ex))
                {
                    _logger.LogWarning(ex, "The cross-reference information cannot be read; rebuilding it from the objects in the file.");
                    try
                    {
                        _document.Trailer = parser.RebuildCrossReferences();
                    }
                    catch (Exception rebuildException) when (rebuildException is not OutOfMemoryException && !Parser.IsLimitExceeded(rebuildException))
                    {
                        throw new PdfReaderException(
                            $"{ex.Message} Rebuilding the cross-reference information from the objects failed too: {rebuildException.Message}", ex);
                    }
                }
                if (_document.Trailer == null!)
                    ParserDiagnostics.ThrowParserException(
                        "Invalid PDF file: no trailer found."); // TODO_OLD L10N using PsMsgs
                                                                // References available by now: All references to file-level objects.
                                                                // Reference.Values available by now: All trailers and cross-reference streams (which are not encrypted by definition). 

                // 2. Read the encryption dictionary, if existing.
                // It may be an indirect reference or, as MuPDF writes it, a dictionary directly in the trailer.
                // The trailer is never encrypted, so a direct dictionary is complete as parsed.
                var encryptItem = _document.Trailer!.Elements[PdfTrailer.Keys.Encrypt];
                bool crossReferenceStream = _document.Trailer is PdfCrossReferenceStream;
                // FreePDF: /Size, with the cross-reference entries, tells an Append save which object numbers the file
                // declares, free ones included. It is
                // a direct integer (ISO 32000-1 Table 15), at most one more than the largest object number. Import and
                // Modify do not need it, so any other value is read as absent there; it threw an InvalidOperationException
                // in every open mode. An update without it could reuse a declared number, or overflow the numbers of new
                // objects, so Append refuses the file.
                bool sizeIsValid = _document.Trailer.Elements[PdfTrailer.Keys.Size] is PdfInteger { Value: >= 0 and <= PdfObjectID.MaxObjectNumber + 1 };
                int size = sizeIsValid ? ((PdfInteger)_document.Trailer.Elements[PdfTrailer.Keys.Size]!).Value : 0;
                if (openMode == PdfDocumentOpenMode.Append && !sizeIsValid)
                {
                    throw new PdfReaderException("The /Size entry of this file's trailer is invalid, so the object numbers the file declares are unknown " +
                        "and the file cannot be updated incrementally. Open it with PdfDocumentOpenMode.Modify to save a repaired copy.");
                }
                if (encryptItem is PdfDictionary)
                {
                    _document.SecurityHandler.PrepareForReading();
                }
                else if (encryptItem is PdfReference xrefEncrypt)
                {
#if DEBUG_
                    if (xrefEncrypt.ObjectNumber == 96049)
                    {
                        bool contains = _document.IrefTable.Contains(xrefEncrypt.ObjectID);
                        var xrefExisting = _document.IrefTable[xrefEncrypt.ObjectID];
                    }
#endif
                    // In an incrementally updated file the newest trailer can name the encryption dictionary before
                    // the older section that holds it was read, so its reference may be a placeholder. Read the
                    // dictionary into the table's reference, which the other trailers and FinalizeReferences use.
                    xrefEncrypt = _document.IrefTable[xrefEncrypt.ObjectID] ?? xrefEncrypt;
                    var encrypt = parser.ReadIndirectObject(xrefEncrypt, null, true);
                    encrypt.Reference = xrefEncrypt;
                    xrefEncrypt.Value = encrypt;
                    _document.Trailer.Elements[PdfTrailer.Keys.Encrypt] = xrefEncrypt;

                    _document.SecurityHandler.PrepareForReading();
                }
                // References available by now: All references to file-level objects.
                // Reference.Values available by now: All trailers and cross-reference streams and the encryption dictionary.

                // 3. Check password, if required.
                var effectiveSecurityHandler = _document.EffectiveSecurityHandler;
                if (effectiveSecurityHandler != null)
                {
                    // An update encrypts its objects with the file's encryption, which therefore stays as it is.
                    effectiveSecurityHandler.DoNotResetEncryption = _options.DoNotResetEncryption || openMode == PdfDocumentOpenMode.Append;

                TryAgain: // ... after the password provider provides a valid password.
                    // ReSharper disable RedundantIfElseBlock to keep code more readable.
                    PasswordValidity validity = effectiveSecurityHandler.ValidatePassword(password);
                    if (validity == PasswordValidity.Invalid)
                    {
                        if (passwordProvider != null)
                        {
                            var args = new PdfPasswordProviderArgs();
                            passwordProvider(args);
                            if (args.Abort)
                                return null!; // null means protected document not read.
                            password = args.Password;
                            goto TryAgain;
                        }
                        else
                        {
                            if (password == null)
                                throw new PdfReaderException(PsMsgs.PasswordRequired);
                            else
                                throw new PdfReaderException(PsMsgs.InvalidPassword);
                        }
                    }
                    else if (validity == PasswordValidity.UserPassword && openMode is PdfDocumentOpenMode.Modify or PdfDocumentOpenMode.Append)
                    {
                        if (passwordProvider != null)
                        {
                            var args = new PdfPasswordProviderArgs();
                            passwordProvider(args);
                            if (args.Abort)
                                return null!; // Indicate the document was not opened.
                            password = args.Password;
                            goto TryAgain;
                        }
                        else
                        {
#if PDFSHARP_DEBUG
                            // Needed for testing and debugging of encrypted files.
                            if (PdfSharpDebug.Instance.AllowOpenWithUserPasswordOnly)
                                goto ContinueWithoutOwnerPassword;
#endif
                            if (!_options.AllowModifyWithoutOwnerPassword)
                                throw new PdfReaderException(PsMsgs.OwnerPasswordRequired);
                        }
                    }
                    // ReSharper restore RedundantIfElseBlock
                }
                else
                {
                    if (password != null)
                    {
                        PdfSharpLogHost.Logger.LogWarning("Password specified but document is not encrypted.");
                        // Ignore the password.
                    }
                }

#if PDFSHARP_DEBUG
            ContinueWithoutOwnerPassword:
#endif

                // 4. Read all Objects streams and the references to the objects saved in them.
                parser.ReadAllObjectStreamsAndTheirReferences();
                // References available by now: All references (to file-level objects and to objects residing in object streams).
                // Reference.Values available by now: All trailers and cross-reference streams, the encryption dictionary and all object streams.

                // 5. Read and decrypt all remaining objects.
                parser.ReadAllIndirectObjects();
                // References available by now: All references.
                // Reference.Values available by now: All objects.

                // 6. Reset encryption so that it must be redefined to save the document encrypted.
                if (!_options.DoNotResetEncryption && openMode != PdfDocumentOpenMode.Append)
                    effectiveSecurityHandler?.SetEncryptionToNoneAndResetPasswords();

                // 7. Replace all document’s placeholder references by references knowing their objects.
                // Placeholder references are used, when reading indirect objects referring objects stored in object streams before reading and decoding them.
                FinalizeReferences();

                // Nothing is typed yet: the catalog and the pages are typed below. The copy keeps each string's bytes,
                // which decoding it as text below can lose.
                if (_options.KeepParsedObjects)
                    _document.ParsedObjects = PdfParsedObjects.Record(_document, parser.ShadowedObjects);

                RereadUnicodeStrings();

                if (parser.RepairedCrossReferences)
                    _document.RepairedWhileReading = true;

                // An update can only point back to cross-reference data that is right.
                if (openMode == PdfDocumentOpenMode.Append && parser.RepairedCrossReferences)
                {
                    throw new PdfReaderException("The cross-reference table of this file names wrong objects, so the file cannot be updated incrementally. " +
                        "Open it with PdfDocumentOpenMode.Modify to save a repaired copy.");
                }
                // The objects the file has. Objects the preparation below creates are new in an update.
                var fileObjects = new HashSet<PdfObjectID>(_document.IrefTable.AllObjectIDs);
                // FreePDF: an update numbers its new objects after every number the file declares: /Size - 1, the
                // numbers of its objects, and each cross-reference entry, free ones included. A file that declares a
                // number past the largest a PDF file can have leaves the update none, and new numbers counted on from
                // there overflowed.
                int declared = Math.Max(Math.Max(size - 1, parser.HighestDeclaredNumber), fileObjects.Count == 0 ? 0 : fileObjects.Max(id => id.ObjectNumber));
                if (openMode == PdfDocumentOpenMode.Append && declared > PdfObjectID.MaxObjectNumber)
                {
                    throw new PdfReaderException(Invariant($"This file declares object number {declared}, and the largest a PDF file can have is ") +
                        Invariant($"{PdfObjectID.MaxObjectNumber}, so it cannot be updated incrementally. Open it with PdfDocumentOpenMode.Modify to save a repaired copy."));
                }

                // ISO 32000-1 Table 28: the page tree is required. Without it the file's pages are unreachable, and
                // Modify would drop them as unreachable objects.
                // A /Pages naming an object that already has another type (the catalog itself, say) is no page tree.
                var pages = _document.Catalog.Elements.GetDictionary(PdfCatalog.Keys.Pages);
                if (pages == null || (pages.GetType() != typeof(PdfDictionary) && pages is not PdfPages))
                    throw new PdfReaderException("The document catalog has no page tree (/Pages).");
                Dictionary<PdfObjectID, HashSet<string>>? ownPageAttributes = null;

#if DEBUG_ // TODO_OLD: Delete or rewrite.
                // Some tests...
                PdfReference[] reachables = document.xrefTable.TransitiveClosure(document.trailer);
                _ = typeof(int);
                reachables = document.xrefTable.AllXRefs;
                document.xrefTable.CheckConsistence();
#endif
                if (openMode == PdfDocumentOpenMode.Modify)
                {
                    // FreePDF: the first identifier stays and the second one is new (ISO 32000-1, 14.4). RC4 and AES-128
                    // keys are made from the first identifier, so a save that keeps the file's encryption needs it as
                    // the file had it. An empty second identifier made both new, and the saved file no longer opened
                    // with its password.
                    // The identifiers go into a new direct array with the bytes that the key is made from. An array of
                    // their own was written as an object, encrypted when the save encrypts, which a reader needs before
                    // it can decrypt; and an identifier read as Unicode text can be written with other bytes.
                    var identifiers = _document.Trailer.Elements.GetArray(PdfTrailer.Keys.ID);
                    if (identifiers is { Elements.Count: >= 2 } && identifiers.Elements[0] is PdfString)
                    {
                        byte[] agTemp = Guid.NewGuid().ToByteArray();
                        _document.Trailer.Elements[PdfTrailer.Keys.ID] = new PdfArray(_document,
                            new PdfString(_document.Internals.FirstDocumentID, PdfStringFlags.HexLiteral),
                            new PdfString(PdfEncoders.RawEncoding.GetString(agTemp, 0, agTemp.Length), PdfStringFlags.HexLiteral));
                    }
                    // Without a first identifier the key was made from an empty one, which a file without /ID gives
                    // too. A file that keeps its encryption keeps its /ID as it is, like an update does.
                    else if (effectiveSecurityHandler == null || !_options.DoNotResetEncryption)
                    {
                        _document.Trailer.CreateNewDocumentIDs();
                    }

                    // Change modification date.
                    _document.Info.ModificationDate = DateTimeOffset.Now;

                    // Remove all unreachable objects.
                    int removed = _document.IrefTable.Compact();
                    if (removed != 0)
                    {
                        //Debug.WriteLine("Number of deleted unreachable objects: " + removed);
                        PdfSharpLogHost.PdfReadingLogger.LogInformation("Number of deleted unreachable objects: {Removed}", removed);
                    }

                    // Force flattening of page tree.
                    _document.Pages.FlattenPageTree();

                    _document.IrefTable.CheckConsistence();
                    _document.IrefTable.Renumber();
                    _document.IrefTable.CheckConsistence();
                }
                else if (openMode == PdfDocumentOpenMode.Import)
                {
                    // Keep the page tree and generate a flat array of all pages for simple access.
                    _document.Pages.PreservePageTree();
                }
                else if (openMode == PdfDocumentOpenMode.Append)
                {
                    // Preparing the page tree copies inherited values onto the pages; record what they have first.
                    ownPageAttributes = PdfIncrementalUpdate.OwnPageAttributes(pages);

                    // Keep object numbers, identifiers and unreachable objects: unchanged objects stay where they
                    // are in the file. A flat page tree can take new pages as in Modify mode; a nested one is kept.
                    if (_document.Pages.HasOnlyPageKids())
                        _document.Pages.FlattenPageTree();
                    else
                        _document.Pages.PreservePageTree();
                    // New objects must not reuse numbers the file declares, free ones included.
                    _document.IrefTable.MaxObjectNumber = Math.Max(_document.IrefTable.MaxObjectNumber, declared);
                }
                else
                {
                    throw new InvalidOperationException($"Open mode {openMode.ToString()} does not exist; use Import instead.");
                }

                // Create metadata.
                PdfMetadata.MetadataPreparer.PrepareDocument(_document);
                // Create Acro fields and widgets.
                PdfFormFields.AcroFieldPreparer.PrepareDocument(_document);
                // Create annotations.
                PdfAnnotations.AnnotationPreparer.PrepareDocument(_document);

                if (openMode == PdfDocumentOpenMode.Append)
                {
                    // Saving prepares the catalog (pages, metadata, form fields, outline, structure tree) and may
                    // rewrite objects nobody changed, such as outline items. Preparing once now makes those rewrites
                    // part of the recorded state, so that only real changes differ when the document is saved.
                    _document.Catalog.PrepareForSave();
                    _document.IncrementalUpdate = new PdfIncrementalUpdate(original!, parser.StartXRef, crossReferenceStream, declared,
                        GetPdfFileVersion(header));
                    _document.IncrementalUpdate.RecordOriginalObjects(_document, fileObjects);
                    _document.IncrementalUpdate.Encrypted = effectiveSecurityHandler != null;
                    _document.IncrementalUpdate.Password = password;
                    _document.IncrementalUpdate.Permissions = PdfModificationPermissions.Read(_document);
                    _document.IncrementalUpdate.RecordInheritedPageValues(_document, ownPageAttributes!);
                }

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reading PDF document failed.");
                throw;
            }
            finally
            {
                if (lexer != null)
                    lexer.Interrupt = null;
            }
            return _document;
        }

        /// <summary>
        /// Ensures that all references in all objects refer to the actual object or to the null object (see ShouldUpdateReference method).
        /// </summary>
        void FinalizeReferences()
        {
            Debug.Assert(_document.IrefTable.IsUnderConstruction);

            foreach (var iref in _document.IrefTable.AllReferences)
            {
                _options.Interrupt?.Check();
                var pdfObject = iref.Value;

                Debug.Assert(pdfObject != null,
                    "All references saved in IrefTable should have been created when their referred PdfObject has been accessible.");

                if (pdfObject.IsDead)
                    throw new InvalidOperationException("TODO: REPORT A BUG"); // TODO

                FinalizeReferencesIn(pdfObject);
            }

            _document.IrefTable.IsUnderConstruction = false;

            // Fix references of trailer values and then objects and irefs are consistent.
            _document.Trailer.Finish();
        }

        /// <summary>
        /// Replaces the references in a dictionary or array, and in the direct dictionaries and arrays it contains
        /// (for example a page's /Annots array), by their final items. Indirect children are handled as top-level
        /// objects of their own.
        /// </summary>
        void FinalizeReferencesIn(PdfItem container)
        {
            switch (container)
            {
                case PdfDictionary dictionary:
                    // Dictionary elements are modified inside the loop. Avoid "Collection was modified; enumeration operation may not execute" error occuring in net 4.6.2.
                    // There is no way to access KeyValuePairs via index natively to use a for loop with.
                    // Instead, enumerate Keys and get value via Elements[key], which should be O(1).
                    foreach (var key in dictionary.Elements.Keys)
                    {
                        var item = dictionary.Elements[key]; // #US373 ??? Do not use GetValue - see below.

                        // Replace each reference with its final item, if necessary.
                        if (item is PdfReference currentReference && ShouldUpdateReference(currentReference, out var finalItem))
                            dictionary.Elements[key] = finalItem;
                        else if (item is PdfContainer { IsIndirect: false } child)
                            FinalizeReferencesIn(child);
                    }
                    break;

                case PdfArray array:
                    var elements = array.Elements;
                    for (var i = 0; i < elements.Count; i++)
                    {
                        var item = elements[i];

                        // Replace each reference with its final item, if necessary.
                        if (item is PdfReference currentReference && ShouldUpdateReference(currentReference, out var finalItem))
                            elements[i] = finalItem;
                        else if (item is PdfContainer { IsIndirect: false } child)
                            FinalizeReferencesIn(child);
                    }
                    break;
            }
        }

        /// <summary>
        /// Gets the final PdfItem that shall perhaps replace currentReference. It will be outputted in finalItem.
        /// </summary>
        /// <returns>True, if finalItem has changes compared to currentReference.</returns>
        bool ShouldUpdateReference(PdfReference currentReference, out PdfItem finalItem)
        {
            var isChanged = false;
            PdfItem? reference = currentReference;

            // Step 1:
            // The value of the reference may be null.
            // If a file level PdfObject refers object stream level PdfObjects, that were not yet decompressed when reading it,
            // placeholder references are used. 
            if (reference is PdfReference { Value: null })
            {
                // Read the reference for the ObjectID of the placeholder reference from IrefTable, which should contain the value.
                var newIref = _document.IrefTable[currentReference.ObjectID];
                reference = newIref;  // New value can be null if no object with the specified ID exists.
                isChanged = true;
                // reference may be null. Don’t return yet.
            }

            // Step: 2
            // PDF Reference 2.0 section 7.3.10:
            // An indirect reference to an undefined object shall not be considered an error by a PDF processor;
            // it shall be treated as a reference to the null object.
            // Addition: A reference replaced with null in step 1, as no reference for the object ID has been found in _document.IrefTable,
            // is also considered as a reference to an undefined object here.
            if (reference is PdfReference { Value: null } or null)
            {
                reference = PdfNull.Value;
                isChanged = true;
            }

            finalItem = reference;
            return isChanged;
        }

        /// <summary>
        /// Checks all PdfStrings and PdfStringObjects for valid BOMs and rereads them with the specified Unicode encoding.
        /// </summary>
        void RereadUnicodeStrings()
        {
            // FreePDF: file identifiers (/ID) are raw byte strings (ISO 32000-1, 14.4), never Unicode text. Decoding
            // them by BOM (FE FF, FF FE, EF BB BF) in a cross-reference stream or an indirect /ID object altered the
            // bytes of the first identifier and broke keys derived from it.
            HashSet<PdfObjectID>? fileIdentifierObjects = null;
            for (var trailer = _document.Trailer; trailer != null; trailer = trailer.PreviousTrailer)
            {
                PdfItem? idItem = trailer.Elements[PdfTrailer.Keys.ID];
                if (idItem == null)
                    continue;
                if (idItem is PdfReference idReference)
                {
                    (fileIdentifierObjects ??= []).Add(idReference.ObjectID);
                    idItem = idReference.Value ?? _document.IrefTable[idReference.ObjectID]?.Value;
                }
                if (idItem is PdfArray idArray)
                {
                    foreach (var element in idArray.Elements)
                    {
                        if (element is PdfReference elementReference)
                            (fileIdentifierObjects ??= []).Add(elementReference.ObjectID);
                    }
                }
            }

            foreach (var pdfReference in _document.IrefTable.Values)
            {
                _options.Interrupt?.Check();
                if (fileIdentifierObjects?.Contains(pdfReference.ObjectID) == true)
                    continue;
                var pdfObject = pdfReference.Value;
                RereadUnicodeStrings(pdfObject);
            }
        }

        static void RereadUnicodeStrings(PdfItem pdfItem)
        {
            switch (pdfItem)
            {
                case PdfArray pdfArray:
                    {
                        foreach (var childItem in pdfArray.Elements)
                            RereadUnicodeStrings(childItem);
                        break;
                    }
                case PdfDictionary pdfDictionary:
                    {
                        foreach (var entry in pdfDictionary.Elements)
                        {
                            if (pdfDictionary is PdfTrailer && entry.Key == PdfTrailer.Keys.ID)
                                continue;
                            if (entry.Value != null)
                                RereadUnicodeStrings(entry.Value);
                        }
                        break;
                    }
                case PdfString pdfString:
                    pdfString.TryRereadAsUnicode();
                    break;
                case PdfStringObject pdfStringObject:
                    pdfStringObject.TryRereadAsUnicode();
                    break;
            }
        }

        readonly PdfReaderOptions _options;
        PdfDocument _document = default!;
        readonly ILogger _logger;
    }
}
