// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

namespace PdfSharp.Pdf.Filters
{
    /// <summary>
    /// Implements the LzwDecode filter.
    /// </summary>
    public class LzwDecode : Filter
    {
        // Reference: 3.3.3  LZWDecode and FlateDecode Filters / Page 71

        /// <summary>
        /// Throws a NotImplementedException because the obsolete LZW encoding is not supported by PDFsharp.
        /// </summary>
        public override byte[] Encode(byte[] data)
        {
            throw new NotImplementedException("PDFsharp does not support LZW encoding.");
        }

        /// <summary>
        /// Decodes the specified data.
        /// </summary>
        public override byte[] Decode(byte[] data, FilterParms? parms) => Decode(data, parms, null);

        /// <summary>
        /// Decodes the data within the limit, if any (<see cref="IO.Parser.LimitExceeded"/> beyond it). Each string counts
        /// as it is written, so that what was decoded before damaged data stops the stream counts too.
        /// </summary>
        internal byte[] Decode(byte[] data, FilterParms? parms, DecodeLimit? limit)
        {
            if (data[0] == 0x00 && data[1] == 0x01)
                throw new Exception("LZW flavor not supported.");

            // The filter is one object for all documents of the process, so it keeps no state of its own.
            var outputStream = new Decoder(data, limit).Run();

            if (outputStream.Length >= 0)
            {
                outputStream.Capacity = (int)outputStream.Length;

                if (parms?.DecodeParms != null)
                    return StreamDecoder.Decode(outputStream.GetBuffer(), parms.DecodeParms);

                return outputStream.GetBuffer();
            }
            return [];
        }

        // The strings of one byte, which every table starts with. They are only read.
        static readonly byte[][] SingleBytes = Enumerable.Range(0, 256).Select(value => new[] { (byte)value }).ToArray();

        // The state of one call.
        sealed class Decoder
        {
            const int ClearCode = 256;
            const int EndCode = 257;
            const int FirstEntry = 258;

            internal Decoder(byte[] data, DecodeLimit? limit)
            {
                _data = data;
                _limit = limit;
                Array.Copy(SingleBytes, _stringTable, SingleBytes.Length);
                ClearTable();
            }

            internal MemoryStream Run()
            {
                int code, oldCode = 0;
                byte[] str;

                while ((code = NextCode) != EndCode)
                {
                    if (code == ClearCode)
                    {
                        ClearTable();
                        code = NextCode;
                        if (code == EndCode)
                        {
                            break;
                        }
                        Write(_stringTable[code]);
                        oldCode = code;
                    }
                    else
                    {
                        if (code < _tableIndex)
                        {
                            str = _stringTable[code];
                            _output.Write(str, 0, str.Length);
                            AddEntry(_stringTable[oldCode], str[0]);
                            oldCode = code;
                            Charge(str.Length);
                        }
                        else
                        {
                            // The code names the entry being defined right now: the previous string followed by its own
                            // first byte. Only the previous string was written, so one byte was lost each time.
                            str = _stringTable[oldCode];
                            AddEntry(str, str[0]);
                            str = _stringTable[_tableIndex - 1];
                            oldCode = code;
                            Write(str);
                        }
                    }
                }
                return _output;
            }

            void Write(byte[] str)
            {
                _output.Write(str, 0, str.Length);
                Charge(str.Length);
            }

            void Charge(int written)
            {
                if (_limit == null)
                    return;
                _limit.Charge(written);
                if (_output.Length > _limit.PerStage)
                    throw IO.Parser.LimitExceeded($"LZW data decodes to more than {_limit.PerStage} bytes.");
            }

            // Forgets the entries. The table itself is kept: a clear code costs no more than the entries added since the
            // last one, which the output paid for.
            void ClearTable()
            {
                if (_tableIndex > FirstEntry)
                    Array.Clear(_stringTable, FirstEntry, Math.Min(_tableIndex, _stringTable.Length) - FirstEntry);
                _tableIndex = FirstEntry;
                _bitsToGet = 9;
            }

            // Adds a new entry to the table.
            void AddEntry(byte[] oldstring, byte newstring)
            {
                int length = oldstring.Length;
                byte[] str = new byte[length + 1];
                Array.Copy(oldstring, 0, str, 0, length);
                str[length] = newstring;

                _stringTable[_tableIndex++] = str;

                if (_tableIndex == 511)
                    _bitsToGet = 10;
                else if (_tableIndex == 1023)
                    _bitsToGet = 11;
                else if (_tableIndex == 2047)
                    _bitsToGet = 12;
            }

            // Returns the next set of bits; the end code after the last one.
            int NextCode
            {
                get
                {
                    try
                    {
                        _nextData = (_nextData << 8) | (_data[_bytePointer++] & 0xff);
                        _nextBits += 8;

                        if (_nextBits < _bitsToGet)
                        {
                            _nextData = (_nextData << 8) | (_data[_bytePointer++] & 0xff);
                            _nextBits += 8;
                        }

                        int code = (_nextData >> (_nextBits - _bitsToGet)) & AndTable[_bitsToGet - 9];
                        _nextBits -= _bitsToGet;

                        return code;
                    }
                    catch
                    {
                        return EndCode;
                    }
                }
            }

            static readonly int[] AndTable = [511, 1023, 2047, 4095];
            readonly byte[] _data;
            readonly DecodeLimit? _limit;
            readonly MemoryStream _output = new();
            readonly byte[][] _stringTable = new byte[8192][];
            int _tableIndex = FirstEntry, _bitsToGet = 9;
            int _bytePointer;
            int _nextData = 0;
            int _nextBits = 0;
        }
    }
}
