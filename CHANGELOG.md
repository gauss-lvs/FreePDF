# FreePDF changelog

## Unreleased

- `PdfLimitExceededException` is the exception for a file, or a part of it, that goes beyond one of FreePDF's limits:
  nesting, decoded bytes, text runs, signatures, revisions and the others. It is a `PdfReaderException`, its `Option`
  names the option that raises the limit where there is one (for example
  `PdfSignatureVerificationOptions.MaxSignatures`), and its `Data` holds the key `FreePDF.LimitExceeded`, as the
  `PdfReaderException` of earlier versions did. Changed result: the signature check threw `InvalidOperationException`
  for more revisions than `MaxRevisions`, more signatures than `MaxSignatures`, and an earlier revision that a limit
  refused; it throws `PdfLimitExceededException` now. Code that compares the exact type of a limit refusal with
  `PdfReaderException` sees the new type.
- A file opened in Modify mode keeps its first identifier (`/ID`) and gets a new second one, also when its second
  identifier is empty. Both identifiers were replaced. RC4 and AES-128 keys are made from the first identifier, so a
  file saved with `PdfReaderOptions.DoNotResetEncryption` no longer opened with its password. An encrypted file
  without `/ID` that keeps its encryption keeps none, as in an Append save; a new first identifier made every
  password fail. The identifiers are written in the trailer with the bytes that the key is made from. An `/ID` that
  was an object of its own was written as that object, encrypted when the save encrypted the file, so a reader could
  not make the key; and a first identifier whose bytes began with a Unicode byte order mark (`FE FF`, `FF FE` or
  `EF BB BF`) in a cross-reference stream or an indirect `/ID` object was reread as Unicode text and written with
  other bytes.
- A save in the verbose layout (`PdfWriterLayout.Verbose`) writes a document whose `/Title`, or a bookmark's
  `/Title`, is not text (a number, an array, a reference to a missing object). The layout writes these titles in
  comments, and the save threw an `InvalidOperationException`.
- `PdfDocumentInternals.WriteObject` leaves out the content of a stream, as it asks the writer to. The writer did
  so only in the verbose layout, so in the default compact layout the method wrote the whole stream.
- Debug builds of FreePDF write the compact layout by default, as Release builds do. Reading content with an
  unexpected number of operands, and the description of keys that can hold more than one type, no longer fail an
  assertion in Debug builds. The packages are Release builds and do not change.

## 7.22.0

- Flattening a list box takes time in proportion to the options it draws. Each drawn option was looked up in the
  list of selected options, so a list box with 200,000 options, all selected and all drawn, took 24 s on .NET
  Framework and 4 s on .NET 10. It takes under 1 s now.
- `PdfPages.InsertRange` copies each link once, and a link, a GoTo action or an annotation's `/P` that leads to a
  page of the inserted range leads to the inserted page. A link with an explicit `/Dest` to a page of the range was
  there twice: once leading to the inserted page and once to a hidden copy of the page outside the page tree. The
  other links and `/P` led to such hidden copies only, and the saved file carried them. A document inserted twice
  gets annotations of its own for each copy; the second copy's links and `/P` led to the pages of the first. Files
  that the annotations attach, and their fonts and images, stay shared.
- `PdfCatalog.GetNames()` gives the catalog's `/Names` dictionary, or null when there is none. It read `/Metadata`:
  it gave the XMP metadata stream as a name dictionary, or null for a document that has `/Names` and no metadata.
- `PdfCatalog.GetOrCreateNames()` gives or creates the catalog's `/Names` dictionary. It read `/Metadata`: it
  replaced metadata that had been read before with an empty name dictionary.
- A document whose `/Names` holds its `/Dests` tree directly saves after the name dictionary is read. When `/Dests`
  had been read through the untyped elements first, reading `PdfCatalog.Names`, `HasNames` or `GetNames()` left a
  dead dictionary in `/Names`, and the save threw an `InvalidOperationException`.
- Reading a document does not change it. `PdfDocument.Outlines`, `PdfDocument.ViewerPreferences`,
  `PdfDocument.AcroForm`, `PdfCatalog.Names`, `PdfCatalog.Destinations`, `PdfForm.Fields`, `PdfFormField.Kids`,
  `PdfPage.Annotations`, `PdfPage.Resources` and `PdfPage.Contents` create the entry when the file has none, so that
  it can be read; `PdfPage.Contents` also makes an array of a single content stream. A save no longer writes such an
  entry while it is still as it was created, and puts back what the file had. An Append save wrote new objects: on a
  file with an approval signature the signature became Indeterminate, and on a certified file the save refused. A
  Modify save wrote empty entries. `PdfAnnotation.Contents` no longer creates an empty `/Contents` when it is read. A
  content array of one stream that was read from a file is written as an array; it was written as the stream's
  reference, so reading `PdfPage.Contents` made the save write the page. A content stream with a filter that
  `PdfPage.Contents` decoded is saved with its encoded data, `/Filter` and `/DecodeParms` as the file had them while
  the stream, its filter and its parameters are unchanged; it was saved decoded, so an Append save wrote it again and a
  certified file refused the save. A stream with a crypt filter is still saved decoded.
- A content stream with a predictor (`/DecodeParms` with `/Predictor`) that `PdfPage.Contents` decoded no longer keeps
  its `/DecodeParms`. When the save compressed the content again, the file kept the old parameters, so the page's
  content was read back through the predictor and was garbage.
- A link read from a file keeps its border. Every save added `/BS << /W 0 >>` and `/Border [0 0 0]` to each link
  that had none of them, which hid the border that the file's `/Border` or the default gave it. A link that this
  library creates still gets them.
- Signing or saving a file whose `/Outlines` names an object that a widget also names as its appearance keeps the
  bookmarks. The save put a new, empty outline root in place of `/Outlines`.
- A file whose trailer `/Size` is not an integer that fits an int (too large, a real number or a name), or is a
  reference to a missing object, opens for import and modification. It threw an `InvalidOperationException`
  ("expected to be of type 'PdfInteger'", or "Indirect reference without value") in every open mode.
- An update needs `/Size` to know which object numbers the file declares, so `PdfDocumentOpenMode.Append` refuses a
  file whose `/Size` is not a direct integer up to 8,388,608 with a `PdfReaderException`. A larger integer opened, and
  the update numbered its new objects past the largest object number (8,388,607), up to an overflow. A copy saved in
  Modify mode has a valid `/Size`.
- An update that needs an object number past 8,388,607, for a new object or for its cross-reference stream, is
  refused with a `NotSupportedException` before anything is written. It was written with such numbers, and the next
  update refused the file.
- An update numbers its new objects, and its cross-reference stream, after every number the file declares, including
  cross-reference entries that a too small `/Size` leaves out. It took the number such a free entry declares.
  `PdfDocumentOpenMode.Append` refuses a file that declares an object number past 8,388,607 with a
  `PdfReaderException`; new numbers counted on from `int.MaxValue` overflowed into negative numbers.
- Reading `PdfDocument.SecurityHandler`, or a permission of `PdfDocument.SecuritySettings` such as `PermitPrint`, on a
  file without encryption no longer changes it. The read put an empty `/Encrypt` dictionary in the trailer; an Append
  save wrote it, and the saved file no longer opened ("protected with an encryption not supported"). A document that
  is encrypted on save gets its `/Encrypt` then, as before.
- A file whose trailer or cross-reference stream holds the encryption dictionary directly, as MuPDF writes it, can be
  saved in Modify mode with `PdfReaderOptions.DoNotResetEncryption`. The save threw an `InvalidOperationException`
  ("already used as a direct one"); it now writes the dictionary as an object of its own and the file keeps its
  encryption.
- An encrypted file whose trailer holds the encryption dictionary directly (as MuPDF writes it) opens when its
  cross-reference table has to be rebuilt, for example after a wrong `startxref`. It threw a
  `NullReferenceException` with every password, also with none.
- A file whose catalog `/Pages` names a page, or whose page tree names an object that already plays another role,
  throws a `PdfReaderException`. It threw an `InvalidOperationException` ("This dictionary cannot be used anymore").

## 7.21.0

- A file encrypted with crypt filters (encryption V4 or V5) whose stream gives its `/Filter` or `/DecodeParms` as a
  reference to a later object opens. It threw an `InvalidOperationException` ("Indirect reference without value")
  with every password, while the same file without encryption opened. FreePDF wrote such files itself. The same for
  a stream whose `/Type` is such a reference; it threw a `NullReferenceException`.
- A crypt filter (ISO 32000-1 7.6.5) named through a reference, also one inside a `/Filter` array, is used when
  reading and when writing. A stream that named the Identity crypt filter that way was encrypted with the default
  filter on saving. Changed result: a stream that FreePDF 7.20 or earlier saved that way names Identity but holds
  encrypted bytes; it now reads as those bytes, as it does in other readers.
- `PdfPage.HasAnnotations` is false for a page whose `/Annots` is not an array, as `PdfPage.Annotations` reads such
  a page. It threw an `InvalidOperationException` for a dictionary, a number or a name. It is also true once an
  annotation is added to a page that had none; it kept its first answer.
- `ContentReader.ReadContent` reads content as text extraction does. A string that starts with FE FF or FF FE keeps
  its bytes: content strings are character codes (ISO 32000-1 9.4.3). One that started with FE FF was read as UTF-16
  text, so `CString.Value` held the decoded text and writing the content back changed its bytes; one that started
  with FF FE threw a `NullReferenceException`. A backslash before 8 or 9 is ignored, as before any character that is
  not an escape: `(a\8b)` is "a8b", it was "a", a backspace and "b". A number above the double range throws a
  `ContentReaderException` ("Number out of range."); it was Infinity on .NET and an `OverflowException` on .NET
  Framework. Inline image data that starts with `I`, such as `I(A`, no longer throws a
  `NullReferenceException`, and ">>" in a literal string of an inline dictionary is string data; it threw a
  `ContentReaderException`.
- Changed result: inline image data ends at the first `EI` between white-space in every mode, as text extraction
  has read it. Data that holds white-space, `EI` and white-space itself ends there. The default mode found the real
  end in one such case by chance: when the data ended with " EI" directly before the real `EI`.
- `ContentReader.ReadContent` keeps an operator that this library does not know (ISO 32000-1 7.8.2 allows them
  between `BX` and `EX`) with its operands, as an operator of the new `OpCodeName.Unknown` that keeps its name, and
  writes it back unchanged; it threw a `NullReferenceException`. `OpCodes.OperatorFromName` gives such an operator
  for a name it does not know; it returned null. Text extraction still skips them. The keywords `true`, `false` and
  `null` are operands (7.3.2, 7.3.9), as a `CLiteral`; in a `TJ` array, text extraction skipped such a keyword as an
  operator and lost the strings before it. An array may follow other operands, as such an operator may take them in
  any order; the parser threw a `ContentReaderException` ("Array within array..."), and text extraction lost the
  rest of the stream.
- An operator is every regular character up to the next white-space or delimiter (7.2.2), so `d0` and `d1` (the
  glyph metrics of a Type 3 font) and operators with `_` or a digit read whole. They were cut at the `_` or digit:
  `750 0 d0` read as the `d` operator and a stray number.
- The accessibility scanner reads content that holds an operator it does not know; it reported the document as
  unreadable.

## 7.20.0

- Behaviour change: a password-protected document is encrypted with AES-256 (encryption version 5, revision 6,
  PDF 2.0) unless you choose otherwise. It was AES-128 (version 4, revision 4, PDF 1.7). This applies when you set
  only a password, to `PdfDefaultEncryption.Default`, and to a file opened in `Modify` mode whose passwords you set
  again. For readers without AES-256, call `SetEncryptionToV4UsingAES()` or
  `SetEncryption(PdfDefaultEncryption.V4UsingAES)` first; that writes AES-128 in a PDF 1.7 file. A file opened in
  `Append` mode, or with `DoNotResetEncryption`, keeps its own encryption. Poppler 25.03, MuPDF 1.25.1, qpdf 12.2
  and pdf.js 6.5 open the new files with the user password and with the owner password.
- AES-256 accepts a password with a character outside the Basic Multilingual Plane, such as an emoji. Saving threw an
  `ArgumentException`, because SASLprep read the second half of the surrogate pair from the wrong position.
- Encrypting a document again with AES-256 moves every crypt filter of its earlier encryption to AES-256. A file whose
  AES-128 encryption had a crypt filter besides StdCF could not be saved.
- Saving an encrypted document raises its PDF version to the one its encryption needs, also when the version was
  lowered after the encryption was chosen. Such a file was written with, for example, AES-256 under a PDF 1.6 header.
- The signature verifier checks the CMSAlgorithmProtection attribute (RFC 6211) of a signature or time-stamp that
  signs one: its digest and signature algorithms must be the ones the SignerInfo uses. A signature or document
  time-stamp that names others there is Invalid; it was Valid, since neither .NET nor OpenSSL 3.5 checks the
  attribute. A signature time-stamp with such an attribute is not used, so its signature is at best Indeterminate.
  Absent and NULL parameters compare as the same, and so do an RSASSA-PSS field left at its default and the same
  field written out. Signatures without the attribute are unchanged.
- The signature verifier checks certificate, CRL and OCSP signatures made with ML-DSA-44, -65 and -87 (RFC 9881)
  and with the twelve SLH-DSA parameter sets, where .NET has the algorithm, and RSASSA-PSS with the parameters
  .NET verifies (MGF1 with the signature's hash, a salt as long as the hash). It knew RSA with PKCS #1 v1.5 and
  ECDSA only, so revocation data signed otherwise was not used, and a B-LT signature in such a PKI was at best
  Indeterminate. ML-DSA is there on .NET 10 with OpenSSL 3.5 or later and on Windows with ML-DSA in CNG (Windows
  Server 2025), for .NET 8 and .NET Framework through Microsoft.Bcl.Cryptography. SLH-DSA is there on .NET 10
  with OpenSSL 3.5 or later; .NET 10 marks its type experimental, and a runtime that changes it makes SLH-DSA
  "cannot check" here.
- A signature or document time-stamp made with ML-DSA or SLH-DSA on a platform without the algorithm is
  Indeterminate, and its reason names the algorithm. On .NET Framework a genuine SLH-DSA signature was Invalid.
- On .NET Framework (the netstandard2.0 build), a document time-stamp is Indeterminate: that build does not check
  document time-stamps. It was Invalid, whatever its algorithm.
- `PdfSharpDefaultSigner` refuses a digest too weak for an ML-DSA or SLH-DSA key with an `ArgumentException`.
  RFC 9882 and RFC 9814 need at least twice as many bits as the key's security level: SHA-256 for ML-DSA-44 and
  the 128-bit SLH-DSA sets, SHA-384 for ML-DSA-65 and the 192-bit sets, SHA-512 for ML-DSA-87 and the 256-bit
  sets. It signed with any digest, SHA-1 included, because .NET does not check this. SHA-512 suits every such
  key. Signing with these keys is tested on .NET 10; OpenSSL 3.5 verifies the ML-DSA signatures.
- A signature with an ML-DSA or SLH-DSA key carries the CMSAlgorithmProtection attribute (RFC 6211), which
  RFC 9882 recommends: it signs the digest and signature algorithms, so a validator that checks it notices when
  either is swapped. Signatures with other keys are unchanged.

## 7.19.1

- Opening a page whose `/Annots` array is an object of its own and holds numbers, names or strings no longer
  changes that array. Opening dropped those entries from the array itself, and a save or a signature wrote it
  so: when the array was also the page's `/MediaBox`, the saved or signed page lost its box and read as US
  Letter. The page now gets a new array with only its annotations, and the file's array stays as it is. An array
  whose other entries are only `null`, and an array that several pages list, are cleaned up in place, as before:
  a copy for each page would cost pages times entries.
- Opening a form types only streams under a widget's `/AP` as form XObjects. It also typed dictionaries and
  objects that already had a type: a bookmark that a widget listed as an appearance made the outline root a form
  XObject, and saving or signing then replaced the file's `/Outlines` with an empty one, so the bookmarks were
  gone.
- Signing a form whose `/SigFlags` is not a number (`null`, a string, a name) sets SignaturesExist and
  AppendOnly; it threw InvalidOperationException. A number that lacks one of them (4, 5) now gets both: only
  values below 3 were raised. The other flags of the number stay, also when `/SigFlags` refers to it.
- The ASCII85 filter logs the characters outside its alphabet once per stream, with their count. It logged an
  error for each one, a call with its own argument array for every such byte of a stream.

## 7.19.0

- New `PdfReaderOptions.MaxDecodedStreamBytes` (default 256 MiB): the most one operation decodes from a
  document's streams. It holds for a stream's `UnfilteredValue`, `TryUncompress`, `TryUnfilter` and
  `ToString`, for page content when `XGraphics.FromPdfPage` draws on a page and when `ContentReader` or
  `XPdfForm` reads one, for attachments, and for the document security store when validation data is added.
  Every filter stage counts, and a stream that a page lists four times counts four times. Page content that a
  document keeps decoded for drawing may total the limit, or 64 times its encoded size if that is more. Beyond
  that a `PdfReaderException` names the stream and the limit, and the document is left as it was. These streams
  had no limit: under a 1 GiB heap limit, a file of 757 bytes whose content inflates to 1.8 GiB made
  `XGraphics.FromPdfPage` and `ContentReader.ReadContent` throw OutOfMemoryException; both now refuse it after
  518 MiB. A page that lists a stream of 64 MiB four times allocated 1,024 MiB for `ContentReader`; it is now
  refused after 512 MiB. Text extraction, the accessibility scan and XMP metadata keep their own limits.
- New `PdfDocument.MaxDecodedStreamBytes`: the limit of a document, which an opened document takes from its
  reader options. A new document has the default; set it there to change the limit for pages imported into it.
- New `XPdfForm.FromFile(string, PdfReaderOptions?)` and `XPdfForm.FromStream(Stream, PdfReaderOptions?)`: the
  form opens its file with these options, for example a higher `MaxDecodedStreamBytes`.
- `ContentReader` and `XPdfForm` read a page's content without changing the page: its streams are no longer
  decoded in place, and the joined content is no longer added to the document, where it stayed for each read.
  For a page whose content inflates to 64 MiB they allocate 192 MiB (256 MiB before).
- `XGraphicsPdfPageOptions.Replace` does not decode the content it replaces. It allocated 128 MiB for a page
  whose content inflates to 64 MiB; now it allocates nothing for it.
- Decoding ASCIIHex data leaves the stream's own bytes as they are. The filter removed white space by moving
  the bytes of the stream itself, so the stream changed while its `/Length` did not.
- Data in ASCIIHex, ASCII85 or DCT that counts against a limit is judged by exactly what it decodes to: white
  space is not counted, and DCT data passes through the filter as it is.
- The signature check of later changes reads each revision as the file has it, before FreePDF gives any object a
  type, and compares every object that either revision reaches, entry by entry. It compared typed objects: a page's
  /MediaBox was read as a rectangle, which no longer referred to the object the file names, and reading the bookmarks
  set their /Parent, /Prev and /Last and limited /C. So a later change to an array that is a page's /MediaBox and also
  its /Annots, or to one of those bookmark values, went unseen and the signature stayed Valid. These were the two known
  limits of 7.10.1 to 7.18.1; both are closed. The tests listed seven cells of the first kind: the four with the
  /MediaBox array were a gap for files whose signer keeps that array as it is, and the three with a bookmark that a
  widget also lists as an appearance were refused already when signed by hand.
- After a signature, the form's /SigFlags may only gain the flags a new signature sets (1 and 2). Clearing a flag or
  setting another is a change, and a missing or null entry counts as 0; any value passed.
- An object that a later revision removes while the file still refers to it counts as changed.
- The signature check reads each revision as viewers do. An object that a newer cross-reference section marks free,
  or whose number it gives another generation, is gone from that revision: FreePDF kept the older section's object,
  so an update that emptied a signed page this way left the signature Valid. A string is compared by its bytes as the
  file has them, not as text: `<FEFF0000FF00>` and `<FFFE000000FF>` read as the same UTF-16 text, but as an image's
  colour table one is green and the other blue. A number is compared by its value, not as FreePDF writes it with
  seven decimals: a form's /Matrix changed from 0.00000001 to 0.00000004 passed. Values written another way stay the
  same: a real that is exactly an equal integer, a hex string for a literal one, the keys of a dictionary in another
  order. 7.10.1 to 7.18.1 reported these changes as Valid.
- Check boxes and radio buttons that share one dictionary of appearance states: the reader types that dictionary
  once when it opens the file, not once for each widget. 4,000 widgets sharing 50,000 states (1.4 MB) took 11 seconds
  to open in 7.18.1, and every 7.x release was affected; they take 0.3 seconds now. The signature check also lists
  such a dictionary once (81 seconds to check in 7.18.1, 1.7 now), and looks up the names a /Lock or FieldMDP
  transform lists instead of comparing each field with each name (30,000 fields and 30,000 names: 15 seconds in
  7.18.1, 2.5 now). A name that such a list gives as a string object is taken once however often the list names it,
  and a name longer than a field's name can be (4,096 characters) is left out: it locks nothing.
- Signing a field whose /Lock lists a name as a string object keeps that reference in the signature's FieldMDP
  reference. The signer copied each listing as a string: a file of 112 KB whose lock lists one string of 100,000
  characters 2,000 times was signed into 200 MB (from 7.6.0), and more listings ran out of memory.
- The changes are judged in the order of their object numbers. When an update makes several, the reason may name
  another part of the same change: for example the page's /Annots instead of the form's /Fields for a new field.
- What the fields a signature locks, or the visible empty signature widgets, draw in common (a font, its widths, a
  form XObject) is walked once for all of them, not once for each. 4,000 locked fields drawing one chain of 4,000 form
  XObjects took 24 seconds to check in 7.18.1 and take under 2 now (with an incremental update after the signature).
- The walks of one check over a signed file's objects share one budget: 64 steps for each entry of the objects
  compared, and a million more. Beyond it the signature is Indeterminate, and an Append save of the file is refused
  with a `PdfReaderException`. Each walk had its own limit and its own outcome. An ordinary file needs a few steps
  for each entry; what the budget stops is a shape that makes a walk repeat, such as a page tree that is one chain of
  thousands of nodes, which each page climbs for the attributes it inherits. A direct dictionary that many pages
  inherit, such as their /Resources, is walked once for all of them. A visible empty signature widget's
  appearance is now walked to the end: beyond 10,000 objects it counted as changed, also when nothing in it was.
- The signature check opens the file and the earlier revisions it reads on their own within one budget for the
  cross-reference and object streams they decode while they are opened (and the metadata streams of an encrypted
  file that may not be encrypted): four times that of one opening, 1 GiB or 256 times the file's size. Each opening
  had a budget of its own, so a file with 64 revisions could decode about 15 GiB. An opening that a limit refuses is
  no longer tried again in Import mode, which decoded the same streams again. The XMP metadata that an opening in
  Append mode reads is not part of that budget: it is read only when it is at most 16 MiB, in each opening.
- An empty stream in the /Certs of the document security store is left out on every platform. Before .NET 9 it
  gave an empty certificate on Windows, and the signature check then failed with a NullReferenceException, so every
  signature of the file was Indeterminate.

## 7.18.1

- Opening an encrypted file whose `EncryptMetadata` is false decodes its metadata streams, to see whether they are
  encrypted. That decoding had no limit. It now counts against the limits for cross-reference and object streams:
  64 MiB for one stream, and 256 MiB or 64 times the file's size for all that are decoded while the file is opened.
  A file beyond them is refused with a `PdfReaderException`.
- The LZW decoder keeps its table when a clear code comes. It made the table anew, with 8,192 entries, for each one,
  so a small stream of clear codes took memory and time out of proportion to what it decoded to, also while a file
  was opened.
- The LZW decoder keeps its state in the call. It kept it on the filter, which all documents of a process share, so
  streams that were decoded on several threads at the same time failed or mixed.
- Data in ASCIIHex or ASCII85 that counts against a limit is judged by the most it can decode to, not by four times
  its length.

## 7.18.0

- A text or choice field value that the form's own font cannot write, such as Polish, Greek or Cyrillic text
  in a Helvetica field, is drawn with an embedded font (a TrueType font as a Type 0 font with a ToUnicode
  map). Such a value got no appearance before: viewers were asked to build one (NeedAppearances), a PDF/A
  document refused the value, and `PdfDocument.Flatten` threw. The new `PdfForm.FallbackFontFamily` names the
  family; without it the family is one like the form's font (Arial for Helvetica, Times New Roman for Times,
  Courier New for Courier), found as for `XFont`. The form's default appearance and resources are not
  changed, and a value that the form's font can write is drawn exactly as before. FreePDF writes one glyph
  for each character from left to right, so it draws Latin, Greek, Cyrillic, Armenian and Georgian text,
  punctuation and symbols, and Chinese, Japanese and Korean. Any other text stays with the viewer, as before
  (Hebrew, Arabic, the Indic scripts, Thai, Khmer, combining marks without a composed character, emoji), and
  so does a value with a character that the font found has no glyph for. The refusals of `Flatten` and of
  PDF/A documents now name the font and the character. The font must have TrueType outlines: font
  collections and CFF fonts are still not used. Bold and italic are not simulated.
- A field's font keeps the widths of the 256 character codes that its text can have. Flattening copied the
  whole `/Widths` array for every field: 300 fields that share an array of a million entries allocated
  2.4 GB.
- A decomposed character that WinAnsi has as one character, such as "e" with a combining acute accent, is
  drawn with the form's font; it was left to the viewer.
- A copy of a form field (`Clone`) no longer takes the original's place in its page's `/Annots` when the
  document is saved: the copy shared the page's view of the field.
- A file opens when a widget's `/AP`, or the `/N`, `/R` or `/D` entry in it, is an array, a number or a
  string: `PdfReader.Open` threw an ArgumentException or an InvalidOperationException. The same holds for
  other entries of another kind than their key asks for, such as `/AcroForm` or `/Outlines` in the catalog.
  A read that asks for a dictionary or an array (`GetDictionary`, `GetArray` and their typed forms) treats
  such an entry as absent; a member that creates a missing entry, such as `PdfDocument.Outlines`, replaces
  it, as it already replaced an entry that names an object with another role. `GetValue` on a key whose
  metadata asks for a dictionary or an array reports an array or a dictionary of the other kind with an
  InvalidOperationException, as it does for a number or a string (it was an ArgumentException); a damaged
  `/CF` array in the encryption dictionary is therefore a `PdfReaderException` now.
- An annotation that is not a widget but that the form lists among its fields (or among a field's kids)
  stays in its page's `/Annots`. The reader took it off the page, so a save wrote the page without it.
- The accessibility scan finds the structure object reference (`/OBJR`) of a form field's own widget. It
  reported "Link or widget has no structure OBJR association" (`FPDF-A11Y-ANNOT`) for every widget that is
  one object with its field, because the page and the structure tree gave it two views of that object.
- `PdfDocument.Flatten` takes time in proportion to the number of widgets. A page with 32,000 fields took
  31 s, because the search for a free XObject name began again for every widget.
- Reading the selection of a choice field (`SelectedIndex`, `SelectedValue`, and flattening) takes time in
  proportion to its options and values. A list box with 32,000 selected options took 3.6 s for each read.

## 7.17.0

- New accessibility rule `FPDF-A11Y-GLYPH`: a shown code must not select the .notdef glyph (Matterhorn
  31-030, any rendering mode), and visible text must select glyphs that the embedded program contains
  (31-011). It reads embedded TrueType programs (glyph count, cmap, post names), Type 1 programs
  (built-in encoding, CharStrings names), CFF programs (charset, built-in encoding, CIDs) and Type 3
  procedures; OpenType programs in `FontFile3` give `NotChecked`. Rule set and requirements inventory
  1.3.0.
- The glyph tables add the ISO 32000-1 Annex D glyph names of WinAnsiEncoding and MacRomanEncoding.

## 7.16.0

- The accessibility preflight checks Unicode mappings for character codes used on pages and in
  invoked forms. It reads ToUnicode maps, the named WinAnsi, MacRoman and MacExpert encodings, and
  `/Differences` names from the Adobe Glyph List and the Zapf Dingbats list. A shown code that maps to
  U+0000, U+FEFF or U+FFFE fails. Each page reports its first missing mapping and its first forbidden
  value, with the font and code. Encodings outside native coverage produce an incomplete result.

## 7.15.0

- New `PdfTextExtractor` reads the text a page draws: `GetText` gives the page or document text in reading
  or content order, `GetTextRuns` each run with its baseline position, font size and font name. It decodes
  ToUnicode CMaps, StandardEncoding, WinAnsiEncoding, MacRomanEncoding, the Symbol and ZapfDingbats
  encodings and `/Differences` through the Adobe Glyph List, and Type0 fonts with Identity or embedded CMaps.
  Form XObjects are read; `PdfTextExtractionOptions` bounds decoded bytes, form nesting and results.
- New `PdfLineExtractor.GetLineSegments` gives the straight segments of painted paths.
- Every package carries `THIRD-PARTY/Adobe-Glyph-Tables.txt`, the notices of the glyph lists and AFM data the
  text extraction tables come from.
- Documentation: a guide to the drawing API (getting started, pages and coordinates, text, fonts, shapes,
  images, documents with many pages, existing files, links and bookmarks, metadata and passwords), and an API
  reference built from the XML comments, at https://io7.github.io/FreePDF/. Every example in the guide is a
  test in `src/samples/FreePDF.Samples`, and CI checks that the guide shows the tested code. The package
  readme links the site.
- The XML comment of `PdfDocumentOpenMode.Append` no longer says that encrypted documents and nested page
  trees are not supported; both work since 7.5.0 and 7.7.0.

## 7.14.1

- `MaxDuration` and the cancellation token of the accessibility scan now also
  stop the reader while it opens the PDF; `freepdf-a11y --timeout` covers that
  step too. Before, neither did, although the 7.14.0 documentation said the
  token did: a 60 MiB file of 1.5 million objects took 13 s to cancel after a
  200 ms token and 10 s to end under `--timeout 1`. Both now stop less than
  0.4 s after the limit.
- The preflight guide states how much memory opening a PDF takes: about 500
  bytes per object, so millions of small objects in compressed object streams
  can need several GB within the default `MaxFileBytes`.

## 7.14.0

- The accessibility scan reads page and form content one operator at a time
  instead of building the whole stream as objects first. A 20 KB file whose
  content decompresses to 20 MB of `q` operators used 2.4 GB and now uses
  152 MB.
- Equal consecutive saved graphics states (`q`) share one entry. More than
  65,536 distinct saved states make the scan incomplete.
- XMP metadata nested deeper than `MaxDepth` is not checked (`TITLE` and `UAID`
  are `NotChecked`). Before, each nested `pdfuaid:part` joined the text of all
  its descendants: a 124 KB file used 382 MB.
- A failure found in content before a parse error is now kept. Before, the
  parse error discarded every finding in that stream.
- A form drawn several times on one page is compared with the structure's
  MCIDs once per page, so a missing MCID is reported once, not once per drawing.
- New `PdfAccessibilityScanOptions.MaxDuration` (default 2 minutes, `null` for
  none) ends a scan as incomplete and keeps the failures found so far.
  `freepdf-a11y --timeout SECONDS` sets it (default 120).
- A shared whitespace-only `/Alt`, the MCIDs of a form drawn many times and a
  `/CharProcs` dictionary shared by Type3 fonts are each checked once instead of
  once per use. Files of about 1.3 MB took 1 to 3 s, and up to an hour within
  the default limits.
- The XMP declaration and title checks summarise each element once, so their
  work no longer depends on the nesting depth. A `pdfuaid:part` still counts
  when its whole text is exactly `1`, in any of the RDF forms.
- A scan whose `MaxDuration` ran out is never reported as completed, also when
  the scan is short.
- Tests scan nine hostile inputs in a process with a 256 MiB .NET heap limit
  and a 20-second `MaxDuration`, and check each input's expected outcome.

## 7.13.0

- The native accessibility scanner follows Form XObjects and resolves named
  marked-content properties. It checks painting, visible fonts and structure
  references inside nested forms. A page and a form can each use the same
  marked-content ID. Drawing a form that owns marked-content IDs twice raises
  `FPDF-A11Y-MCID`.
- Finding locations are bounded: resource names are cut to 127 bytes and a
  location keeps at most 1,024 characters. A long form name repeated in many
  findings no longer exhausts memory.
- The font check no longer follows a Type0 font into another Type0 font. It
  fails such a chain once (since 7.11.0 the chain was followed font by font).
- The veraPDF adapter reports output above its limit as such, instead of as an
  oversized input. When the input bytes change during validation or cannot be
  read again, the incomplete result keeps no rule counts or findings (both since
  7.12.0).
- JSON and HTML reports cut structure-order alternative text after 1,000
  characters; the API keeps the whole text (since 7.11.0, shared text was
  repeated in full for every element).
- Repeated content findings are deduplicated by page and PDF object, not by
  location text, so shortened locations cannot merge two findings.

## 7.12.0

- `freepdf-a11y --requirements` lists all 137 Matterhorn 1.1 conditions. The
  inventory records source references, native coverage, human tasks and
  informative mappings to WCAG 2.1 and 2.2. It does not assign document verdicts.
- `--verapdf PATH` adds optional independent PDF/UA-1 machine validation. Reports
  keep native findings and veraPDF results separate and retain human review.
  Missing tools, timeouts, unsupported profiles and inconsistent reports produce
  an incomplete outcome. A detected failure from either validator gives exit code
  1 even when the report is incomplete. Both validators inspect the same private snapshot.
- Native-only JSON retains its existing shape. Opting into independent validation
  produces a version 2.0 JSON envelope with both reports and a combined status.
  SARIF uses separate runs. The optional validator is not bundled or downloaded.

## 7.11.0

- `PdfAccessibilityScanner` checks existing PDFs without changing their bytes.
  It reports detected failures, unsupported content and required human review.
  Reports include rule IDs, page/path locations, guidance and the document hash.
  Coverage is partial PDF/UA-1. It does not certify ADA, WCAG or complete PDF/UA
  compliance. A file the reader had to repair gives an incomplete scan, and
  `HasFailures` reports failures found in an incomplete scan.
- `io7.FreePDF.Accessibility.Tool` adds the `freepdf-a11y` command for .NET 10.
  It prints a text summary and exports JSON, SARIF and offline HTML reports.
  Detected failures exit with 1, also when the scan is incomplete. CI runs the
  Linux-built package that publication promotes on Linux, and a package built from
  the same revision on Windows, against positive, negative, incomplete and
  malformed synthetic PDFs.
- PDF numbers and page rectangles retain more coordinate precision when saved.
  This fixes a rendering shift found when saving a Chromium-generated PDF. Values
  from ±1e38 on stay within the single-precision range readers support.
- The producer corpus defines 84,000 synthetic PDFs: 28,000 parameter sets from
  FreePDF, ReportLab and Chromium. Pull requests check 180 PDFs, nightly runs
  check 1,800, and weekly/manual full runs check 84,000 across 24 shards.
  Files selected by scenario hash also receive rendering comparisons for every
  page, covering every page geometry.
- Release checks now include the accessibility workflow and the exact installed
  CLI package, including its executable command, notices and package hash.

## 7.10.2

- `PdfSignatureVerifier`: a signature with a time-stamp no longer stays
  Indeterminate (revocation Unknown) because the CRL for its issuing CA is
  older than the signature. For a time that a time-stamp proves, 7.10 took only
  revocation data issued at or after that time. A root publishes the CRL for
  its CAs a few times a year, so every new signature stayed Unknown until the
  next CRL (seen with real files: a CRL of 1 October, valid until 1 May, and a
  signature made later in October). For a CA certificate, revocation data whose
  validity window covers the validation time now counts, as it already did for
  a signature without a time-stamp. The window must also reach the signing
  time. The signer's own certificate still needs data from after the
  time-stamp.
- `PdfRevocationCheck.Online`: when an OCSP answer cannot be checked (a
  signature algorithm FreePDF does not verify, a responder certificate it does
  not accept), the certificate's CRL is asked. Before, the CRL was asked only
  when the responder gave no answer at all, and the certificate stayed Unknown.
- `PdfRevocationCheck.Online`: a time-stamp authority's chain is asked about
  also when the DSS vouches for it with data that has run out. A key compromise
  recorded after that data was issued voids the authority's time-stamps, and
  only the CA's current answer shows it. With data that is still current,
  nothing is asked, as before.

## 7.10.1

- Small hostile files no longer overflow the stack when they are opened, in any
  mode (and so also in `PdfSignatureVerifier`). A stack overflow ends the
  process; no exception handler stops it. Three structures recursed once per
  level:
  - arrays and dictionaries nested inside each other: deeper than 256 levels
    they are now a parse error (`PdfReaderException`), which also bounds the
    code that later walks a direct object (writing, decrypting, copying);
  - a chain of streams whose /Length is the next stream: a /Length read for
    another stream's /Length is not followed further, and the stream's length is
    found from `endstream`;
  - a form whose field tree is thousands of levels deep: a file whose fields
    with kids nest more than 100 levels deep throws `PdfReaderException` when
    it is opened (dropping the deeper fields would hide them from signature
    checks).

  A file of 50,000 nested arrays and a chain of 20,000 stream lengths crashed
  7.10.0 even in Import mode.
- More small hostile files that crashed or hung 7.10.0:
  - a form field whose /Parent is itself: the field's value, flags and full
    name, and the appearance of a flattened field, followed /Parent without
    end. Walks up through /Parent now stop at 100 fields and at a field already
    visited;
  - a stream whose /Filter is an array that holds itself: a filter array
    whose entries are not all names is not applied;
  - 50,000 nested `[` in a content stream read with `ContentReader`: content
    arrays nest at most 32 levels;
  - a cross-reference section with a run of `R` tokens where a number belongs:
    an old fallback in the integer reader recursed once per token. It is
    removed;
  - clearing the value of a field that is its own parent, or asking a field
    without a type of its own for its type.
- XMP metadata nested more than 64 levels deep is not read (the XML DOM reads
  and writes it recursively); it stays in the file as it is.
- XMP metadata is read (to keep a file that claims PDF/A in agreement with its
  document information) only when it is at most 16 MiB. Its filters are applied
  one at a time: Flate is inflated up to that limit, any other filter decodes at
  most 16 KiB, a chain has at most four filters, and decode parameters that
  change the data (predictors, LZW's /EarlyChange) are not read. A few kilobytes of Flate could inflate to
  gigabytes when a file was saved or opened in Append mode. Metadata that is not
  read stays in the file as it is.
- The cross-reference and object streams the reader decodes while it opens a
  file decode to at most 64 MiB each, and to at most 256 MiB or 64 times the
  file's size together; beyond that the file is refused with
  `PdfReaderException`. Flate and LZW stop at the limit as they decode, at
  every filter of a chain, and every stage's output counts as it comes out,
  also what a predictor then drops and what came before damaged data ended
  the stream: a few hundred bytes of Flate applied twice could inflate to
  gigabytes before anything was checked.
- The objects read from an object stream may together span no more bytes than
  the stream holds. Its header could point many objects at the same bytes, such
  as one long string, and each was read and kept on its own: 1 MiB read 4,096
  times is 4 GiB of text.
- An object in an object stream is read without the token after it (it can
  have no stream): thousands of objects pointing at one empty array before a
  long string each scanned that string again.
- The objects, trailers and cross-reference streams read from a file may
  together span at most twice the file: objects or trailers written inside one
  another's strings, each reached by a right cross-reference entry or /Prev,
  each kept the same long text.
- A classic cross-reference entry that is repaired (it names another object
  than the one at its position) takes the generation found there as well as the
  number. Thousands of entries pointing at one long string, each with another
  generation, stayed apart and each read and kept the string.
- The PNG predictor of a stream (/DecodeParms /Predictor 10 to 15) sizes its
  rows from the data: a few bytes whose /Columns claimed rows of 256 MiB
  allocated two such rows before reading anything. An incomplete last row is
  left out instead of failing.
- A file whose trailer is nested past the reader's limits is refused instead of
  rebuilt from its objects: the rebuild skipped that trailer and could pick
  another revision's catalog. Limit refusals met during a rebuild are no longer
  skipped either.
- When a form cannot be flattened, the message names the first 10 fields, each
  shortened to 200 characters, and counts the rest; the names are built only
  that far. It named every field in full, so a form with thousands of long
  names, or a deep field tree whose every level reuses one long name, built
  gigabytes of text. Other messages that name a field are shortened the same
  way.
- Flattening adds its streams around the page's content without decoding it:
  a page whose content was Flate applied twice was inflated whole.
- The object number at a position is read once, however many cross-reference
  entries point there, and what the entries' headers span together is limited
  to twice the file: a number padded with a megabyte of zeros was scanned again
  for every entry, also for entries pointing one byte further into the zeros
  each.
- Flattening refuses forms whose values would make more than 64 Mi characters
  of new appearances (one long value with thousands of widgets, a list box whose
  options repeat one long text, or a long default appearance, which each
  appearance copies), and leaves the document as it was. It counts them before
  it joins or draws any text. The default appearance's colour operands are
  written again as plain numbers, and a font name longer than 127 bytes is not
  used, so each appearance and each list-box option adds a bounded amount. The
  default appearance each field parses counts too.
- A content stream that ends inside a literal string ends the string there.
  The content lexer appended end-of-file characters to it until memory ran
  out. Wrapping a multiline value measures each word
  once: it measured the whole line again for every word. Its closing `Q` starts on a new line, so it cannot join
  the page's last token or comment.
- Flattening gives an appearance stream without /Subtype the /Subtype /Form it
  needs to be drawn into the page. The check for a missing entry never matched.
- Bookmarks with children get the right /Count (ISO 32000-1 12.3.3): the
  number of descendants visible while the item is open, negative while it is
  closed, and on the outline root the number of visible items. FreePDF counted
  only descendants that were added already open, so an open bookmark whose
  children were closed, or were opened after being added (merged bookmarks),
  had no /Count and showed closed; closed bookmarks never got their negative
  count. `PdfOutline.Opened` now reads an opened file's open state from /Count
  (it read false). An item read from a file keeps the /Count it was written
  with until it or an item below it changes, so signature checks still see a
  later update that changed only a /Count, and an Append-mode save writes no
  outline item that did not change. Counts are computed in one pass.
- A file whose outline is nested thousands of levels deep no longer overflows
  the stack when it is opened in Append mode (as `PdfSignatureVerifier` does),
  saved or merged: reading an outline item recursed once per level, and a stack
  overflow ends the process. Items more than 200 levels deep are not read; they
  stay in the file as they are. The deepest item read keeps its unread
  children (only the sign of its /Count follows `Opened`), and adding a child
  to it throws `InvalidOperationException`.
- `PdfSignatureVerifier` bounds its work on hostile files:
  - Earlier revisions are read one at a time and kept only when they hold a
    removed signature, and only where a revision ends (a byte range may end
    anywhere). Each is a copy of the file up to its end; a small file with
    thousands of updates cost gigabytes and kept them until the check ended.
  - A file with more than `MaxRevisions` revisions or `MaxSignatures`
    signatures and document time-stamps (new options, 64 each by default)
    throws `InvalidOperationException`, rather than give an answer that could
    leave out a signature a later update removed. Discovery stops as soon as
    it finds more, and field names and signature keys are bounded.
  - A revision that does not open in Append mode is read in Import mode, so the
    signatures in it are still found; later changes are then not compared
    (Import mode writes some objects differently from the file) and the result
    is at best Indeterminate.
  - When the DSS inflation budget runs out, what was already read still
    counts. An OCSP response or CRL left unread (too large for an item or for
    the budget left) makes the DSS show no certificate as not revoked, also
    after an online check that found nothing new.
  - A visible empty signature widget whose appearance has more objects than the
    check of later changes walks (10,000) counts as changed.
  - Saving a wide outline no longer searches every item's siblings for its
    position (quadratic), and field locks no longer build a copy of each locked
    name for every field they test.
  - A form field whose fully qualified name is longer than 4,096 characters
    makes the permission check (and a FreePDF save under a signature's rules)
    fail instead of building every such name. Opening a file in Append mode
    reads no names, so an unsigned file with such a name still opens and saves.
  - A visible empty signature widget whose /Parent leads back to itself no
    longer makes the check allocate until memory runs out.
  - Every byte inflated from the DSS counts against its 64 MiB budget, also
    when an item turns out too large, and each DSS stream is inflated once and
    read once per kind of entry (a CRL also listed as a certificate is still
    read as a CRL).
  - The DSS of the revision a document time-stamp covers is read once per
    time-stamp, one at a time.
  - An OCSP response or CRL in a form the DSS reader does not read (a filter
    other than plain Flate, or Flate with a predictor) also makes the DSS show
    no certificate as not revoked. Only a response or CRL too large to read
    did; a revoking CRL written this way was skipped, and a good OCSP response
    made the signature Valid. A null filter and parameters that change nothing,
    such as `/DecodeParms [null]` or predictor 1 with its row description, are
    read as none.
  - An OCSP response or CRL that FreePDF cannot parse, or that says a
    certificate was revoked before the signature but cannot be used for
    whatever reason, keeps that certificate from being shown as not revoked:
    signed with an algorithm FreePDF does not verify (such as RSASSA-PSS), by
    a responder it cannot find (its certificate may be only in the DSS, or in
    the response among others with the same name, as after a key rollover) or
    does not use (a delegated responder without id-pkix-ocsp-nocheck), with a
    signature that fails, or of a kind it does not handle (a delta CRL, a CRL
    scope, partition or critical extension it does not read or cannot match
    to the certificate). Such data was dropped as if it said nothing, so a good
    answer of the other kind made the signature Valid. A forged entry can now
    only make a result worse. A revocation dated after the signature leaves it
    as it was. A responder is looked for among all the response's certificates
    and the DSS's.
  - A CRL's issuer name is compared with the issuer's as RFC 5280 7.1 does,
    whatever string type or Unicode form encodes the same text, and a CRL that
    lists the certificate and was signed with the issuer's key is the issuer's
    whatever name it gives. A revoking CRL whose name used UTF8String where the
    certificate used PrintableString was taken for another issuer's and
    dropped. An OCSP response's issuer name hash is matched against the issuer
    name as the checked certificate writes it (RFC 6960 4.1.1), or the
    issuer's own. A CRL that lists the certificate keeps it from being shown as
    not revoked whatever FreePDF makes of the CRL's scope: a partition whose
    distribution point differed from the certificate's only in the host name's
    case was taken to leave it out.
  - An appearance stream that the page also draws, through another form
    XObject, a font, a pattern or a soft mask, counts as page content: changing
    it after a signature is not form filling. Only the XObjects the page named
    itself counted, so a field appearance that a nested XObject also drew could
    change the signed page and leave the signature Valid. The walks over what a
    page, a signed or locked field, or an empty signature widget draws follow
    every entry whatever its name: they skipped /P, /Parent and /Kids
    everywhere, also where these are resource names, so an XObject drawn as
    /P could be changed as another field's appearance. What a page, a field or
    a widget draws (its content, resources and appearances) is now followed to
    the end, whatever it reaches: a dictionary that calls itself a page, the
    catalog or a page used as resources no longer ends the walk. A page's
    boxes, rotation and other entries (and those it inherits) count as what it
    draws, but not its place in the document (the page tree, separations, the
    document part), annotations, beads, actions or private application data. So
    do the catalog's optional content properties, which decide what is visible,
    and its output intents. What a page
    draws gets none of the exemptions for later changes, whatever else it also
    is (an appearance, the document information, a field, validation data).
    Beyond 1,000,000 objects reached from pages, 100,000 from a protected field
    or 10,000 from an empty signature widget, a page counts as drawing every
    appearance and DSS object, the protected field's update is refused, and the
    widget counts as changed.
  - The catalog, the form, a page and the page-tree nodes keep their rules
    whatever other role a file also gives them (a field's or an annotation's
    appearance, the document information, the metadata): those exemptions were
    checked first, so a page-tree root also listed as a text field's rollover
    appearance could be replaced with one that adds a page. What an annotation
    other than a widget draws, followed to the end, may change only where
    annotations may, also where it is an editable field's appearance: a stream
    a stamp shared with such a field, directly or through a nested XObject,
    passed as form filling after an approval signature and under a
    certification that permits only form filling. So did a stamp that the form
    also lists as a field: the reader takes such a field off its page's
    /Annots, but a viewer still draws it, and it now keeps the annotation rule.
  - The exemptions for later changes (a field's or an annotation's
    appearance, an annotation, the document information, the metadata, as
    already the validation data) hold only for an object the document reaches
    through that role alone. A file could list an object that has another
    role as an appearance and so exempt its change: the page tree's indirect
    /Kids, through which a page could be replaced; or a stamp's or an empty
    signature widget's indirect /F flags, which a change from Hidden to 0
    revealed. The root of the page tree placed in a page's /Annots as a stamp
    could be rewritten as an annotation. The page tree's indirect /Kids arrays
    count as the page tree, also where a file makes one a page's /Annots.
  - A page's annotations that stay must keep their order (a later one is drawn
    over an earlier one); a new order needs the annotation level. The order was
    not compared, so a stamp moved after a filled-in field could cover it and
    leave the signature Valid.
  - The checks that tell the roles apart no longer fail on a resource map with
    entries named /AP and /Subtype. The structure tree is walked when they look
    for other ways to an annotation (only its references to annotations are
    left out): its root, also placed in /Annots as a stamp, could otherwise be
    rewritten as an annotation.
- Opening a file no longer resets a text annotation's icon (/Name) to Comment
  or a stamp's colour (/C) to yellow; saving wrote the reset values, and
  `PdfSignatureVerifier` could not see an update that changed them. In Append
  mode the page tree's root keeps the /Count of the file, so a later update
  that changes it is a change.
  - The type of a signature field is looked for through as many parent fields
    as the reader accepts (100), and a type stored as an indirect object
    counts. The check stopped after 32, so the widget of an empty signature
    field whose /FT /Sig sat higher up could draw over the signed page
    unreported.
  - A limit refusal met while reading an earlier revision's stream /Length is
    recognised as one, and the check throws. It was wrapped as an ordinary read
    error, and the revision, which may hold a signature a later update removed,
    was skipped.
- The permission check of later changes (in `PdfSignatureVerifier`, and in a
  FreePDF save under a signature's rules) inherits a field's type from its
  parent when the field has no /FT of its own, and reads a type stored as an
  indirect object. It took the missing entry for a type, so a signed field
  whose /FT /Sig is on its parent did not count as signed: its lock was not
  applied, and adding validation data made the signature Indeterminate.
- In Append mode a page keeps the /Parent of the file. The reader set it to
  the root of a flat page tree, so `PdfSignatureVerifier` could not see an
  update that pointed a page's /Parent at another node. A viewer may take
  what the page inherits (its boxes, its rotation, its resources) from that
  node. PDFium, the engine of Chrome's viewer, does: it showed a page of 240
  by 200 points as 60 by 60 points and upside down, and the signature stayed
  Valid, also under a "no changes" certification. Also in 7.10.0. The update
  is now a change to the page, alone and next to a change that the signature
  permits.
- The check of later changes has two known limits. `docs/support-policy.md`
  lists them, and tests hold them: a test fails when a case is added and when
  a case is closed.
  - A file that was built before signing so that one object has two roles can
    pass a later change to that object. Two cases are known: an array that is
    a page's /MediaBox and also its /Annots, and a bookmark that a form widget
    also lists as an appearance.
  - The check does not compare the values that FreePDF sets when it opens a
    file: a bookmark's /Parent, /Prev and /Last, and the /SigFlags of a form
    that is an object of its own.
- The refusal that a save throws when it would change a signed or locked field
  no longer has the undocumented `FreePDF.Protected` entry in its `Data`.
  Nothing read it.

## 7.10.0

- PAdES baseline signatures: `PdfSharpDefaultSigner` with
  `Format = PdfSignatureFormat.Pades` writes ETSI.CAdES.detached signatures
  with the signing-certificate-v2 attribute and no signing-time attribute
  (ETSI EN 319 142-1): PAdES B-B, and B-T with a time-stamp authority (B-T
  needs .NET 8 or later). PAdES refuses SHA-1 with `ArgumentException`. Below
  PDF 2.0 the catalog declares the ESIC extension that EN 319 142-1 asks for,
  keeping the declarations it has; a document certified for form filling
  still accepts the signature. A signer
  of your own reports its format through `IDigitalSignerFormat`, and a signer
  that wraps another must forward it. A signature field whose seed value
  requires a /SubFilter is checked against the signer's format.
- PAdES B-LT and B-LTA: `PdfDocumentSecurityStore.Add` writes certificates,
  OCSP responses and CRLs into the document security store (DSS, ISO 32000-2
  12.8.4.3) in an update in Append mode, without duplicates, and
  `PdfTimeStampSigner` adds a document time-stamp (ETSI.RFC3161, ISO 32000-2
  12.8.5; .NET 8 and later, SHA-256 or stronger). Both are permitted under
  every certification level: a document certified with "no changes" (P=1),
  which took no update before, now takes these two and nothing else, and such
  an update leaves the document information as it was.
- `PdfDocumentSecurityStore.AddValidationDataAsync` collects the validation
  data itself: the chains of the document's signatures, signature time-stamps
  and document time-stamps, and for each certificate below a root an OCSP
  response (RFC 6960) from the responder it names, or else its CRLs (RFC 5280),
  through an `HttpClient` you can supply. The default client reaches only
  public addresses unless `AllowPrivateNetworks` is set, answers are limited
  to `MaxResponseSize` (32 MiB), at most four addresses of a kind are asked
  per certificate, and a cancellation token stops it. Its report lists what it
  could not get. The core assembly now references System.Security.Cryptography.Pkcs,
  which every FreePDF package already depended on.
- Signature verification: `PdfSignatureVerifier.VerifyAsync` checks every
  signature and document time-stamp of a file: the byte range and the bytes it
  covers, the CMS signature or the time-stamp token, the signature time-stamp,
  the chain to trusted roots (yours or the system's; at the time-stamp when
  the certificate has expired since), revocation from OCSP responses and CRLs
  in the DSS or online, the first later change its certification or field
  locks forbid (with the same rules as saves in Append mode), and the PAdES
  level from B-B to B-LTA. Only time-stamps from trusted time-stamp
  authorities count, delegated OCSP responders must be signed by the CA, and a
  later update that replaces the catalog or, after an approval signature,
  changes more than form fields, signatures and validation data is reported.
  `AddValidationDataAsync`'s default client checks every redirect and the
  address it connects to, uses no proxy, and gives each request 30 seconds. Each result has a status (Valid, Invalid, Indeterminate) and its
  reasons. Time-stamps are checked on .NET 8 and later.
- `PdfSharpDefaultSigner.TimeStampClient` sends the RFC 3161 time-stamp
  request instead of an HTTP POST, for example to add authentication or to use
  a test authority (.NET 8 and later; on .NET Framework and .NET Standard,
  setting it throws `NotSupportedException`).
- Signature time-stamps: the authority is asked once per signature. It was
  asked twice, the first time only to size the signature's placeholder, which
  then had 10 bytes to spare for a reply of another size. The placeholder now
  reserves `TimeStampReserve` bytes (16384 by default) for the token, so a
  time-stamped signature takes about 30 KB more (set a smaller reserve for an
  authority whose tokens you know), and a larger token fails the save with an
  `InvalidOperationException` that names `TimeStampReserve`. The built-in HTTP
  request shares one client with a 30-second timeout. Every signature keeps 8
  bytes to spare instead of 4, as ECDSA signature values vary by up to 4.
- Saving a signed document to a path saves it in memory and then replaces the
  file through a temporary file next to it, as saves in Append mode do. A
  signature that failed (a time-stamp authority that refused or could not be
  reached) left a truncated file in place of an existing one.
- `PdfSharpDefaultSigner` refuses a null certificate with
  `ArgumentNullException`; it failed later with `NullReferenceException`.
- .NET 11: CI installs the candidate packages, the files that are published,
  in .NET 11 applications (Linux and Windows, including the GDI and WPF
  packages) and runs the regression tests on the .NET 11 runtime. .NET 11
  applications use the `net10.0` assets; the packages are unchanged. The
  support policy notes that .NET 8 and 9 reached the end of Microsoft's support
  on 2026-11-10.

## 7.9.0

- QR codes: `CodeQR` draws QR codes (model 2, versions 1 to 40, error
  correction levels L, M, Q and H) as one vector path. The smallest version
  that fits is chosen unless `Version` is set; digits and upper-case text use
  the compact numeric and alphanumeric modes; text that is not ASCII is UTF-8,
  marked with ECI 26 unless `Utf8Eci` is false; a lone surrogate is refused.
  `GetModules()` returns the module matrix for custom drawing.
- Code 128: `Code128` picks code sets A, B and C for the shortest code and
  supports GS1-128 through `Code128.Fnc1`, a private-use character (U+E0F1)
  that real text does not contain.
- EAN-13, EAN-8 and UPC-A: `Ean13`, `Ean8` and `UpcA` add or check the check
  digit and draw the digits under the bars with long guard bars. `CodeType` and
  `BarCode.FromType` know the new linear codes.
- MigraDoc renders barcodes. `Barcode` elements were silently left out of the
  PDF before; they now draw Interleaved 2 of 5, Code 39, Code 128 and the new
  `BarcodeType` values Ean13, Ean8, UpcA and QRCode, horizontally or rotated by
  `Orientation`, with text in the Normal style's font when `Text` is set. The
  code fills the shape inside its border, and the shape's size includes the
  quiet zones for every type (10 narrow bars on each side for Code 128,
  Code 39 and 2 of 5). `BearerBars`, `NarrowLineWidth` and `LineHeight` are not
  used. `Section`, `Cell`, `TextFrame` and `HeaderFooter` get `AddBarcode()`.
  Because barcodes are now drawn, a document whose barcode code is invalid for
  its type now makes rendering throw, and with `TaggedPdf` a barcode needs
  `AlternativeText` or `Decorative`, as images and charts do.
- The RTF renderer leaves barcodes out with a warning; it threw "Unsupported
  type in RendererFactory".
- Saving a document as DDL escapes quotes, backslashes and line breaks in a
  barcode's code; such codes were cut short or could not be read back.
- Data Matrix: `CodeDataMatrix` has a new ECC 200 encoder written from
  ISO/IEC 16022 and draws vector modules in every build. Before, the Core
  build drew nothing ("'XImage' must not be null"), C40, Text and X12 lost the
  last one or two characters when the text did not fill a triplet, and
  EDIFACT symbols could not be read. All sizes, square and rectangular, are
  supported; rows and columns 0 pick the smallest square that fits. Text is
  written in ASCII encodation (digit pairs; text that is not ASCII as UTF-8
  after ECI 26; FNC1 for GS1 DataMatrix) or Base256 where the encoding
  asks for it; C40, Text, X12 and EDIFACT requests are written in ASCII, so a
  symbol can need a larger size than before. `GetModules()` returns the matrix,
  and MigraDoc's `BarcodeType.DataMatrix` draws one. The inherited encoder,
  which appears to derive from the GPL-licensed iec16022 library, is removed.
- PNG images with 1-, 2- or 4-bit grayscale and 2-bit palettes load in the
  Core build; they threw "Unsupported bit depth". QR code generators often
  write 1-bit grayscale. Interlaced low-bit grayscale PNGs are still refused.
- Code 39 refuses an apostrophe, which has no bar pattern; it was accepted and
  drawing then failed with `IndexOutOfRangeException`.
- Text with characters beyond U+FFFF, such as emoji and mathematical letters,
  is extracted correctly: the ToUnicode map writes them as UTF-16 surrogate
  pairs instead of raw code points. Maps with more than 100 glyphs are split
  into sections of at most 100, as CMaps require. Colour emoji drawn with
  `XPdfFontOptions.ColoredGlyphs` still extract as their layer glyphs.
- MigraDoc: default tab stops reach the right edge of the text. They were
  dropped in the last part of each line as wide as the left margin, so a tab
  there broke the line.
- MigraDoc: a blank right after a tab no longer makes the tab break the line
  when the following text fits.
- Creating form fields: `PdfForm.AddTextField`, `AddCheckBox`,
  `AddRadioButtonGroup`, `AddComboBox`, `AddListBox` and `AddSignatureField`
  place a field on a page (rectangle in drawing coordinates, top left origin)
  with an appearance every viewer shows. `PdfFormFieldStyle` sets the font size,
  colors, border, alignment and tool tip. Text and choice fields use Helvetica
  from the form's default resources, so PDF/A documents refuse them, also
  opened files whose XMP claims PDF/A; check boxes, radio buttons and signature
  fields are drawn as vectors and work in PDF/A too. Fields are not tagged yet,
  so tagged (PDF/UA) documents refuse all of them. A refused call leaves the
  document unchanged. Created fields can be filled, flattened, merged and
  signed like fields read from a file.
- Certifying a document: `DigitalSignatureOptions.Certification` makes the
  signature a certification signature (DocMDP) that permits no changes, form
  filling, or form filling and comments. Only the first signature of a
  document can certify it. pyHanko validates such files and accepts filling
  text fields, check boxes and combo boxes after certification at levels 2 and
  3; its default policy rejects selecting a radio button (see the support
  policy).
- A signature field whose seed value names the signature type (/MDP) can now be
  signed: an approval signature where /P is 0, a certification at the named
  level where /P is 1 to 3. Other options are refused with an
  `ArgumentException` when the handler is made; such fields were refused before.
- `DigitalSignatureOptions.ContactInfo` is written into the signature; it was
  ignored.
- A signature into a locked field that also certifies keeps both signature
  references (DocMDP and FieldMDP); the lock's reference replaced the list.

## 7.8.0

- A justified paragraph with a tab, such as a list item, and soft hyphens no
  longer makes rendering run forever. Justified lines with a tab or a field
  are spaced correctly: words could overlap, jam together or run past the
  right margin, and a list symbol was counted on every line.
- An empty paragraph with a bottom border, or one that ends with a line break,
  no longer throws "'Rectangle' must not be null here" when its last line fits
  at the bottom of a page but its border does not; it ends on the next page.
- A table row whose `KeepWith` reaches past the last row keeps with the rows up
  to the end of the table; it threw `ArgumentOutOfRangeException`.
- A column, line or area chart whose code sets no Y axis property no longer
  throws "'Axis' must not be null here"; as bar charts already were, it is drawn
  without a value axis. A chart whose code sets no X axis property no longer
  draws its columns, bars or line at invalid (NaN) coordinates; it gets a
  default category axis.
- A table row taller than a page, which is cut off at the page bottom because
  rows cannot break across pages, now logs a warning through
  `MigraDocLogHost.PdfRenderingLogger`.
- PDF/A-1 files with text outside WinAnsi pass validation: each embedded CID
  font gets the CIDSet PDF/A-1 requires. veraPDF refused them (rule 6.3.5-3).
- Generated XMP escapes text, so a title such as "Profit & Loss" no longer makes
  the metadata unreadable, and drops characters XML does not allow.
- Generated XMP leaves out a date the document information lacks; an empty
  `xmp:ModifyDate` is no valid date.
- Saving with generated XMP no longer throws when an information entry is not
  text, such as a number or a reference to a missing object.
- `SetPdfA` on an opened file that has XMP of its own keeps that XMP but adds
  the PDF/A identification and the values of the document information to it;
  the file did not claim PDF/A at all. Annotations that are not hidden get the
  Print flag PDF/A requires, and PDF/A-1 pages lose their transparency group.
- A Modify save of an opened file whose XMP claims PDF/A keeps it conforming:
  the XMP is brought in line with the document information, which the save
  changes (modification date, producer, any edited title), annotations get the
  Print flag, and no page transparency group is added; such saves broke PDF/A-1
  conformance. Incremental updates leave metadata and pages alone.
- A stream whose `endstream` is more than 20 bytes from where `/Length` says it
  ends can be read: a correct length followed by padding, as IBM i invoice
  generators and Bluebeam write, or a length much too short. Such files did not
  open ("Cannot retrieve stream length"). A stream whose length is recovered no
  longer keeps the line break before `endstream`.
- When the cross-reference information cannot be read (a wrong `startxref`,
  offsets that point elsewhere, a missing table, a damaged cross-reference
  stream), the reader rebuilds it from the objects in the file, as viewers do,
  instead of refusing the file. The newest version of each object wins. Objects
  in object streams are recovered too, except in encrypted files. `Append` mode
  still refuses such files.
- In a file whose incremental update gives an object the number of an older
  revision's cross-reference stream, the newer object is read; the older stream
  replaced it, so a form could vanish and a `Modify` save dropped it.
- Importing a page whose `/Rotate`, media box or crop box is an indirect object,
  as pdf-lib writes it, works with `AddPage`, `InsertRange` and `AppendPages`;
  it threw `NullReferenceException` or "PdfRectangle is not implemented as an
  array".
- A file with `startxref` further than 1,030 bytes from its end is no longer
  read into memory as one string, which took about five times the file's size.
- A reference with an object number beyond seven digits reads as null, an
  object without `endobj` is read, and a `)` outside a string is skipped; each
  of these stopped the file opening.
- The LZW decoder no longer loses a byte when a code names the table entry being
  defined.
- A stream that returns fewer bytes per read than asked for is no longer taken
  for a file that isn't a PDF.
- Names in content streams are decoded like names in the file (UTF-8 first, then
  the current ANSI code page), so a Shift-JIS or GBK font name in the content
  matches its resource key.

## 7.7.0

- In `Append` mode, pages can be inserted, removed and moved, and merged with
  `AppendPages`, also when the page tree is nested; this threw
  `NotSupportedException`. The update changes the tree where it is: it writes
  only the page tree nodes between the root and the pages that come or go, and a
  node left without pages is taken out of the tree. A page moved within its node
  stays in it. A page moved under another node keeps its media box, crop box and
  rotation.
- `AppendPages` no longer adds an empty outline to the catalog when there are no
  bookmarks to merge, which in `Append` mode was a change to the catalog.
- A `/Rotate` that a page inherits as an indirect object, or as a real number, is
  read; such pages were read without their rotation.
- A page whose own media box or crop box is an indirect object, under a node with
  one, can be opened; reading it threw "PdfRectangle is not implemented as an
  array". A box or rotation that refers to a null object counts as missing, so
  the page inherits the node's.
- In `Append` mode, a new page no longer takes the crop box, rotation or
  resources of the page tree node it goes into, also when the root of a flat
  tree has them; it came out rotated or cropped, for example.
- In `Modify` mode, a new page no longer takes the media box, crop box, rotation
  or resources that the page tree's root of the opened file had. The root no
  longer keeps them, as every page already holds the values it inherits.
- A page taken out with `Remove` or `RemoveAt` can be inserted again; `Insert`
  threw "Object already in table".
- `PdfMetadata.SetMetadata(string)` accepts every XMP packet header the XMP
  specification allows: the begin attribute in single quotes, and holding the
  byte order mark U+FEFF, as XMP read from a file into a string has it. Both threw
  "Unknown metadata encoding tag", and a cut-off header threw
  `ArgumentOutOfRangeException` instead of `InvalidOperationException`.
- With `EncryptMetadata` false, a `Modify`-mode save that keeps the encryption
  (`PdfReaderOptions.DoNotResetEncryption`) marks the document's metadata with
  the Identity crypt filter, as a save that resets the encryption does. Files
  from writers that leave it unmarked kept it unmarked, and pyHanko and MuPDF
  then tried to decrypt the plain stream. Metadata that names another crypt
  filter stays encrypted with it, in this save and in `Append` mode.
- `PdfMetadata.SetMetadata` drops the filters of the old content and keeps only
  its crypt filter, which says whether the stream is encrypted. Setting metadata
  on compressed metadata, for example with `SetMetadata(ToString())`, wrote the
  plain XML under `/FlateDecode`, which no reader could decode.
- Encrypting a document again with `EncryptMetadata` true, when the opened file
  had it false, kept `/EncryptMetadata false` in the new encryption dictionary.
  Readers then computed another key, and nobody could open the file (V4), or the
  entry contradicted `/Perms` (V5).
- An `Append`-mode save of an RC4 file with encryption version 1 to 3 whose
  encryption dictionary nevertheless says `/EncryptMetadata false` threw "Crypt
  filters are not supported" when the document's metadata changed.

## 7.6.1

- A list box that allows several selected options, whose value is an array
  (ISO 32000-1 Table 231), made `SelectedValue`, `SelectedIndex` and
  `Flatten()` throw. All selected options are read now: `SelectedValue` and
  `SelectedIndex` report the first, and the drawn list box highlights each.
- Stream filters and parameters are decoded in every form ISO 32000-1 7.3.8
  allows: a null `/DecodeParms` entry means no parameters, a filter name or its
  parameters may be indirect objects, and a single filter may have its
  parameters in a one-element array (and the other way round). A `/Crypt` filter
  passes the data on, as it was decrypted when the file was read; decoding threw
  "Filter not implemented: Crypt", for example for FreePDF's own document
  metadata with `EncryptMetadata` false. When FreePDF marks a compressed stream
  with a crypt filter, `/DecodeParms` is now an array with one entry per filter;
  it was a lone dictionary next to two filters, which ISO 32000-1 Table 5 does
  not allow. Streams written that way by earlier versions still decode.
- A list box value held as an indirect string is read; it was ignored.
- With `EncryptMetadata` false, only the document's own metadata stream stays
  unencrypted, as ISO 32000-1 Table 20 specifies. FreePDF wrote every metadata
  stream that held XML unencrypted, which pyHanko could not read; reading still
  accepts unencrypted metadata anywhere. Saving a document without metadata no
  longer adds a `/Metadata` dictionary that holds only the crypt filter and no
  stream.

## 7.6.0

- `DigitalSignatureOptions.FieldName` signs an existing, empty signature field,
  such as a form's "sign here" field, instead of adding a new field. The
  signature becomes the field's value and is drawn in its widget at its size
  (`Rectangle` and `PageIndex` stay unset); the field keeps its name and flags,
  and the page and the form's field list stay as they are. A field lock
  (`/Lock`) is recorded in the signature as a FieldMDP reference, as Acrobat and
  pyHanko record it, so validators lock its fields from then on. Required seed
  values (`/SV`) are checked: a required reason must be given, or none where the
  field allows none (the signature then has no `/Reason`), and requirements
  FreePDF cannot meet or check throw `NotSupportedException`. Mistakes (no such
  field, not a signature field, already signed) throw when the handler is
  created. In `Append` mode, certification and lock rules apply as for any
  signature.

## 7.5.2

- Encrypted documents with `EncryptMetadata` false whose metadata streams are
  encrypted open and read correctly. ISO 32000-1 exempts only the document's
  own metadata, so pyHanko, for example, encrypts a page's metadata. FreePDF
  decides whether a metadata stream is unencrypted from its content: it
  decompressed the encrypted data of a compressed stream, which threw
  `InvalidDataException`, so the document did not open (199 of 200 such pyHanko
  files); and it took an uncompressed stream whose encrypted data starts with
  `<` (one in 256) for XML and did not decrypt it. A stream that does not decode
  now counts as encrypted, a compressed one also when it lacks the zlib header,
  blankness is judged on the stream's own bytes, and XML must go on with text
  after the `<`: the first 16 characters must be printable ASCII, tabs, line
  breaks or UTF-8. Unencrypted metadata that does not look like this, for
  example UTF-16 without a byte order mark, counts as encrypted, as UTF-16 with
  one already did.

## 7.5.1

- Empty streams and strings in an AES-encrypted document (AES-128 or AES-256)
  are encrypted like any other data: an initialization vector and a padding
  block, 32 bytes. They were written empty and unencrypted, which pyHanko could
  not read ("Invalid IV size (0)"), for example a form XObject or a signature
  appearance that draws nothing. This applies to new documents, `Modify` and
  `Append` mode; RC4 leaves empty data empty, and empty data written by other
  tools still reads as empty.
- With `EncryptMetadata` false, saving a metadata stream that holds only
  whitespace threw `IndexOutOfRangeException`; such a stream, like an empty one,
  is left unencrypted, as metadata that holds XML is.
- A stream whose `/Crypt` filter parameters leave out `/Type` or `/Name` uses
  the Identity crypt filter, as ISO 32000-1 specifies, when it is read or
  written; it threw `InvalidOperationException`.

## 7.5.0

- Saving a document opened with `Append` refuses changes that its signatures do
  not permit, with `InvalidOperationException` before anything is written:
  changes to signed signature fields and to fields locked by FieldMDP or a
  signature field's `/Lock` (the field, the fields above it, its widget and what
  they refer to, also removing or moving them), and what a certification
  signature's DocMDP permission or a `/Lock` with `/P` does not permit (P=1 no
  changes; P=2 filling in fields, signing and the document information; P=3 also
  annotations). Page content, pages, bookmarks and other catalog entries cannot
  change in a certified document. Without a certification, everything but
  signed and locked fields can change, as before. `Save(path)` in `Append` mode
  opens the file first, saves in memory and replaces the file through a
  temporary one, so a refused or failed save leaves the file as it was, also
  when it is the file the document was opened from.
- An `Append`-mode update no longer adds `/PageMode /UseOutlines` to the catalog
  of a document with bookmarks; it changed the catalog, which validators report.
- Encrypted documents can be opened with `Append` (with the owner password, or
  the user password and `AllowModifyWithoutOwnerPassword`, as in `Modify`). The
  update keeps the file's encryption: its objects are encrypted with the file's
  key, the trailer keeps `/Encrypt` and the first `/ID`, and a signature's
  `/Contents` stays unencrypted. Changing or removing the encryption (also its
  permissions, also in a trailer that holds the dictionary directly) is refused
  before the save starts, as is a changed save of a file with a PDF MAC
  (ISO/TS 32004). A file without `/ID` keeps none, and metadata written in the
  update of a file with `EncryptMetadata` false gets the Identity crypt filter.
- An update raises the catalog's `/Version` only when changes made after opening
  need it; an AES-256 file whose header says 1.7 got `/Version 2.0` on every
  update.

## 7.4.1

- Encrypted files with an incremental update whose trailer names the encryption
  dictionary again, as Acrobat and pyHanko write them (a signed encrypted PDF,
  for example), can be opened. `Import` and `Modify` failed with
  `InvalidOperationException` ("This dictionary cannot be used anymore", "TODO:
  REPORT A BUG" or "Indirect reference without value").
- Selecting an option of a combo box or a single-selection list box no longer
  adds the selected index (`/I`); ISO 32000-1 says it should not be used for such
  fields. Adding it changed the field's keys, and pyHanko judged a signature on
  the form invalid after a choice field was filled. `/I` is still written for
  multiple-selection lists, when options share an export value (the index then
  identifies the option, and `SelectedIndex` reads it), and when the field
  already has one.
- A new signature field's widget gets the annotation flags Print and Locked
  (`/F 132`). They were written as field flags (`/Ff 132`), so the signature's
  appearance was not printed.
- An `Append`-mode update no longer writes the values a page inherits from the
  page tree (`/Resources`, `/MediaBox`, `/CropBox`, `/Rotate`) into the pages it
  updates, for example when a signature or a comment is added. Opening a
  document copies these values onto its pages; writing them changed the page's
  keys, and pyHanko then judged the earlier signatures invalid ("Dict keys
  differ"). Values the application changes are still written. Saving 15 of
  2,950 corpus files with a change on the first page wrote such keys in 7.4.0.
- Drawing on a page whose inherited `/Resources` is a direct dictionary threw
  `NullReferenceException` in `Modify` and `Append` mode; the copy on the page
  now belongs to the document.
- Saving no longer adds a `/Dest` to bookmarks that lead to their page through
  a GoTo action (`/A`); ISO 32000-1 permits only one of the two. A bookmark keeps
  its action while its destination is as read from the file. Setting a new
  `DestinationPage`, view or position writes a `/Dest` and removes the action
  read from the file, whatever kind of action it was. An action the application
  puts into `/A` is kept and the bookmark gets no `/Dest`; a bookmark whose
  action the application removed gets a `/Dest` to its page.

## 7.4.0

- `PdfDocumentOpenMode.Append` opens a document so that saving it writes an
  incremental update: the original bytes unchanged, then only the new and
  changed objects, a cross-reference table or stream (as the file uses) and a
  trailer pointing back to the previous one. Signatures in the file stay valid,
  so a signed form can be filled in and a signed document signed again; the new
  signature covers the whole file. Object numbers, identifiers and the page tree
  are kept; a document with no changes is saved as it was. Encrypted documents
  and files whose cross-reference table names the wrong objects are refused, a
  password cannot be added, and pages cannot be inserted, removed or moved when
  the page tree is nested. PDFsharp 6.2.4 has no incremental saving.
- Opening a form no longer sets a new modification date (`/M`) on fields that
  are also widgets. The date was written on the next save although the field had
  not changed, and signature validators count it as an unexplained change.
- Pages of a document opened with `Append` get no transparency group (`/Group`)
  added when saved; other documents keep getting one, as before.

## 7.3.0

- Saved documents name FreePDF as the application that wrote them. The
  Producer is now `FreePDF 7.x.y+<commit>` and the default Creator
  `FreePDF 7.x.y+<commit> (https://github.com/io7/FreePDF)`; documents from the
  layout engine get the Creator `FreePDF Layout 7.x.y+<commit> (…)`. The XMP
  metadata, the file's closing comment, the verbose layout header and a
  signature's application name (`DigitalSignatureOptions.AppName`) follow. Up to
  7.2.0 they said `PDFsharp 7.2.0`, `empira MigraDoc 7.2.0` and
  `www.pdfsharp.com`, which reads like empira's AGPL PDFsharp 7. The
  `PdfSharpProductVersionInformation` and `MigraDocProductVersionInformation`
  constants (title, product, company, URL, copyright) changed with them; empira's
  copyright is kept.
- Saving a file another PDFsharp version wrote now records FreePDF as the
  Producer and keeps the old value, as for any other application:
  `FreePDF 7.x.y+<commit> (Original: PDFsharp 6.2.4 (www.pdfsharp.com))`. Before, a
  Producer starting with "PDFsharp" was left as it was.
- `PdfDocument.AppendPages(source[, startIndex, pageCount][, options])` merges
  and `PdfDocument.ExtractPages(startIndex, pageCount[, options])` splits, with
  form fields, bookmarks and links. Fields with a widget on a copied page join
  the document's form with their own default appearance and fonts (a name
  already in use is renamed `name_2` and reported in
  `PdfPageImportResult.RenamedFields`); links, button GoTo actions and bookmarks
  lead to the copied pages, with named destinations written out, and those that
  lead to pages left out are removed, while those that lead elsewhere are kept;
  `PdfPageImportOptions.BookmarkTitle` groups each source under one bookmark.
  Annotations no longer pull in hidden copies of other pages, fonts and images
  are shared between pages, annotations and repeated copies, and the pages keep
  their transparency group, tab order and user unit. Everything is copied before
  anything is attached, so a failure on a damaged source leaves the document as
  it was. `AddPage(page)` and `Pages.InsertRange` are unchanged: they drop the
  form and the bookmarks, as in 6.2.4.
- An annotation whose `/Subtype` is a number no longer stops the document from
  opening; it is read as an unknown annotation.
- A bookmark colour (`/C`) outside 0 to 1, which some producers write as 0 to
  255, is clamped instead of throwing `ArgumentException` when the outline is
  read, and colours are rounded so they read back as written.

## 7.2.0

- Text works without a font resolver in the portable packages. With no
  `GlobalFontSettings.FontResolver` set, FreePDF uses the TrueType fonts
  installed on Windows, Linux and macOS, after the Windows font table and the
  fallback font resolver. Missing common families get a substitute with the same
  widths (Liberation Sans, Serif and Mono for Arial, Times New Roman and Courier
  New; Carlito and Caladea for Calibri and Cambria), else a DejaVu or Noto font
  of the same kind, with a logged warning. Fonts whose licence forbids embedding
  are skipped, and the error says so. New: `GlobalFontSettings.AddFontDirectory`
  for fonts deployed with the application, and `GlobalFontSettings.UseSystemFonts`
  (set it to false for 6.2.4's behaviour). Before, MigraDoc stopped with "The
  font 'Courier New' cannot be resolved" on a machine without Microsoft's fonts.
- `GlobalFontSettings.ResetFontManagement()` now also forgets resolved typefaces
  and font families; before, a typeface resolved before the reset was still used
  after it, even with a different font resolver.
- `PdfDocument.Flatten()` flattens the form: every visible field is drawn into
  its page as it appears, placed on the widget's rectangle as ISO 32000-1
  12.5.5 describes, and the form and its widgets are removed; other annotations
  stay. Fields without an up-to-date appearance get one first, and a value that
  cannot be drawn stops the call before anything changes. PDFsharp 6.2.4's
  `Flatten()` only marked the top-level fields read-only, and FreePDF 7.0 threw
  `InvalidOperationException`, so 6.2.4 code that called it compiled and then
  failed at run time.
- Tagged PDF (`PdfDocumentRenderer.TaggedPdf`): a table that runs over several
  pages is one Table element, and the heading rows repeated on later pages are
  artifacts, so a screen reader meets the table and its headers once. Before,
  each page's part was a separate Table with its own header cells.

## 7.1.1

- Filled form fields whose font is a standard font without a `/Widths` array
  (the usual `/Helv`) now measure text with Adobe's metrics for the twelve Latin
  standard fonts instead of an estimated width, so centred, right-aligned,
  wrapped and auto-sized text is placed as a viewer would place it. Arial, Times
  New Roman and Courier New, with or without a subset prefix or style suffix,
  use the metrics of Helvetica, Times and Courier, with which they share widths.
  Adobe's notice ships in each package as `THIRD-PARTY/Adobe-Core14-AFM.txt`.

## 7.1.0

- Fill forms through the v7 form model: `PdfFormFields["address.city"]`,
  `TryGetField` and `Count`; `PdfFormTextField.Text`, `PdfFormCheckBoxField.Checked`,
  `PdfFormRadioButtonField.SelectedIndex`/`SelectedValue`/`Options` and
  `PdfFormChoiceField.SelectedIndex`/`SelectedValue`/`Options`/`ExportValues`;
  `PdfForm.NeedAppearances`. Filling draws the appearance of text and choice
  fields from the field's default appearance (font, size, colour, alignment) and
  the widget's border and background, and switches check boxes and radio buttons
  to the appearance states the form defines. Named kids now get the field type
  they inherit (a `city` under a text field `address` is a `PdfFormTextField`).
  The migration guide maps the 6.2.4 `PdfSharp.Pdf.AcroForms` calls (issue #9).
- Fixes from a third fuzzing campaign (46,516 inputs, 4 crashing): outline
  destinations with missing or non-numeric parameters, an unknown type, a page
  number or a non-page object no longer fail the document, and no longer turn
  the named object into a page; `/Fields` and `/Kids` entries that cannot be
  fields are dropped, and a field listed as its own kid no longer recurses
  without end; a number beyond the single-precision range is clamped to it
  (ISO 32000-1 Annex C) instead of failing the reader.
- Add a shared FreePDF package icon for NuGet and Visual Studio, with an SVG
  source, reproducible PNG generation and package-content checks. The README
  shows it, and `src/packages/social-preview.png` is the matching GitHub social
  preview card.
- Publish the GDI and WPF builds as packages for Windows desktop and .NET
  Framework apps: `io7.FreePDF.Gdi` and `io7.FreePDF.Layout.Gdi` replace
  `PDFsharp-GDI` and `PDFsharp-MigraDoc-GDI`; `io7.FreePDF.Wpf` and
  `io7.FreePDF.Layout.Wpf` replace `PDFsharp-WPF` and `PDFsharp-MigraDoc-WPF`.
  They target Windows .NET 8, 9, 10 and .NET Framework 4.6.2, keep upstream's
  assembly names, and are installed and run on Windows in CI.
- Import PNG images with 16 bits per sample (grayscale, gray with alpha, RGB,
  RGBA). The importer refused them with "Unsupported bit depth 16", although
  its decoder reads them; they are now embedded with 8 bits per component,
  which every PDF/A part allows. Photo editors and imaging tools write 16-bit
  PNGs when a project uses 16 bits per channel.
- Add `FacturXManager` for Factur-X / ZUGFeRD hybrid invoices.
  `SetInvoice(xml, profile)` embeds the Cross Industry Invoice as `factur-x.xml`
  (`xrechnung.xml` for XRechnung) with MIME type `text/xml` and the profile's
  `/AFRelationship` (Data for MINIMUM and BASIC WL, Alternative otherwise, or the
  caller's choice), lists it in the catalog `/AF`, makes the document PDF/A-3B
  if it has no PDF/A format yet, and adds the Factur-X extension schema and
  properties to the XMP metadata. It accepts only well-formed Cross Industry
  Invoice XML. The package release check validates a Factur-X file with veraPDF.
- Write tagged PDF for PDF/UA-1 from the layout engine:
  `PdfDocumentRenderer.TaggedPdf`. Paragraphs become P and outline levels 1 to 6
  H1 to H6; consecutive list paragraphs become one L of LI items with Lbl and
  LBody, and list levels 2 and 3 nest inside the item before them; tables become Table, TR, TH (with `/Scope`) and TD, each page's part
  repeating its header cells; images and charts become a Figure with alternative
  text; hyperlinks become Link elements that own their annotations; headers,
  footers, borders, shading and text-frame outlines are artifacts. The title
  comes from `Document.Info.Title` (required) and the language from
  `Document.Culture`. New `Shape.AlternativeText` and `Shape.Decorative`; an
  image or chart with neither stops tagged rendering. Tagged and untagged output
  look the same. The package release check validates a tagged multi-page
  invoice with veraPDF's PDF/UA-1 profile.
- `Document.Clone()` returns a document that is not bound to a renderer. The
  copy kept the original's binding, so rendering it failed with "The document
  is already bound to another renderer", whose advice is to clone.
- Tagged documents built with `UAManager` now get XMP metadata that declares
  PDF/UA-1 (`pdfuaid:part`), with the PDF/A extension schema for it when the
  document is also PDF/A, and saving a figure tagged through `StructureBuilder`
  no longer fails ("A direct object can only be added once to a container").
  New `StructureBuilder.SetScope`, `BeginLinkElement` and `AddLinkAnnotation`.
  A tagged Factur-X invoice declares its extension schemas in one list and
  passes PDF/UA-1 and PDF/A-3b.
- `EmbeddedFilesManager.GetEmbeddedFileInfo` now reports the file's
  `AFRelationship` (it always reported none) and its MIME type without the
  leading slash of the PDF name, as they were set.
- Fix the BMP importer's file-size check, which was inverted since the v7 import
  refactoring: it rejected bitmaps followed by extra bytes and accepted truncated
  ones. GDI+ and WPF images (`XImage.FromGdiPlusImage`, `XImage.FromBitmapSource`)
  in true-colour formats reach it with trailing buffer bytes, so drawing an
  ordinary `System.Drawing.Bitmap` threw "ReadTrueColorMemoryBitmap: unsupported
  format". Found by the new GDI package consumer; PDFsharp 6.2.4 parsed these
  bitmaps inline and was not affected.
- Restore PDFsharp 6.2.4 members that real applications still use, found by
  compiling 26 public 6.2.4 projects against FreePDF (`docs/research/consumer-survey`):
  `DictionaryElements.GetDateTime(string, DateTime)` returning UTC as 6.2.4 did,
  the parameterless `CString`, `CInteger` and `CReal` constructors, and
  `PdfDocument.SetPdfA()` (declares PDF/A-1b). The migration guide lists the
  remaining breaks and their fixes. The survey tool is `eng/research/Survey-Consumers.ps1`.
- Fix `PdfAFormats.PdfA_2u`, which described PDF/A-2b.
- Read encrypted files whose trailer holds the encryption dictionary directly
  rather than by reference, as MuPDF writes them. The reader ignored such a
  dictionary: it opened password-protected files without asking for the password,
  could not decrypt their content, and saving wrote the still-encrypted streams
  into an unencrypted file. These files now require the password and decrypt
  like any other. Found by the corpus round trip (`eng/research/CorpusCheck`).
- Open documents with annotations of a subtype FreePDF does not model (private,
  misspelled or missing subtypes). One such annotation made the whole document
  fail with "Invalid annotation subtype"; it is now read as `PdfUnknownAnnotation`
  and saved unchanged. Found by the corpus round trip, including files that pass
  PDF/UA-1.
- Open files whose header names a later PDF 2.x minor version (`%PDF-2.1` to
  `%PDF-2.9`, which PDF/A-4 allows); they are read and saved as PDF 2.0. A file
  without a readable version header now fails with `PdfReaderException` instead
  of `InvalidOperationException`.
- Open documents containing streams whose data is in an external file (`/F` in
  the stream dictionary). The reader threw `NotImplementedException: File streams
  are not yet implemented` for the whole document (upstream issue 389); such
  streams are now parsed by `/Length` and saved with their `/F` entry. FreePDF
  deliberately never loads the external file, so a PDF cannot make it read local
  files.
- Treat a trailer `/Info` entry that references a missing object as absent
  (ISO 32000 treats such references as null); opening threw
  `ArgumentNullException`. References to missing or misplaced objects now fail
  with `PdfReaderException` instead of `AggregateException` (upstream issue 73).
- Save pages whose `/Annots` array holds annotations directly rather than by
  reference. Opening converted them to typed annotations but left the retired
  dictionaries in the array, so saving failed with "This dictionary cannot be
  used anymore". `/Annots` entries that are not dictionaries (null, numbers,
  strings, missing objects) are dropped when the document opens; they stopped it
  from opening, and iterating `PdfPage.Annotations` threw on them.
- The verbose writer layout's statistics comment no longer has fields for the
  user and owner passwords; they read "(never written)". The security manager
  behind them is still a stub that printed "(TODO)", so no password has been
  written so far, but the comment is plain text in an encrypted file.
- `OpenTypeFontFace.GetOrCreateFrom` returns the cached face of a font source
  that already has one instead of failing a Debug assertion.
- Write the outline root when it has no items. The writer skipped its body but
  kept it in the cross-reference table, so the saved file could not be reopened
  ("Unexpected token 'xref'"). This hit every new document that read
  `document.Outlines` without adding an item, and every opened file with an empty
  `/Outlines` dictionary. Found by mutation fuzzing (`CorpusCheck fuzz`).
- Treat a dictionary entry whose value is `null`, or a reference to a missing
  object, as absent when a typed value is read (ISO 32000-1 7.3.9). A catalog
  `/Metadata` or `/Outlines` like that made opening or saving fail with a type
  mismatch; it now reads as absent and is created on demand.
- Refuse a document whose catalog has no page tree (`/Pages` absent, `null` or
  dangling) with `PdfReaderException`. Such a file opened as an empty document,
  and saving it dropped every page in the file.
- Read an outline only as far as its `/First` and `/Next` links lead to outline
  items. A link back to an earlier item made opening loop until memory ran out;
  a link to the catalog or a page converted that object into an outline item, so
  saving failed; a link to a number threw `InvalidCastException`. The outline now
  ends at such a link.
- Resolve references to missing objects as `null` at any depth (ISO 32000-1
  7.3.10). Inside a direct array or dictionary, such as a page's `/Annots`, they
  stayed references without a value, and reading them threw
  `InvalidOperationException`.
- Read a page without a `/MediaBox`, own or inherited, as US Letter
  (612 x 792 points) as Poppler and MuPDF do, and write that box on save.
  Opening threw `InvalidOperationException`.
- Recover the length of a stream whose indirect `/Length` is not an integer by
  searching for `endstream`, as for a missing `/Length`; the parser threw
  `InvalidCastException`.
- Damaged files now fail with `PdfReaderException` instead of
  other exception types from inside the reader: cross-reference streams whose
  `/Size`, `/W`, `/Index` or `/Prev` is missing, mistyped or larger than the
  data; object streams with an invalid `/N`, `/First` or header, or whose
  container is missing or not a stream; cross-reference and object streams that
  cannot be decoded (unknown filter, corrupt Flate data); a trailer `/Root` that
  refers to a missing object; a `stream` keyword inside an array or dictionary;
  a number with two decimal points; an AES-256 `/Perms` that is not 16 bytes.
  Before, these threw `InvalidOperationException`, `IndexOutOfRangeException`,
  `OverflowException`, `NullReferenceException`, `ArgumentNullException`,
  `NotImplementedException`, `InvalidDataException`, `CryptographicException` or
  `ContentReaderException`. A damaged object stream `/N` also no longer
  allocates its header before anything is read. All found by mutation fuzzing.
- Read cross-reference stream entries without a type field (`/W` starting with
  0) as in-use objects, as ISO 32000-1 Table 17 specifies; they were read as
  free.
- A typed read of a direct dictionary or array (for example
  `GetDictionary<PdfEmbeddedFiles>`) now converts it even after an untyped read
  of the same entry. The untyped read marked it as tried, and the typed read
  failed with a type mismatch; Debug builds hit this when saving a read document
  with embedded files.
- A typed read no longer converts an object that already has an unrelated type.
  In a damaged file where `/Outlines` or `/Info` names the catalog or a
  cross-reference stream, the conversion destroyed that object and opening or
  saving failed with "This dictionary cannot be used anymore"; the entry now
  reads as absent. An untyped read of an indirect number, name or string where
  metadata expects a dictionary returns it instead of throwing, so a `/Pages`
  that names one is reported as a missing page tree. The parser's error message
  no longer overflows for offsets far outside the file.
- Further damaged input from a second fuzzing campaign: a `/Pages` that names
  the catalog itself, or a `/Root` that is not a dictionary, is a reader error;
  an encryption dictionary whose values do not fit together (crypt filters on a
  revision without them, a wrong `/Length`) fails with `PdfReaderException`
  instead of `InvalidOperationException`; a `/MediaBox` that is not four numbers
  reads as US Letter like a missing one; an outline `/Count` or `/C` of the
  wrong type is ignored. `TryGetRectangle` no longer throws for an array that
  holds a non-number.

## 7.0.1

- Give FreePDF its own assembly identity. Sign with io7's strong-name key
  (public key token `77af05c50284aa70`) instead of empira's (`f94615aa0424f9eb`),
  and set the assembly company to io7 and the product to FreePDF. The 7.0.0
  assemblies carried empira's key, company and product names, so loaders and
  licence scanners could not tell them apart from empira's PDFsharp builds.
- Keep empira Software GmbH's copyright in every assembly and package, next to
  io7's. NuGet lists io7 as the only author.
- Rename the layout package from `io7.FreePDF.MigraDoc` to `io7.FreePDF.Layout`
  before the first NuGet release, so no package ID carries empira's product
  names. Assembly names and `MigraDoc` namespaces are unchanged.
- Add regression tests that pin the assembly identity. Run CI on pushes to
  `main`, the default branch that publication requires.
- No library behaviour or public API changes. Rebuild code compiled against
  7.0.0, and do not mix 7.0.0 and 7.0.1 assemblies. See the
  [release notes](docs/releases/7.0.1.md).

## 7.0.0

- Promote the reviewed RC2 implementation to the first stable FreePDF version.
  Preserve the MIT source ancestry, licence notices, PdfSharp/MigraDoc namespaces
  and the verified v7 Preview 1 public API.
- Ship portable PDF creation/editing and MigraDoc PDF/RTF layout as
  `io7.FreePDF` and `io7.FreePDF.MigraDoc` for .NET 8/9/10 and Standard 2.0.
- Add explicit, manual publication of verified CI packages through NuGet Trusted
  Publishing. No library implementation changes are included in the promotion.
- Document migration requirements, supported profiles and feature limits in the
  [release notes](docs/releases/7.0.0.md) and [support policy](docs/support-policy.md).

## 7.0.0-rc.2 — candidate, unpublished

- Correct partial-stream reads during CMS signing and reject unexpected EOF.
- Bound short-file trailer scans and report missing cross-reference markers as
  PDF-reader errors. Add a deterministic mutation corpus with process budgets.
- Preserve the MIT v7 package's legacy dictionary-extension generic contract.
- Replace the inherited MD5 helper with original RFC 1321 code after finding
  incomplete historical third-party licence evidence. Preserve PDF compatibility
  through published-vector, chunking, padding, reuse and independent PDF tests.
- Add four-target API gates, dependency inventories/advisory gates, migration
  guidance, support policy and a plain `7.0.0` package-install rehearsal.
- Exercise multipage invoices/RTF, merge/stamp, attachments, AES-128/256,
  PDF/A-1b/2b/3b and SHA-256/384/512 signatures through installed packages.
  Check outputs with qpdf, Poppler and veraPDF, including tampered signatures.
- Correct the original semantic fixture's missing form default appearance.
  Update the lab's private runtime to .NET 10.0.14.

## 7.0.0-rc.1 — candidate, unpublished

- Preserve each active compressed object selected by incremental cross-reference
  entries; reject object indices that disagree with their stream header (#302 category).
- Reuse typed shared content streams when another page accesses them, avoiding
  invalidation of a caller's existing content object (#369 category).
- Add semantic save/reopen checks for text, links, annotations, named destinations,
  form values and embedded-file bytes, plus three comparison-lab cases.
- Prepare `io7.FreePDF` and `io7.FreePDF.MigraDoc` packages with .NET 8/9/10 and
  .NET Standard 2.0 assets, retained notices, correct internal dependencies and
  package-only consumer checks. Preserve API namespaces and assembly names.
- Block inherited upstream package identities and use the publisher's verified
  direct GitHub asset for the external Windows renderer.

## 7.0.0-dev.1 — unreleased

- Adopt the complete verified MIT Preview 1 source and its v7 API changes,
  including attachment/XMP/PDF-A management and the refactored object model.
  Some typed form APIs are placeholders; imported features are not all certified.
- Retain FreePDF's zlib checksum, transparency/gradient and inline-image fixes.
- Independently tolerate string/integer dictionary keys, fall back from invalid
  UTF-8 PDF names to the current culture's ANSI code page, propagate PNG memory
  exhaustion, avoid signature-field name collisions, and publish the MigraDoc
  font cache atomically with mutation-aware invalidation.
- Fix disconnected Core path figures (#396), fully merged table rendering
  (#358), and truncated hexadecimal-string termination using original reproducers.
- Pin the cryptography dependency to patched 10.0.13 for the two October 2026
  PKCS denial-of-service advisories. Review remaining dependency graph before release.
- Generate FreePDF build versions without GitVersion, PowerShell, or automatic
  external-asset downloads during ordinary builds.
- Add a comparison lab with separate MIT reference/FreePDF generators, fixed
  fonts, pixel differences, structural checks and a read-only browser viewer.
  Include Windows installation scripts and Linux/Windows/Framework comparison CI.

The reviewed Preview 2 changelog enumerates licensing changes, not a separate
functional feature list. No AGPL implementation was imported or consulted.
See [provenance](PROVENANCE.md), [feature tracking](docs/upstream-feature-tracking.md)
and [validation](docs/7.0.0-validation.md). No NuGet release has been published.

## 6.2.5 — unreleased

- Set the development version to 6.2.5 and resolve GitVersion configuration from
  the current checkout so shared-object-store worktrees use the same policy.

- Correct initial transparent strokes and fills without changing public APIs.
  Adapted from the MIT PDFsharp 7.0.0 Preview 1 implementation, with solid-color
  restoration after a gradient retained for compatibility.
- Reject truncated inline-image headers instead of looping indefinitely in the
  content reader. Adapted from the MIT preview's EOF handling.
- Write complete zlib streams, including Adler-32 checksums and empty-input
  framing. This is an independent correction against RFC 1950.
- Add synthetic regressions, expanded platform CI, and an
  [upstream feature matrix](docs/upstream-feature-tracking.md).

This is development work, not a published package or a stable-release claim.

## Initial fork

Based on the MIT PDFsharp/MigraDoc 6.2.4 source, with original history and
notices preserved. See [PROVENANCE.md](PROVENANCE.md).
