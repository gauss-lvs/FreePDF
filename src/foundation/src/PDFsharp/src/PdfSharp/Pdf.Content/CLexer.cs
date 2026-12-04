// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using Microsoft.Extensions.Logging;
using PdfSharp.Internal;
using PdfSharp.Logging;
using PdfSharp.Pdf.Internal;
using System.Text;

// v7.0.0 REVIEW

namespace PdfSharp.Pdf.Content
{
    /// <summary>
    /// Lexical analyzer for PDF content streams. Adobe specifies no grammar, but it seems that it
    /// is a simple post-fix notation.
    /// </summary>
    public class CLexer
    {
        /// <summary>
        /// Initializes a new instance of the CLexer class.
        /// </summary>
        public CLexer(byte[] content)
        {
            _content = content;
            ContLength = _content.Length;
            _charIndex = 0;
        }

        /// <summary>
        /// Initializes a new instance of the Lexer class.
        /// </summary>
        public CLexer(MemoryStream content)
        {
            if (content.TryGetBuffer(out var buffer))
            {
                _content = buffer.Array ?? throw new InvalidOperationException("Array must not be null.");
                // Memory streams are 32-bit byte arrays.
                ContLength = (int)content.Length;
            }
            else
            {
                _content = content.ToArray();
                ContLength = _content.Length;
            }
            _charIndex = 0;
        }

        /// <summary>
        /// Text extraction mode: an operator is every regular character up to the next white-space or delimiter
        /// (ISO 32000-1 7.2.2), so unknown operators can be skipped. In every mode, a string byte stays one character
        /// (content strings are character codes, 9.4.3, also when they start with FE FF or FF FE), octal escapes take
        /// only the digits 0 to 7, a number that is not finite is a syntax error, ">>" in a literal string of an
        /// inline dictionary is string data, and inline images use the positions where BI, ID and EI started.
        /// </summary>
        internal bool Extracting { get; set; }

        /// <summary>
        /// Reads the next token and returns its type.
        /// </summary>
        public CSymbol ScanNextToken()
        {
        Again:
            ClearToken();
            char ch = MoveToNonWhiteSpace();
            switch (ch)
            {
                case '%':
                    // Eat comments, the parser doesn’t handle them.
                    //return symbol = ScanComment();
                    ScanComment();
                    goto Again;

                case '/':
                    return ScanName();

                case '+':
                case '-':
                    return ScanNumber();

                case '[':
                    ScanNextChar();
                    return Symbol = CSymbol.BeginArray;

                case ']':
                    ScanNextChar();
                    return Symbol = CSymbol.EndArray;

                case '(':
                    return ScanLiteralString();

                case '<':
                    if (_nextChar == '<')
                        return ScanDictionary();
                    return ScanHexadecimalString();

                case '.':
                    return ScanNumber();

                case '"':
                case '\'':
                    return ScanOperator();
            }
            if (Char.IsDigit(ch))
                return ScanNumber();

            if (Char.IsLetter(ch))
                return ScanOperator();

            if (ch == Chars.EOF)
                return Symbol = CSymbol.Eof;

            if (Extracting && IsRegular(ch))
                return ScanOperator();

            ContentReaderDiagnostics.HandleUnexpectedCharacter(ch);
            return Symbol = CSymbol.None;
        }

        /// <summary>
        /// Scans a comment line.
        /// Not used, comments are skipped by lexer.
        /// </summary>
        public CSymbol ScanComment()
        {
            Debug.Assert(_currChar == Chars.Percent);

            ClearToken();
            char ch;
            while ((ch = AppendAndScanNextChar()) != Chars.LF && ch != Chars.EOF) { }
            return Symbol = CSymbol.Comment;
        }

        /// <summary>
        /// Scans the dictionary of BI a CLiteral.
        /// </summary>
        public CSymbol ScanBeginImage()
        {
            // The positions where the operators started: a backward search for B, I and E stopped at a byte the lexer
            // had already looked ahead into, such as image data that starts with I.
            int biIndex = _tokenStart + 3;

            bool ascii85 = false;
            // The entries of the header, for the length of image data without a filter. An array is "[" and its first
            // name, enough for an Indexed color space.
            var header = new Dictionary<string, string>();
            string? key = null;
            string? arrayValue = null;
            int arrayDepth = 0;
            do
            {
                ScanNextToken();
                if (Symbol == CSymbol.Eof)
                    ContentReaderDiagnostics.ThrowContentReaderException("Unexpected end of inline-image header; ID expected.");

                if (!ascii85 && Symbol == CSymbol.Name && Token is "/ASCII85Decode" or "/A85")
                    ascii85 = true;

                if (Symbol == CSymbol.BeginArray)
                {
                    if (arrayDepth++ == 0)
                        arrayValue = "[";
                }
                else if (Symbol == CSymbol.EndArray)
                {
                    if (arrayDepth > 0 && --arrayDepth == 0 && key != null)
                    {
                        header[key] = arrayValue!;
                        key = null;
                    }
                }
                else if (arrayDepth > 0)
                {
                    if (arrayValue == "[" && Symbol == CSymbol.Name)
                        arrayValue += Token;
                }
                else if (key == null)
                {
                    if (Symbol == CSymbol.Name)
                        key = Token;
                }
                else
                {
                    header[key] = Token;
                    key = null;
                }
            } while (Symbol != CSymbol.Operator || Token != "ID");
            _inlineImageDataLength = InlineImageDataLength(header);

            Debug.Assert(Token == "ID");
            _charIndex = _tokenStart;
            int idIndex = Math.Max(_charIndex - 1, biIndex);
            SetPosition(_charIndex);

            var biBytes = _content[biIndex..idIndex];
            var bi = PdfEncoders.RawEncoding.GetString(biBytes);

            ClearToken();
            _token.Append(bi);

            return CSymbol.Operator;
        }

        /// <summary>
        /// The number of bytes of inline image data without a filter (ISO 32000-1 8.9.7 and 8.9.5.2): each row
        /// starts on a byte. Null with a filter, or when the header does not give the size, components and bits in a
        /// way this reads (a color space from the resources, say).
        /// </summary>
        static int? InlineImageDataLength(Dictionary<string, string> header)
        {
            if (Entry("/F", "/Filter") != null)
                return null;
            if (!TryCount(Entry("/W", "/Width"), out int width) || !TryCount(Entry("/H", "/Height"), out int height))
                return null;

            int components;
            int bits;
            if (Entry("/IM", "/ImageMask") == "true")
            {
                components = 1;
                bits = 1;
            }
            else
            {
                if (!TryCount(Entry("/BPC", "/BitsPerComponent"), out bits) || bits is not (1 or 2 or 4 or 8 or 16))
                    return null;
                components = Entry("/CS", "/ColorSpace") switch
                {
                    "/G" or "/DeviceGray" or "[/I" or "[/Indexed" => 1,
                    "/RGB" or "/DeviceRGB" => 3,
                    "/CMYK" or "/DeviceCMYK" => 4,
                    _ => 0
                };
                if (components == 0)
                    return null;
            }

            long length = ((long)width * components * bits + 7) / 8 * height;
            return length <= int.MaxValue ? (int)length : null;

            string? Entry(string abbreviation, string name)
                => header.TryGetValue(abbreviation, out var value) || header.TryGetValue(name, out value) ? value : null;

            static bool TryCount(string? text, out int count)
                => Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count) && count > 0;
        }

        int? _inlineImageDataLength;

        // White-space at the index, then more white-space, EI, and white-space, as the search below needs.
        bool EndsWithEI(long index)
        {
            if (index >= ContLength || !IsWhiteSpace((char)_content[index]))
                return false;
            while (index < ContLength && IsWhiteSpace((char)_content[index]))
                index++;
            return index + 2 < ContLength && _content[index] == 'E' && _content[index + 1] == 'I'
                   && IsWhiteSpace((char)_content[index + 2]);
        }

        /// <summary>
        /// Scans the data of ID a CLiteral.
        /// </summary>
        public CSymbol ScanImageData()
        {
            int idIndex = _tokenStart + 3;

            // Data without a filter may hold '<ws>EI<ws>' itself. When white-space and EI follow the data where its
            // length says it ends, the search starts there; otherwise at the start of the data.
            if (_inlineImageDataLength is { } length && EndsWithEI(idIndex + (long)length))
                SetPosition(idIndex + length);
            _inlineImageDataLength = null;

            // Look for '<ws>EI<ws>', as 'EI' may be part of the binary image data here too.
            int eiIndex = -1;
            while (_currChar != Chars.EOF)
            {
                if (IsWhiteSpace(_currChar))
                {
                    if (ScanNextChar() == 'E')
                    {
                        eiIndex = CurrentIndex;
                        if (ScanNextChar() == 'I')
                            if (IsWhiteSpace(ScanNextChar()))
                                break;
                    }
                }
                else
                    ScanNextChar();
            }
            if (_currChar == Chars.EOF)
                ContentReaderDiagnostics.HandleUnexpectedCharacter(_currChar);

            _charIndex = eiIndex;
            int endIndex = Math.Max(_charIndex - 1, idIndex);
            SetPosition(_charIndex);

            var idBytes = _content[idIndex..endIndex];
            var id = PdfEncoders.RawEncoding.GetString(idBytes);

            ClearToken();
            _token.Append(id);

            return CSymbol.Operator;
        }

        /// <summary>
        /// Scans a name.
        /// </summary>
        public CSymbol ScanName()
        {
            Debug.Assert(_currChar == Chars.Slash);

            ClearToken();
            while (true)
            {
                var ch = AppendAndScanNextChar();
                if (IsWhiteSpace(ch) || IsDelimiter(ch) || ch == Chars.EOF)
                    break;

                if (ch == '#')
                {
                    ScanNextChar();

                    var newChar = (_currChar switch
                    {
                        >= '0' and <= '9' => _currChar - '0',
                        >= 'A' and <= 'F' => _currChar - ('A' - 10),  // Not optimized in IL without parenthesis.
                        >= 'a' and <= 'f' => _currChar - ('a' - 10),
                        _ => LogError(_currChar)
                    } << 4) + _nextChar switch
                    {
                        >= '0' and <= '9' => _nextChar - '0',
                        >= 'A' and <= 'F' => _nextChar - ('A' - 10),
                        >= 'a' and <= 'f' => _nextChar - ('a' - 10),
                        _ => LogError(_nextChar)
                    };
                    ScanNextChar();
                    _currChar = (char)newChar;

                    static char LogError(char ch)
                    {
                        PdfSharpLogHost.Logger.LogError("Illegal character '{char}' in hex string.", ch);
                        return '\0';
                    }
                }
            }

            // Bytes above 127 are decoded like names in the file (UTF-8 first, then the current ANSI code page),
            // so a content name such as a Shift-JIS font name matches its resource key.
            var name = Token;
            for (int idx = 0; idx < name.Length; idx++)
            {
                if (name[idx] > 0x7F)
                {
                    var bytes = new byte[name.Length];
                    for (int idx2 = 0; idx2 < name.Length; idx2++)
                        bytes[idx2] = (byte)name[idx2];

                    var decodedName = Name.DecodeBytes(bytes);
                    _token.Clear();
                    _token.Append(decodedName);
                    break;
                }
            }
            return Symbol = CSymbol.Name;
        }

        /// <summary>
        /// Scans the dictionary.
        /// </summary>
        protected CSymbol ScanDictionary()
        {
            // TODO_OLD Do an actual recursive parse instead of this simple scan.

            ClearToken();
            _token.Append(_currChar);      // '<'
            _token.Append(ScanNextChar()); // '<'

            bool inString = false, inHexString = false;
            int nestedDict = 0, nestedStringParen = 0;
            while (true)
            {
                char ch;
                _token.Append(ch = ScanNextChar());
                if (inString)
                {
                    // Inside a literal string only parentheses and escapes count, not << or >> (ISO 32000-1 7.3.4.2).
                    if (ch == '\\')
                        _token.Append(ScanNextChar());
                    else if (ch == '(')
                        ++nestedStringParen;
                    else if (ch == ')' && nestedStringParen > 0)
                        --nestedStringParen;
                    else if (ch == ')')
                        inString = false;
                    else if (ch == Chars.EOF)
                        ContentReaderDiagnostics.HandleUnexpectedCharacter(ch);
                    continue;
                }
                if (ch == '<')
                {
                    if (_nextChar == '<')
                    {
                        _token.Append(ScanNextChar());
                        ++nestedDict;
                    }
                    else
                        inHexString = true;
                }
                else if (!inHexString && ch == '(')
                {
                    inString = true;
                    nestedStringParen = 0;
                }
                else if (ch == '>')
                {
                    if (inHexString)
                        inHexString = false;
                    else if (_nextChar == '>')
                    {
                        _token.Append(ScanNextChar());
                        if (nestedDict > 0)
                            --nestedDict;
                        else
                        {
                            ScanNextChar();
                            return Symbol = CSymbol.Dictionary;
                        }
                    }
                }
                else if (ch == Chars.EOF)
                    ContentReaderDiagnostics.HandleUnexpectedCharacter(ch);
            }
        }

        /// <summary>
        /// Scans an integer or real number.
        /// </summary>
        public CSymbol ScanNumber()
        {
            // Note that this is a copy of Lexer.ScanNumber with minimal changes. Keep both versions in sync as far as possible.

            // Parsing Strategy:
            // Most real life numbers in PDF files have less than 19 digits. So we try to parse all digits as 64-bit integers
            // in the first place. All leading zeros are skipped and not counted.
            // If we found a decimal point we later divide the result by the appropriate power of 10 and covert is to Double.
            // For edge cases, which are numbers with 19 digits, the token is parsed again with 'Int64.TryParse()' and
            // if this fails with 'Double.TryParse'.
            // If 'testForObjectReference' is 'true' and the value has up to 7 digits, no decimal point and no sign,
            // we look ahead whether it is an object reference having the form '{object-number} {generation-number} R'.

            const int maxDigitsForLong = 18;             // Up to 18 digits values can safely fit into 64-bit integer.
            const int maxDecimalDigits = 10;             // Maximum number of decimal digits we process.
            var value = 0L;                              // The 64-bit value we have parsed.
            var canBeLeadingZero = true;                 // True if a '0' is a leading zero and gets skipped.
            var leadingZeros = 0;                        // The number of scanned leading zeros. Used for optional warning.
            var totalDigits = 0;                         // The total number of digits scanned. E.g. is 7 for '123.4567'.
            var decimalDigits = 0;                       // The total number of decimal digits scanned. E.g. is 4 for '123.4567'.
            //var allDecimalDigitsAreZero = true;        // Not used anymore, because '123.000' is always treated as double, never as integer.
            var period = false;                          // The decimal point '.' was scanned.
            var negative = false;                        // The value is negative and the scanned value is negated.

            var ch = _currChar;
            Debug.Assert(ch is '+' or '-' or '.' or (>= '0' and <= '9'));

            ClearToken();
            if (ch is '+' or '-')
            {
                if (ch == '-')
                    negative = true;
                _token.Append(ch);
                ch = ScanNextChar();

                // Never saw this in any PDF file.
                if (ch is not ('.' or >= '0' and <= '9'))
                {
                    PdfSharpLogHost.Logger.LogError("+/- not followed by a number or decimal point.");
                }
            }

            // Scan the number.
            while (true)
            {
                if (ch is >= '0' and <= '9')
                {
                    _token.Append(ch);

                    if (canBeLeadingZero)
                    {
                        if (ch == '0')
                        {
                            leadingZeros++;
                        }
                        else
                        {
                            canBeLeadingZero = false;
                            ++totalDigits;
                        }
                    }
                    else
                    {
                        ++totalDigits;
                    }

                    if (decimalDigits < maxDecimalDigits)
                    {
                        // Calculate the value if it still fits into long.
                        // Lexer only: The value gets later parsed again by .NET if the total number of digits exceeds 18 digits.
                        if (totalDigits <= maxDigitsForLong)
                            value = 10 * value + ch - '0';
                    }

                    if (period)
                    {
                        ++decimalDigits;
                        // A number with a decimal point is always considered as Symbol.Real,
                        // even if it fits in Symbol.Integer or Symbol.LongInteger.
                        // KEEP for documental purposes.
                        //// E.g. '123.0000' is real, but fits in an integer.
                        //if (ch is not '0')
                        //    allDecimalDigitsAreZero = false;
                    }
                }
                else if (ch == '.')
                {
                    _token.Append(ch);

                    // More than one period?
                    if (period)
                        ContentReaderDiagnostics.ThrowContentReaderException("More than one decimal point in number.");

                    period = true;
                    canBeLeadingZero = false;
                }
                else
                    break;
                ch = ScanNextChar();
            }

            if (leadingZeros > 1)
#pragma warning disable CA2254 // This is a rare case. Therefor we use string interpolation.
                PdfSharpLogHost.PdfReadingLogger.LogWarning($"Token '{_token}' has more than one leading zero.");
#pragma warning restore CA2254

            // CLexer does not support LongInteger.
            if (totalDigits > maxDigitsForLong || decimalDigits > maxDecimalDigits)
            {
                //// Case: It is not guarantied that the number fits in a 64-bit integer.
                //// It is not integer if there is a period.
                //if (period is false && totalDigits == maxDigitsForLong + 1)
                //{
                //    // Case: We have exactly 19 digits and no decimal point, which might fit in a 64-bit integer,
                //    // depending on the value.
                //    // If the 19-digit numbers is
                //    // in the range [1,000,000,000,000,000,000 .. 9,223,372,036,854,775,807]
                //    // or 
                //    // in the range [-9,223,372,036,854,775,808 .. -1,000,000,000,000,000,000]
                //    // it is a 64-bit integer. Otherwise, it is not.
                //    // Because this is a super rare case we make life easy and parse the scanned token again by .NET.
                //    if (Int64.TryParse(_token.ToString(), out var result))
                //    {
                //        _tokenAsLong = result;
                //        _tokenAsReal = result;
                //        return Symbol = Symbol.LongInteger;
                //    }
                //}

                // Case: The number is too big for long or has too many decimal digits for our own code,
                // so we provide it as real only.
                // Number will be parsed by .NET.
                // .NET Framework throws OverflowException here and .NET returns infinity.
                if (!Double.TryParse(_token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out _tokenAsReal)
                    || Double.IsInfinity(_tokenAsReal))
                    ContentReaderDiagnostics.ThrowContentReaderException("Number out of range.");
                return Symbol = CSymbol.Real;
            }

            // Case: The number is in range [0 .. 999,999,999,999,999,999] and fits into a 64-bit integer.
            if (negative)
                value = -value;  // Flipping 64-bit integer sign is safe here.

            if (period)
            {
                // Case: A number with a period is always considered to be real value.
                if (decimalDigits > 0)
                {
                    _tokenAsReal = value / PowersOf10[decimalDigits];
                    // KEEP for documental purposes.
                    //// It is not integer if there is a period.
                    //if (allDecimalDigitsAreZero)
                    //    _tokenAsLong = (long)_tokenAsReal;
                }
                else
                {
                    _tokenAsReal = value;
                    // KEEP for documental purposes.
                    //// It is not integer if there is a period.
                    // _tokenAsLong = value;
                }
                return Symbol = CSymbol.Real;
            }
            _tokenAsLong = value;
            _tokenAsReal = Convert.ToDouble(value);

            Debug.Assert(Int64.Parse(_token.ToString(), CultureInfo.InvariantCulture) == value);

            if (value is >= Int32.MinValue and <= Int32.MaxValue)
                return Symbol = CSymbol.Integer;

            return Symbol = CSymbol.Real; // CLexer returns "Real" because there is no "LongInteger".
        }

        static readonly double[] PowersOf10 = [1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000, 10_000_000_000];

        /// <summary>
        /// Scans an operator.
        /// </summary>
        public CSymbol ScanOperator()
        {
            ClearToken();
            _tokenStart = CurrentIndex;
            char ch = _currChar;
            // Scan token.
            while (Extracting ? IsRegular(ch) : IsOperatorChar(ch))
                ch = AppendAndScanNextChar();
#if DEBUG
            if (_token.ToString() == "BI")
                _ = typeof(int);
#endif
            return Symbol = CSymbol.Operator;
        }

        /// <summary>
        /// Scans a literal string.
        /// </summary>
        public CSymbol ScanLiteralString()
        {
            Debug.Assert(_currChar == Chars.ParenLeft);

            ClearToken();
            int parenLevel = 0;
            char ch = ScanNextChar();
            // 8-bit characters.
            while (true)
            {
            SkipChar:
                switch (ch)
                {
                    case Chars.EOF:
                        // The content ends inside the string: what was read is the string. Reading on appended EOF
                        // characters without end.
                        return Symbol = CSymbol.String;

                    case '(':
                        parenLevel++;
                        break;

                    case ')':
                        if (parenLevel == 0)
                        {
                            ScanNextChar();
                            return Symbol = CSymbol.String;
                        }
                        parenLevel--;
                        break;

                    case '\\':
                        {
                            ch = ScanNextChar();
                            switch (ch)
                            {
                                case 'n':
                                    ch = Chars.LF;
                                    break;

                                case 'r':
                                    ch = Chars.CR;
                                    break;

                                case 't':
                                    ch = Chars.HT;
                                    break;

                                case 'b':
                                    ch = Chars.BS;
                                    break;

                                case 'f':
                                    ch = Chars.FF;
                                    break;

                                case '(':
                                    ch = Chars.ParenLeft;
                                    break;

                                case ')':
                                    ch = Chars.ParenRight;
                                    break;

                                case '\\':
                                    ch = Chars.BackSlash;
                                    break;

                                case Chars.LF:
                                    ch = ScanNextChar();
                                    goto SkipChar;

                                default:
                                    // Sync with ScanStringLiteral.
                                    if (IsOctal(ch))
                                    {
                                        // Octal character code.
                                        int n = ch - '0';
                                        if (IsOctal(_nextChar))
                                        {
                                            n = n * 8 + ScanNextChar() - '0';
                                            if (IsOctal(_nextChar))
                                                n = n * 8 + ScanNextChar() - '0';
                                        }
                                        ch = (char)n;
                                    }
                                    // Otherwise the backslash is ignored (ISO 32000-1 7.3.4.2).
                                    break;
                            }
                            break;
                        }

                        //case '#':
                        //    ContentReaderDiagnostics.HandleUnexpectedCharacter('#');
                        //    break;

                        //default:
                        //    // Every other char is appended to the token.
                        //    break;
                }
                _token.Append(ch);
                //token.Append(Encoding.GetEncoding(1252).GetString(new byte[] { (byte)ch }));
                ch = ScanNextChar();
            }
        }

        /// <summary>
        /// Scans a hexadecimal string.
        /// </summary>
        public CSymbol ScanHexadecimalString()
        {
            Debug.Assert(_currChar == Chars.Less);
            ClearToken();
            ScanNextChar();
            while (true)
            {
                MoveToNonWhiteSpace();
                if (_currChar == Chars.EOF)
                    ContentReaderDiagnostics.ThrowContentReaderException("Unexpected end of hexadecimal string; > expected.");
                if (_currChar == '>')
                {
                    ScanNextChar();
                    break;
                }
                var hex = _currChar switch
                {
                    >= '0' and <= '9' => _currChar - '0',
                    >= 'A' and <= 'F' => _currChar - ('A' - 10),  // Not optimized in IL without parenthesis.
                    >= 'a' and <= 'f' => _currChar - ('a' - 10),
                    _ => LogError(_currChar)
                };

                ScanNextChar();
                MoveToNonWhiteSpace();
                if (_currChar == Chars.EOF)
                    ContentReaderDiagnostics.ThrowContentReaderException("Unexpected end of hexadecimal string; > expected.");
                if (_currChar == '>')
                {
                    // Second char is optional in PDF spec.
                    _token.Append((char)(hex << 4));
                    ScanNextChar();
                    break;
                }

                hex = (hex << 4) + _currChar switch
                {
                    >= '0' and <= '9' => _currChar - '0',
                    >= 'A' and <= 'F' => _currChar - ('A' - 10),
                    >= 'a' and <= 'f' => _currChar - ('a' - 10),
                    _ => LogError(_currChar)
                };
                _token.Append((char)hex);
                ScanNextChar();
            }
            return Symbol = CSymbol.HexString;

            static char LogError(char ch)
            {
                PdfSharpLogHost.Logger.LogError("Illegal character '{char}' in hex string.", ch);
                return '\0';
            }
        }

        /// <summary>
        /// Move current position one byte further in PDF stream and
        /// return it as a character with high byte always zero.
        /// </summary>
        char ScanNextChar()
        {
            if (_charIndex >= ContLength)
            {
                _currChar = _nextChar; // The last character we are now dealing with.
                _nextChar = Chars.EOF; // Next character is EOF.
            }
            else
            {
                _currChar = _nextChar;
                _nextChar = (char)_content[_charIndex++];
                if (_currChar == Chars.CR)
                {
                    if (_nextChar == Chars.LF)
                    {
                        // Treat CR LF as LF.
                        _currChar = _nextChar;
                        if (ContLength <= _charIndex)
                            _nextChar = Chars.EOF;
                        else
                            _nextChar = (char)_content[_charIndex++];
                    }
                    else
                    {
                        // Treat single CR as LF.
                        _currChar = Chars.LF;
                    }
                }
            }
            return _currChar;
        }

        void SetPosition(int charIndex)
        {
            _charIndex = charIndex;
            _currChar = (char)_content[_charIndex++];
            _nextChar = (char)_content[_charIndex++];
        }

        /// <summary>
        /// Resets the current token to the empty string.
        /// </summary>
        void ClearToken()
        {
            _token.Length = 0;
            _tokenAsLong = 0;
            _tokenAsReal = 0;
        }

        /// <summary>
        /// Appends current character to the token and
        /// reads next byte as a character.
        /// </summary>
        /*internal*/
        char AppendAndScanNextChar()
        {
            _token.Append(_currChar);
            return ScanNextChar();
        }

        /// <summary>
        /// If the current character is not a white-space, the function immediately returns it.
        /// Otherwise, the PDF cursor is moved forward to the first non-white-space or EOF.
        /// White-spaces are NUL, HT, LF, FF, CR, and SP.
        /// </summary>
        public char MoveToNonWhiteSpace()
        {
            while (_currChar != Chars.EOF)
            {
                switch (_currChar)
                {
                    case Chars.NUL:
                    case Chars.HT:
                    case Chars.LF:
                    case Chars.FF:
                    case Chars.CR:
                    case Chars.SP:
                        ScanNextChar();
                        break;

                    default:
                        return _currChar;
                }
            }
            return _currChar;
        }

        /// <summary>
        /// Gets or sets the current symbol.
        /// </summary>
        public CSymbol Symbol { get; set; } = CSymbol.None;

        /// <summary>
        /// Gets the current token.
        /// </summary>
        public string Token => _token.ToString();

        /// <summary>
        /// Interprets current token as integer literal.
        /// </summary>
        internal int TokenToInteger
        {
            get
            {
                Debug.Assert(_tokenAsLong == Int32.Parse(_token.ToString(), CultureInfo.InvariantCulture));
                return (int)_tokenAsLong;
            }
        }

        /// <summary>
        /// Interpret current token as real or integer literal.
        /// </summary>
        internal double TokenToReal
        {
            get
            {
                // ReSharper disable once CompareOfFloatsByEqualityOperator
                Debug.Assert(_tokenAsReal == double.Parse(_token.ToString(), CultureInfo.InvariantCulture));
                return _tokenAsReal;
            }
        }

        /// <summary>
        /// Indicates whether the specified character is a content stream white-space character.
        /// </summary>
        internal static bool IsWhiteSpace(char ch)
        {
            return ch switch
            {
                Chars.NUL => true,  // 0 Null
                Chars.HT => true,   // 9 Tab
                Chars.LF => true,   // 10 Line feed
                Chars.FF => true,   // 12 Form feed
                Chars.CR => true,   // 13 Carriage return
                Chars.SP => true,   // 32 Space
                _ => false
            };
        }

        /// <summary>
        /// Indicates whether the specified character is a content operator character.
        /// </summary>
        internal static bool IsOperatorChar(char ch)
        {
            if (Char.IsLetter(ch))
                return true;
            return ch switch
            {
                Chars.Asterisk => true,     // *
                Chars.QuoteSingle => true,  // '
                Chars.QuoteDouble => true,  // "
                _ => false
            };
        }

        // The content index of _currChar: _nextChar is the byte before _charIndex, unless the content has ended.
        int CurrentIndex => _nextChar == Chars.EOF ? _charIndex - 1 : _charIndex - 2;

        // Where the last operator started (ScanOperator).
        int _tokenStart;

        static bool IsOctal(char ch) => ch is >= '0' and <= '7';

        // ISO 32000-1 7.2.2: neither white-space nor a delimiter; { and } are delimiters too.
        static bool IsRegular(char ch) => ch != Chars.EOF && !IsWhiteSpace(ch) && !IsDelimiter(ch) && ch != '{' && ch != '}';

        /// <summary>
        /// Indicates whether the specified character is a PDF delimiter character.
        /// </summary>
        internal static bool IsDelimiter(char ch)
        {
            return ch switch
            {
                '(' => true,
                ')' => true,
                '<' => true,
                '>' => true,
                '[' => true,
                ']' => true,
                '/' => true,
                '%' => true,
                _ => false
            };
        }

        /// <summary>
        /// Gets the length of the content.
        /// </summary>
        public int ContLength { get; }

        /// <summary>
        /// Gets or sets the position in the content.
        /// </summary>
        public int Position
        {
            get => _charIndex;
            set
            {
                Debug.Assert(value >= 0);
                _charIndex = value;
                _currChar = _charIndex < ContLength ? (char)_content[_charIndex] : Chars.EOF;
                _nextChar = _charIndex + 1 < ContLength ? (char)_content[_charIndex + 1] : Chars.EOF;
            }
        }

        readonly byte[] _content;
        int _charIndex;
        char _currChar;
        char _nextChar;

        readonly StringBuilder _token = new();
        long _tokenAsLong;
        double _tokenAsReal;
    }
}
