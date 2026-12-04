// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using Microsoft.Extensions.Logging;
using PdfSharp.Logging;
using PdfSharp.Pdf.IO;

namespace PdfSharp.Pdf.Security.Encryption
{
    /// <summary>
    /// Abstract class for StandardSecurityHandler’s encryption versions implementations.
    /// </summary>
    abstract class PdfEncryptionBase
    {
        protected PdfEncryptionBase(PdfStandardSecurityHandler securityHandler)
        {
            SecurityHandler = securityHandler;
        }

        /// <summary>
        /// Initializes the PdfEncryptionBase with the values that were saved in the security handler.
        /// </summary>
        public abstract void InitializeFromLoadedSecurityHandler();

        /// <summary>
        /// Has to be called if a PdfObject is entered for encryption/decryption.
        /// </summary>
        public abstract void EnterObject(PdfObjectID id);

        /// <summary>
        /// Should be called if a PdfObject is left from encryption/decryption.
        /// </summary>
        public abstract void LeaveObject();

        /// <summary>
        /// Encrypts the given bytes for the entered indirect PdfObject.
        /// </summary>
        public abstract void EncryptForEnteredObject(ref byte[] bytes);

        /// <summary>
        /// Decrypts the given bytes for the entered indirect PdfObject.
        /// </summary>
        public abstract void DecryptForEnteredObject(ref byte[] bytes);

        protected bool HandleCryptographicExceptionOnDecryption()
        {
            if (Capabilities.Compatibility.IgnoreErrorsOnDecryption)
            {
                PdfSharpLogHost.Logger.LogWarning("A cryptographic exception occurred while decrypting an object. PDFsharp will handle the content as not encrypted.\n" +
                                          "If PDFsharp will not be able to load the file due to consequential errors, the encryption of the file does not meet the specifications for the supported encryption methods.\n" +
                                          "If PDFsharp will load the file and the contents seem to be correct, the file is at least partly not encrypted as expected.");
                return true;
            }
            return false;
        }

        /// <summary>
        /// Sets the encryption dictionary’s values for saving.
        /// </summary>
        public abstract void PrepareEncryptionForSaving(string userPassword, string ownerPassword);

        /// <summary>
        /// Validates the password.
        /// </summary>
        public abstract PasswordValidity ValidatePassword(string inputPassword);

        protected PdfStandardSecurityHandler SecurityHandler;

        /// <summary>
        /// The lowest PDF version the chosen encryption needs, or 0 for an encryption read from a file. Saving raises
        /// the document's version to it again, because the caller can lower the version after choosing the encryption.
        /// </summary>
        public int RequiredVersion { get; private set; }

        /// <summary>
        /// Records the PDF version the chosen encryption needs and raises the document's version to it.
        /// </summary>
        protected void RequireVersion(int version)
        {
            RequiredVersion = version;
            SecurityHandler.Document.SetRequiredVersion(version);
        }

        public int? VersionValue { get; protected set; }

        public int? RevisionValue { get; protected set; }

        // Due to PDF reference length has not always to be set. But the adobe powered PDF viewer extension for edge cannot open files correctly, if length is missing.
        // So we always output a length value.
        public int LengthValue { get; protected set; }

        public bool EncryptMetadata { get; protected set; }
    }
}
