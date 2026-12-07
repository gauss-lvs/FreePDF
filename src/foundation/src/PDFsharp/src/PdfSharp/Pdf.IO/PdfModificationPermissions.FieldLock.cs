// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Internal;
using PdfSharp.Pdf.Advanced;

namespace PdfSharp.Pdf.IO
{
    sealed partial class PdfModificationPermissions
    {
        // The fields a FieldMDP transform or a /Lock dictionary locks (/Action /All, /Include or /Exclude).
        sealed class FieldLock
        {
            FieldLock(string action, HashSet<string> names)
            {
                _action = action;
                _names = names;
                _longestName = names.Count > 0 ? names.Max(name => name.Length) : 0;
            }

            internal static FieldLock From(PdfDictionary parameters)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                if (Resolve(parameters.Elements["/Fields"]) is PdfArray fields)
                {
                    // An indirect string object is taken once however often the list names it, and a name longer than
                    // a field's name can be (FreePdfLimits.Signatures.MaxQualifiedFieldName) is ignored, as it matches no
                    // field: hashed for each listing, one long string listed many times cost its length times the
                    // listings (FreePDF).
                    var listed = new HashSet<PdfObjectID>();
                    foreach (var item in fields.Elements)
                    {
                        if (item is PdfReference reference && !listed.Add(reference.ObjectID))
                            continue;
                        var name = Resolve(item) switch
                        {
                            PdfString text => text.Value,
                            // A name can also be an indirect string object.
                            PdfStringObject textObject => textObject.Value,
                            _ => null,
                        };
                        if (name is { Length: <= FreePdfLimits.Signatures.MaxQualifiedFieldName })
                            names.Add(name);
                    }
                }
                return new FieldLock(parameters.Elements.GetName("/Action"), names);
            }

            // A name also covers the fields below it: the field's name and each part of it before a period are looked up,
            // each lookup charged by its length. An unknown action locks everything, the safe reading.
            internal bool Locks(string fieldName, PdfObjectWalker walker)
            {
                bool listed = Listed(fieldName.Length);
                for (int period = fieldName.IndexOf('.'); !listed && period >= 0 && period <= _longestName; period = fieldName.IndexOf('.', period + 1))
                    listed = Listed(period);
                return _action switch
                {
                    "/Include" => listed,
                    "/Exclude" => !listed,
                    _ => true,
                };

                bool Listed(int length)
                {
                    if (_names.Count == 0 || length > _longestName)
                        return false;
                    walker.Step(1 + length / 64);
                    return _names.Contains(length == fieldName.Length ? fieldName : fieldName.Substring(0, length));
                }
            }

            readonly string _action;
            readonly HashSet<string> _names;
            readonly int _longestName;
        }
    }
}
