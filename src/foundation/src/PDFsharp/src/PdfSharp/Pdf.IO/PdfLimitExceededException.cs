// FreePDF - MIT, see the LICENSE file in the solution root.

using System;

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// Thrown when FreePDF refuses a file, or a part of it, that goes beyond one of its limits: how deeply objects or form
    /// fields are nested, how many bytes streams decode to, how many text runs a page gives, how many signatures or
    /// revisions a file has, and others. The file can be valid: the limits keep a hostile file from taking time or memory
    /// without end. <see cref="Option"/> names the option that raises the limit, if there is one.
    /// </summary>
    /// <remarks>
    /// Before this type, FreePDF threw a <see cref="PdfReaderException"/> with the key <c>"FreePDF.LimitExceeded"</c> in
    /// its <see cref="Exception.Data"/>, and the signature verifier an <see cref="InvalidOperationException"/> for
    /// MaxSignatures and MaxRevisions. This exception still holds the key.
    /// </remarks>
    public sealed class PdfLimitExceededException : PdfReaderException
    {
        /// <summary>
        /// The key that the <see cref="Exception.Data"/> of the exception holds, with the value true.
        /// </summary>
        public const string DataKey = "FreePDF.LimitExceeded";

        /// <summary>
        /// Initializes a new instance of the <see cref="PdfLimitExceededException"/> class.
        /// </summary>
        public PdfLimitExceededException()
            : this("The file goes beyond one of FreePDF's limits.")
        { }

        /// <summary>
        /// Initializes a new instance of the <see cref="PdfLimitExceededException"/> class.
        /// </summary>
        /// <param name="message">The message.</param>
        public PdfLimitExceededException(string message)
            : base(message)
        {
            Data[DataKey] = true;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PdfLimitExceededException"/> class.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <param name="innerException">The inner exception.</param>
        public PdfLimitExceededException(string message, Exception innerException)
            : base(message, innerException)
        {
            Data[DataKey] = true;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PdfLimitExceededException"/> class.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <param name="option">The option that raises the limit, or null.</param>
        /// <param name="innerException">The inner exception, or null.</param>
        public PdfLimitExceededException(string message, string? option, Exception? innerException = null)
            : base(message, innerException!)
        {
            Option = option;
            Data[DataKey] = true;
        }

        /// <summary>
        /// The option that raises the limit, as the name of its type and property, for example
        /// <c>"PdfSignatureVerificationOptions.MaxSignatures"</c>. Null for a limit that no option sets, such as the
        /// nesting depth of arrays and dictionaries.
        /// </summary>
        public string? Option { get; }
    }
}
