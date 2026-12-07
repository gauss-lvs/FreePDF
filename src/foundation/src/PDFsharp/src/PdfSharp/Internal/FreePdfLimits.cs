// FreePDF - MIT, see the LICENSE file in the solution root.

namespace PdfSharp.Internal
{
    /// <summary>
    /// The fixed limits FreePDF puts on what a file can make it do: how deep it reads nested structures, how much it
    /// decodes or keeps, how far it walks. Each one bounds work that a small hostile file could otherwise make grow
    /// without end, and is far above what real files need. Each says what happens at it: some refuse the file or the
    /// operation with an exception; most skip, cut short or leave something unread.
    /// </summary>
    /// <remarks>
    /// Limits that a caller can set are options, with their defaults:
    /// <see cref="Pdf.IO.PdfReaderOptions.MaxDecodedStreamBytes"/>, <see cref="Pdf.Content.Text.PdfTextExtractionOptions"/>,
    /// <see cref="Pdf.Signatures.PdfSignatureVerificationOptions"/> and
    /// <see cref="UniversalAccessibility.PdfAccessibilityScanOptions"/>. Limits of the PDF format itself, such as the
    /// largest object number or the longest name, stay with the code that reads them.
    /// </remarks>
    static class FreePdfLimits
    {
        /// <summary>
        /// Reading a file.
        /// </summary>
        internal static class Reader
        {
            /// <summary>
            /// The deepest nesting of direct arrays and dictionaries read; deeper is refused
            /// (<see cref="Pdf.IO.PdfLimitExceededException"/>). Reading, and much of what later walks a direct object
            /// (writing, decrypting, copying, hashing), recurses once per level, and a hostile file nested tens of
            /// thousands of levels deep would overflow the stack, which no exception handler stops. Real files nest a
            /// few levels.
            /// </summary>
            internal const int MaxNesting = 256;

            /// <summary>
            /// The most bytes one stream decoded while a file is opened may give: cross-reference and object streams,
            /// and metadata streams of an encrypted file that may be unencrypted. They are decoded before anything else
            /// can be checked, and all of a file's together to at most <see cref="Pdf.IO.Parser.StructuralBudget(long)"/>,
            /// so that a few kilobytes of Flate (or several Flate filters in a row) cannot inflate to gigabytes. Beyond
            /// either the file is refused (<see cref="Pdf.IO.PdfLimitExceededException"/>).
            /// </summary>
            internal const long MaxStructuralStream = 64L * 1024 * 1024;
        }

        /// <summary>
        /// Interactive forms.
        /// </summary>
        internal static class Forms
        {
            /// <summary>
            /// The deepest level of a form's field tree that is read: a file whose fields nest deeper cannot be opened
            /// (<see cref="Pdf.IO.PdfLimitExceededException"/>). It is also the most ancestors a walk up through /Parent
            /// visits after the field it starts from, which bounds a /Parent chain that loops. Typing fields, preparing
            /// them for saving and walking their descendants recurse once per level, and a hostile file nested thousands
            /// of levels deep would overflow the stack, which no exception handler stops. Dropping the deeper fields
            /// instead would hide them from signature checks. Real forms nest a few levels.
            /// </summary>
            internal const int MaxFieldDepth = 100;

            /// <summary>
            /// The characters that flattening a form may write into new appearances in all; beyond them flattening
            /// throws <see cref="System.InvalidOperationException"/> and changes nothing.
            /// </summary>
            internal const long MaxAppearanceText = 64L * 1024 * 1024;
        }

        /// <summary>
        /// Bookmarks.
        /// </summary>
        internal static class Outline
        {
            /// <summary>
            /// The deepest level of a file's outline that is read; deeper items are left as they are in the file and
            /// not read, as in a damaged file. Reading, saving, counting and importing outline items recurse once per
            /// level, and a hostile file nested thousands of levels deep would overflow the stack, which no exception
            /// handler stops.
            /// </summary>
            internal const int MaxDepth = 200;

            /// <summary>
            /// The largest number of hidden descendants that an item at <see cref="MaxDepth"/>, whose children were
            /// not read, is taken to stand for.
            /// </summary>
            internal const int MaxHiddenCount = 1 << 24;
        }

        /// <summary>
        /// Content streams.
        /// </summary>
        internal static class Content
        {
            /// <summary>
            /// The deepest nesting of arrays in a content stream; deeper, reading the content throws
            /// <see cref="Pdf.Content.ContentReaderException"/>. Content-stream operands are not nested arrays, and
            /// reading recurses once per level.
            /// </summary>
            internal const int MaxArrayDepth = 32;
        }

        /// <summary>
        /// Text extraction. Its limits per page are options (<see cref="Pdf.Content.Text.PdfTextExtractionOptions"/>).
        /// </summary>
        internal static class Text
        {
            /// <summary>
            /// The saved graphics states kept; states saved beyond this are counted but not stored, so a flood of q
            /// costs no memory.
            /// </summary>
            internal const int MaxSavedStates = 4096;

            /// <summary>
            /// The page tree levels searched for inherited /Resources.
            /// </summary>
            internal const int MaxPageTreeDepth = 64;

            /// <summary>
            /// The embedded CMaps followed through /UseCMap.
            /// </summary>
            internal const int MaxCMapChain = 8;

            /// <summary>
            /// How far back a lookup goes past overlapping CMap ranges or /W entries, which are an error in the file;
            /// this far still finds a containing earlier one.
            /// </summary>
            internal const int MaxOverlapSteps = 64;

            /// <summary>
            /// The code space ranges of three or four bytes a CMap may have; reading one code tests at most this many,
            /// and a CMap with more is refused (<see cref="Pdf.IO.PdfLimitExceededException"/>). Real CMaps have one
            /// or two.
            /// </summary>
            internal const int MaxLongCodeSpaces = 100;
        }

        /// <summary>
        /// XMP metadata. A packet past these limits is not read.
        /// </summary>
        internal static class Metadata
        {
            /// <summary>
            /// The largest XMP packet read, and the most any filter stage may give while it is decoded. XMP is text of
            /// a few kilobytes; a larger packet is not read, because a small compressed stream could inflate to
            /// gigabytes while a file is opened or saved.
            /// </summary>
            internal const int MaxPacketBytes = 16 * 1024 * 1024;

            /// <summary>
            /// The input that a filter other than Flate may decode. Such a filter decodes its input whole, so it gets
            /// only a small one: 16 KiB of LZW decodes to some tens of megabytes at most, the other filters to less.
            /// </summary>
            internal const int MaxOtherFilterInput = 16 * 1024;

            /// <summary>
            /// The filters a metadata stream may have.
            /// </summary>
            internal const int MaxFilters = 4;

            /// <summary>
            /// The deepest XML nesting of a packet that is read. XMP nests a few levels; a packet nested deeper is not
            /// read, because the XML DOM walks children recursively (reading an element's text, writing the packet
            /// back), and a hostile packet nested tens of thousands of levels deep would overflow the stack, which no
            /// exception handler stops.
            /// </summary>
            internal const int MaxXmlDepth = 64;
        }

        /// <summary>
        /// Signatures: the signature check, and the check of the changes to a signed file that an Append-mode save
        /// makes. The most revisions and signatures checked are options
        /// (<see cref="Pdf.Signatures.PdfSignatureVerificationOptions"/>).
        /// </summary>
        internal static class Signatures
        {
            /// <summary>
            /// The steps that one check of the changes to a signed file may take for each entry of the objects it
            /// compares; <see cref="MinSteps"/> more are allowed. Beyond them the check stops with
            /// <see cref="Pdf.IO.PdfLimitExceededException"/>, so that the signature is not Valid and an Append-mode
            /// save is refused, never judged on a partial walk.
            /// </summary>
            internal const int StepsPerEntry = 64;

            /// <summary>
            /// The steps that one check of the changes to a signed file may take besides <see cref="StepsPerEntry"/>.
            /// </summary>
            internal const long MinSteps = 1_000_000;

            /// <summary>
            /// The longest fully qualified field name. Names are built along the field tree from names the file
            /// chooses, and field locks match them in full, so a field with a longer name throws
            /// <see cref="System.InvalidOperationException"/> instead of being cut: thousands of kids under one huge
            /// name would otherwise cost gigabytes. A longer name in a lock's /Fields list is ignored: it matches no
            /// field, and the lock's /Action still applies to the others.
            /// </summary>
            internal const int MaxQualifiedFieldName = 4096;

            /// <summary>
            /// The longest signature field name kept; longer names are cut. Names are built along the field tree from
            /// names the file chooses, and could otherwise grow without end.
            /// </summary>
            internal const int MaxSignatureFieldName = 1000;

            /// <summary>
            /// The largest certificate, OCSP response or CRL read from the document security store; larger ones are
            /// not read. Its data is chosen by whoever wrote the file.
            /// </summary>
            internal const int MaxDssItem = 16 * 1024 * 1024;

            /// <summary>
            /// The bytes read from the document security store in all.
            /// </summary>
            internal const int MaxDssTotal = 64 * 1024 * 1024;

            /// <summary>
            /// The openings that one signature check may decode streams for, as a multiple of one opening's budget: the
            /// file and the earlier revisions read on their own share it.
            /// </summary>
            internal const int OpeningsPerVerification = 4;

            /// <summary>
            /// When validation data is fetched: the OCSP addresses asked for each certificate, the CRL distribution
            /// points followed for each certificate, and the addresses asked for each point. A certificate may list any
            /// number.
            /// </summary>
            internal const int MaxUrlsPerCertificate = 4;

            /// <summary>
            /// The deepest nesting of CMS structures followed when validation data is collected: a signature's
            /// time-stamp is a CMS inside the CMS.
            /// </summary>
            internal const int MaxCmsDepth = 3;
        }

        /// <summary>
        /// The accessibility scan. Its limits per scan are options
        /// (<see cref="UniversalAccessibility.PdfAccessibilityScanOptions"/>). At the fixed ones below a font is left
        /// unassessed, a location is shortened, or the scan ends with an Unreadable result.
        /// </summary>
        internal static class Accessibility
        {
            /// <summary>
            /// The distinct saved graphics states kept. ISO 32000-1 Annex C allows 28 nested q, but files often leave
            /// q unclosed; equal consecutive states share one entry, so a run of q without a state change costs
            /// nothing. Beyond this the scan ends with an Unreadable result.
            /// </summary>
            internal const int MaxSavedStates = 65536;

            /// <summary>
            /// The longest resource name in a finding's location, which repeats the names from the page down to the
            /// object; longer names are shortened. Readers can rely on names of up to 127 bytes (ISO 32000-1, Annex C).
            /// </summary>
            internal const int MaxLocationNameLength = 127;

            /// <summary>
            /// The longest location a finding keeps; a longer one is shortened in the middle. A file can give an outer
            /// form a very long name and then record many findings inside it.
            /// </summary>
            internal const int MaxLocationLength = 1024;

            /// <summary>
            /// The largest font program decoded. Font programs are decoded once each, and not charged to the scan's
            /// MaxDecodedBytes: a program over this, or past <see cref="MaxFontProgramTotal"/>, leaves its fonts
            /// unassessed instead of ending the scan.
            /// </summary>
            internal const int MaxFontProgramBytes = 32 * 1024 * 1024;

            /// <summary>
            /// The bytes of font programs decoded in all, per scan.
            /// </summary>
            internal const long MaxFontProgramTotal = 256L * 1024 * 1024;

            /// <summary>
            /// The entries of glyph names and CID tables kept from font programs, per scan. They can be much larger
            /// than the bytes that describe them (one charset range can cover 65,535 CIDs). A Type 1 or CFF program
            /// whose tables do not fit leaves its fonts unassessed; a TrueType program is then judged by its 'cmap',
            /// and a glyph that its 'post' names might select is not reported as missing.
            /// </summary>
            internal const int MaxGlyphTableEntries = 1 << 20;

            /// <summary>
            /// The glyphs read from an embedded Type 1 program; with more the program is not used.
            /// </summary>
            internal const int MaxType1Glyphs = 65536;

            /// <summary>
            /// The longest glyph name read from an embedded Type 1 or CFF program. A CFF program, or a Type 1 program
            /// whose CharStrings has a longer one, is not used; a longer one in a Type 1 program's /Encoding leaves only
            /// the built-in encoding unread.
            /// </summary>
            internal const int MaxGlyphNameLength = 255;

            /// <summary>
            /// The longest name or number in the clear text of a Type 1 program. Longer ones are not in real programs;
            /// the lexer ends at one, so no huge text is made.
            /// </summary>
            internal const int MaxType1TokenLength = 1024;

            /// <summary>
            /// The tables an embedded TrueType program may have; with more it is not used.
            /// </summary>
            internal const int MaxTrueTypeTables = 512;
        }
    }
}
