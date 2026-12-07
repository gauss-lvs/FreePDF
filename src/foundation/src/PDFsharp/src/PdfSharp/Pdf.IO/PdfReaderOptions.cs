// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member because it is for internal use only.

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// Defines the action to be taken by PDFsharp if a problem occurs during reading
    /// a PDF file.
    /// </summary>
    public enum PdfReaderProblemBehavior // PdfReaderProblemBehavior
    {
        /// <summary>
        /// Silently ignore the parser error.
        /// </summary>
        SilentlyIgnore = 0,

        /// <summary>
        /// Log an information.
        /// </summary>
        LogInformation = 1,

        /// <summary>
        /// Log a  warning.
        /// </summary>
        LogWarning = 2,

        /// <summary>
        /// Log an  error.
        /// </summary>
        LogError = 3,

        /// <summary>
        /// Throw a parser exception.
        /// </summary>
        ThrowException = 4,
    }

    public enum PdfReaderProblemType
    {
        /// <summary>
        /// A reference to a not existing object occurs.
        /// PDF reference states that such a reference is considered to
        /// be a reference to the Null-Object, but it is worth to be reported.
        /// </summary>
        InvalidObjectReference = 1,

        /// <summary>
        /// The specified length of a stream is invalid.
        /// </summary>
        InvalidStreamLength = 2,

        /// <summary>
        /// The specified length is an indirect reference to an object in
        /// an Object stream that is not yet decrypted.
        /// </summary>
        UnreachableStreamLength = 3,

        /// <summary>
        /// The ID of an object occurs more than once.
        /// </summary>
        MultipleObjectId = 4,

        // ... there is more...
    }
    public class PdfReaderProblemDetails
    {
        public PdfReaderProblemType Type { get; set; }

        /// <summary>
        /// Gets or sets a human-readable title for this problem.
        /// </summary>
        public string Title { get; set; } = default!;

        /// <summary>
        /// Gets or sets a human-readable more detailed description for this problem.
        /// </summary>
        public string Description { get; set; } = default!;

        /// <summary>
        /// Gets or sets a human-readable description of the action taken by PDFsharp for this problem.
        /// </summary>
        public string Behavior { get; set; } = default!;
    }

    public delegate void ReaderProblemDelegate(PdfReaderProblemDetails details);

    /// <summary>
    /// UNDER CONSTRUCTION
    /// </summary>
    public class PdfReaderOptions
    {
        public PdfReaderProblemBehavior InvalidStreamLength { get; set; } = PdfReaderProblemBehavior.SilentlyIgnore;

        public PdfReaderProblemBehavior ReferenceToUndefinedObject { get; set; } = PdfReaderProblemBehavior.SilentlyIgnore;

        public PdfReaderProblemBehavior IssuesWithDecryption { get; set; } = PdfReaderProblemBehavior.SilentlyIgnore;

        public ReaderProblemDelegate? ReaderProblemCallback { get; set; }

        /// <summary>
        /// Allow opening owner password secured PDF files for modification without specifying the owner password.
        /// The default behavior is to throw an exception and deny the modification to respect the author’s intention.
        /// </summary>
        public bool AllowModifyWithoutOwnerPassword { get; set; }

        /// <summary>
        /// Do not reset the encryption of an opened document and reuse these settings when saving.
        /// The default behaviour is to reset the encryption, so that it’s on the user to set an encryption before saving.
        /// </summary>
        public bool DoNotResetEncryption { get; set; }

        /// <summary>
        /// The most bytes one operation may decode from the document's streams (FreePDF). It holds for
        /// <see cref="PdfDictionary.PdfStream.UnfilteredValue"/> and the other stream methods, page content for
        /// <c>XGraphics.FromPdfPage</c>, <see cref="Content.ContentReader"/> and <c>XPdfForm</c>, attachments, and the
        /// document security store when validation data is added. Text extraction, the accessibility scan and XMP
        /// metadata keep their own limits, and the reader its limits for the streams it decodes while it opens a file.
        /// Every filter stage counts, and a stream listed twice counts twice. Content the document keeps decoded, for
        /// drawing on its pages, may also total this much, or 64 times its encoded size if that is more. Beyond the
        /// limit <see cref="PdfLimitExceededException"/> is thrown and the document is left as it was. Default: 256 MiB. For a
        /// new document set <see cref="PdfDocument.MaxDecodedStreamBytes"/>; <c>XPdfForm.FromFile</c> and
        /// <c>FromStream</c> take reader options.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
        public long MaxDecodedStreamBytes
        {
            get => _maxDecodedStreamBytes;
            set => _maxDecodedStreamBytes = value > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value), value, "The limit must be positive.");
        }
        long _maxDecodedStreamBytes = DefaultMaxDecodedStreamBytes;

        internal const long DefaultMaxDecodedStreamBytes = 256L * 1024 * 1024;

        /// <summary>
        /// Stops the reader while it opens the file (FreePDF). The accessibility scanner uses it for cancellation and
        /// its time limit.
        /// </summary>
        internal ReadInterrupt? Interrupt { get; set; }

        /// <summary>
        /// Keeps a copy of the objects as parsed, before they are typed, in <see cref="PdfDocument.ParsedObjects"/>
        /// (FreePDF). The signature verifier compares revisions on it.
        /// </summary>
        internal bool KeepParsedObjects { get; set; }

        /// <summary>
        /// A budget for the streams decoded while the file is opened that this opening shares with others (FreePDF): the
        /// signature verifier opens a file and each of its earlier revisions against one. Null: this opening's own only.
        /// </summary>
        internal Parser.SharedBudget? SharedOpeningBudget { get; set; }
    }
}
