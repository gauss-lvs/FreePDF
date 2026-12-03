// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Pdf.IO;
using PdfSharp.Pdf.Internal;

namespace PdfSharp.Pdf.Filters
{
    /// <summary>
    /// Reserved for future extension.
    /// </summary>
    public class FilterParms
    {
        /// <summary>
        /// Gets the decoding-parameters for a filter. May be null.
        /// </summary>
        public PdfDictionary? DecodeParms { get; private set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="FilterParms"/> class.
        /// </summary>
        /// <param name="decodeParms">The decode parms dictionary.</param>
        public FilterParms(PdfDictionary? decodeParms)
        {
            DecodeParms = decodeParms;
        }
    }

    /// <summary>
    /// Base class for all stream filters
    /// </summary>
    public abstract class Filter
    {
        /// <summary>
        /// When implemented in a derived class encodes the specified data.
        /// </summary>
        public abstract byte[] Encode(byte[] data);

        /// <summary>
        /// Encodes a raw string.
        /// </summary>
        public virtual byte[] Encode(string rawString)
        {
            byte[] bytes = PdfEncoders.RawEncoding.GetBytes(rawString);
            bytes = Encode(bytes);
            return bytes;
        }

        /// <summary>
        /// When implemented in a derived class decodes the specified data.
        /// </summary>
        public abstract byte[] Decode(byte[] data, FilterParms? parms);

        /// <summary>
        /// Decodes the specified data.
        /// </summary>
        public byte[] Decode(byte[] data, PdfDictionary? decodeParms = null)
        {
            return Decode(data, new FilterParms(decodeParms));
        }

        /// <summary>
        /// Decodes to a raw string.
        /// </summary>
        public virtual string DecodeToString(byte[] data, FilterParms? parms)
        {
            byte[] bytes = Decode(data, parms);
            string text = PdfEncoders.RawEncoding.GetString(bytes, 0, bytes.Length);
            return text;
        }

        /// <summary>
        /// Decodes to a raw string.
        /// </summary>
        public string DecodeToString(byte[] data)
        {
            return DecodeToString(data, null);
        }

        /// <summary>
        /// Removes all white-spaces from the data. The function assumes that the bytes are characters.
        /// The data is not changed (FreePDF): without white space it is returned as it is, else a new array.
        /// </summary>
        protected byte[] RemoveWhiteSpace(byte[] data)
        {
            int count = 0;
            foreach (var value in data)
            {
                if (!IsWhiteSpace(value))
                    count++;
            }
            if (count == data.Length)
                return data;
            var result = new byte[count];
            int j = 0;
            foreach (var value in data)
            {
                if (!IsWhiteSpace(value))
                    result[j++] = value;
            }
            return result;
        }

        /// <summary>
        /// The bytes RemoveWhiteSpace removes.
        /// </summary>
        internal static bool IsWhiteSpace(byte value) => value switch
        {
            (byte)Chars.NUL => true,  // 0 Null
            (byte)Chars.HT => true,   // 9 Tab
            (byte)Chars.LF => true,   // 10 Line feed
            (byte)Chars.FF => true,   // 12 Form feed
            (byte)Chars.CR => true,   // 13 Carriage return
            (byte)Chars.SP => true,   // 32 Space
            _ => false,
        };
    }
}
