// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Internal;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content.Objects;

// v7.0.0  REVIEW

namespace PdfSharp.Pdf.Content
{
    /// <summary>
    /// Provides the functionality to parse PDF content streams.
    /// </summary>
    /*public*/
    sealed class CParser
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="CParser"/> class.
        /// </summary>
        /// <param name="page">The page.</param>
        public CParser(PdfPage page)
        {
            _page = page;
            // Read without changing the page or adding to the document (FreePDF).
            _lexer = new CLexer(page.JoinedContent());
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="CParser"/> class.
        /// </summary>
        /// <param name="content">The content bytes.</param>
        public CParser(byte[] content)
        {
            _lexer = new CLexer(content);
        }

        /// <summary>
        /// A parser for text extraction: an operator this library does not know is skipped with its operands (ISO
        /// 32000-1 7.8.2 allows them between BX and EX). Other parsers keep it, as <see cref="OpCodeName.Unknown"/>.
        /// </summary>
        internal CParser(byte[] content, bool extracting)
        {
            _lexer = new CLexer(content);
            _skipUnknownOperators = extracting;
        }

        readonly bool _skipUnknownOperators;

        /// <summary>
        /// Initializes a new instance of the <see cref="CParser"/> class.
        /// </summary>
        /// <param name="content">The content stream.</param>
        public CParser(MemoryStream content)
        {
            _lexer = new CLexer(content.ToArray());
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="CParser"/> class.
        /// </summary>
        /// <param name="lexer">The lexer.</param>
        public CParser(CLexer lexer)
        {
            _lexer = lexer;
        }

        public CSymbol Symbol => _lexer.Symbol;

        public CSequence ReadContent()
        {
            CSequence sequence = new CSequence();
            ParseObject(sequence, CSymbol.Eof);

            return sequence;
        }

        /// <summary>
        /// Returns the operators one at a time, with the same operands as <see cref="ReadContent()"/>.
        /// A caller that inspects each operator once does not hold the whole content stream as objects.
        /// </summary>
        internal IEnumerable<COperator> ReadOperators()
        {
            var sequence = new CSequence();
            bool more;
            do
            {
                more = ParseObject(sequence, CSymbol.Eof, stopAfterOperator: true);
                // At the top level the parser adds only operators to the sequence.
                for (int i = 0; i < sequence.Count; i++)
                    yield return (COperator)sequence[i];
                sequence.Clear();
            } while (more);
        }

        /// <summary>
        /// Parses whatever comes until the end of the array is reached.
        /// </summary>
        void ParseArray(CArray array)
        {
            // Content-stream operands are not nested arrays; a stream of tens of thousands of '[' would recurse once per
            // level until the stack overflows.
            if (++_arrayDepth > MaxArrayDepth)
            {
                _arrayDepth = 0;
                ContentReaderDiagnostics.ThrowContentReaderException($"Arrays are nested more than {MaxArrayDepth} levels deep.");
            }
            try
            {
                var sequence = new CSequence();
                ParseObject(sequence, CSymbol.EndArray);
                array.Add(sequence);
            }
            finally
            {
                if (_arrayDepth > 0)
                    _arrayDepth--;
            }
        }

        const int MaxArrayDepth = 32;
        int _arrayDepth;

        /// <summary>
        /// Parses whatever comes until the specified stop symbol is reached.
        /// With stopAfterOperator, returns true after each operator; false means the stop symbol or the end was reached.
        /// </summary>
        bool ParseObject(CSequence sequence, CSymbol stop, bool stopAfterOperator = false)
        {
            CSymbol symbol;
            while ((symbol = ScanNextToken()) != CSymbol.Eof)
            {
                if (symbol == stop)
                    return false;

                CString s;
                COperator op;
                switch (symbol)
                {
                    case CSymbol.Comment:
                        // Ignore comments.
                        break;

                    case CSymbol.Integer:
                        CInteger n = new(_lexer.TokenToInteger);
                        _operands.Add(n);
                        break;

                    case CSymbol.Real:
                        CReal r = new(_lexer.TokenToReal);
                        _operands.Add(r);
                        break;

                    case CSymbol.String:
                        s = new(_lexer.Token);
                        _operands.Add(s);
                        break;

                    case CSymbol.HexString:
                        s = new(_lexer.Token, CStringType.HexString);
                        _operands.Add(s);
                        break;

                    case CSymbol.Dictionary:
                        s = new(_lexer.Token, CStringType.Dictionary);
                        _operands.Add(s);
                        op = CreateOperator(OpCodeName.Dictionary);
                        sequence.Add(op);
                        if (stopAfterOperator)
                            return true;
                        break;

                    case CSymbol.Name:
                        var name = new CName
                        {
                            Name = _lexer.Token
                        };
                        _operands.Add(name);
                        break;

                    case CSymbol.Operator:
                        // The lexer scans the keywords true, false and null as operators, but they are values (ISO
                        // 32000-1 7.3.2 and 7.3.9) that an operator may take.
                        if (_lexer.Token is "true" or "false" or "null")
                        {
                            _operands.Add(new CKeyword(_lexer.Token));
                            break;
                        }
                        var known = CreateOperator();
                        if (known == null)
                            break;
                        sequence.Add(known);
                        if (stopAfterOperator)
                            return true;
                        break;

                    case CSymbol.BeginArray:
                        // An array may follow other operands, as an operator this library does not know may take
                        // them in any order. The array's elements are read into a list of their own, so the operands
                        // before it stay as they are.
                        var array = new CArray();
                        var before = _operands;
                        _operands = new CSequence();
                        try
                        {
                            ParseArray(array);
                            array.Add(_operands);
                        }
                        finally
                        {
                            _operands = before;
                        }
                        _operands.Add(array);
                        break;

                    case CSymbol.EndArray:
                        ContentReaderDiagnostics.HandleUnexpectedCharacter(']');
                        break;
#if DEBUG
                    default:
                        Debug.Assert(false);
                        break;
#endif
                }
            }
            return false;
        }

        COperator? CreateOperator()
        {
            string name = _lexer.Token;
            if (_skipUnknownOperators && !OpCodes.IsKnown(name))
            {
                _operands.Clear();
                return null;
            }
            COperator op = OpCodes.OperatorFromName(name);
            return CreateOperator(op);
        }

        COperator CreateOperator(OpCodeName nameop)
        {
            string name = nameop.ToString();
            COperator op = OpCodes.OperatorFromName(name);
            return CreateOperator(op);
        }

        COperator CreateOperator(COperator op)
        {
            // Special handling for inline images.
            if ((op.OpCode.Flags & OpCodeFlags.InlineImage) != 0)
            {
                string literal;
                switch (op.OpCode.OpCodeName)
                {
                    case OpCodeName.BI:
                        _lexer.ScanBeginImage();
                        literal = _lexer.Token;
                        _operands.Add(new CLiteral(literal));
                        break;

                    case OpCodeName.ID:
                        _lexer.ScanImageData();
                        literal = _lexer.Token;
                        _operands.Add(new CLiteral(literal));
                        break;

                    case OpCodeName.EI:
                        // Has no operands.
                        break;

                    default:
                        Debug.Assert(false);
                        break;
                }
            }
#if DEBUG
            if (op.OpCode.Operands != -1 && op.OpCode.Operands != _operands.Count)
            {
                if (op.OpCode.OpCodeName != OpCodeName.ID)
                {
                    _ = typeof(int);
                    Debug.Assert(false, "Invalid number of operands.");
                }
            }
#endif
            op.Operands.Add(_operands);
            _operands.Clear();
            return op;
        }

        CSymbol ScanNextToken()
        {
            return _lexer.ScanNextToken();
        }

        CSymbol ScanNextToken(out string token)
        {
            CSymbol symbol = _lexer.ScanNextToken();
            token = _lexer.Token;
            return symbol;
        }

        /// <summary>
        /// Reads the next symbol that must be the specified one.
        /// </summary>
        CSymbol ReadSymbol(CSymbol symbol)
        {
            CSymbol current = _lexer.ScanNextToken();
            if (symbol != current)
                ContentReaderDiagnostics.ThrowContentReaderException(PsMsgs.UnexpectedToken(_lexer.Token));
            return current;
        }

        CSequence _operands = new();
        PdfPage _page = null!;
        readonly CLexer _lexer;
    }
}
