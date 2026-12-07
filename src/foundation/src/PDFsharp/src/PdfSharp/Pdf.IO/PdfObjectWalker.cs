// PDFsharp - A .NET library for processing PDF
// See the LICENSE file in the solution root for more information.

using PdfSharp.Internal;
using PdfSharp.Pdf.Advanced;

namespace PdfSharp.Pdf.IO
{
    /// <summary>
    /// The walks over a document's objects that judge a signed file (what a page draws, what a locked field protects, what
    /// reaches what), with one budget for all walks of one check. Each walk is linear in the file, and what many fields or
    /// widgets share is walked once, but a file can be built so that a walk repeats for each of many objects (a page's
    /// climb up the page tree, per page). The budget is <see cref="FreePdfLimits.Signatures.StepsPerEntry"/> steps per
    /// entry of the documents compared, and <see cref="FreePdfLimits.Signatures.MinSteps"/> more; a step is one entry,
    /// array element or object the walks take, and an ordinary file needs a few dozen per entry. When
    /// the budget is spent the check stops with a limit refusal (<see cref="Parser.LimitExceeded"/>), so that the signature
    /// is not Valid and a save in Append mode is refused, never judged on a partial walk.
    /// </summary>
    sealed class PdfObjectWalker
    {
        PdfObjectWalker(PdfDocument[] documents)
        {
            _documents = documents;
        }

        /// <summary>
        /// The budget for a check of the given documents: by the entries of their objects as parsed, or as they are now,
        /// counted at the first step.
        /// </summary>
        internal static PdfObjectWalker For(params PdfDocument[] documents) => new(documents);

        /// <summary>
        /// Counts one step, and throws when the budget is spent.
        /// </summary>
        internal void Step() => Step(1);

        /// <summary>
        /// Counts the given number of steps, for work that costs more than one, and throws when the budget is spent.
        /// </summary>
        internal void Step(long steps)
        {
            if (_limit < 0)
            {
                long entries = _documents.Sum(document => document.ParsedObjects?.Entries ?? Entries(document));
                _limit = FreePdfLimits.Signatures.StepsPerEntry * entries + FreePdfLimits.Signatures.MinSteps;
                _left = _limit;
            }
            _left -= steps;
            if (_left < 0)
            {
                throw Parser.LimitExceeded($"Checking the changes to the signed file takes more than {_limit:N0} steps " +
                    $"({FreePdfLimits.Signatures.StepsPerEntry} per entry of its objects, and " +
                    $"{FreePdfLimits.Signatures.MinSteps:N0} more); FreePDF does not judge such a file.");
            }
        }

        /// <summary>
        /// Takes the given items and follows every entry of every dictionary and array they reach, references included.
        /// <paramref name="enter"/> is asked for each reference taken, whether to go into its object (false: it was seen,
        /// or ends the walk there); <paramref name="skip"/>, whether to leave out an entry of a dictionary. The walk ends
        /// at the first reference that <paramref name="stop"/> holds for, which it returns, or when nothing is left (null).
        /// </summary>
        internal PdfReference? Walk(IEnumerable<PdfItem?> start, Func<PdfReference, bool> enter,
            Func<PdfDictionary, string, bool>? skip = null, Func<PdfReference, bool>? stop = null)
        {
            var pending = new Stack<PdfItem>();
            foreach (var item in start)
            {
                if (item != null)
                    pending.Push(item);
            }
            while (pending.Count > 0)
            {
                Step();
                var item = pending.Pop();
                if (item is PdfReference reference)
                {
                    if (stop != null && stop(reference))
                        return reference;
                    if (!enter(reference) || reference.Value is not { } value)
                        continue;
                    item = value;
                }
                if (item is PdfDictionary dictionary)
                {
                    foreach (var key in dictionary.Elements.Keys)
                    {
                        if (skip?.Invoke(dictionary, key) != true && dictionary.Elements[key] is { } child)
                            pending.Push(child);
                    }
                }
                else if (item is PdfArray array)
                {
                    foreach (var child in array.Elements)
                        pending.Push(child);
                }
            }
            return null;
        }

        /// <summary>
        /// The entries of a document's objects as they are now: each object, and each entry, element and nested
        /// dictionary or array in it.
        /// </summary>
        static long Entries(PdfDocument document)
        {
            long count = 0;
            var pending = new Stack<PdfItem>();
            foreach (var reference in document.IrefTable.AllReferences)
            {
                if (reference.Value is { } value)
                    pending.Push(value);
            }
            pending.Push(document.Trailer);
            while (pending.Count > 0)
            {
                count++;
                // References are counted, not followed: their objects are counted on their own.
                switch (pending.Pop())
                {
                    case PdfDictionary dictionary:
                        foreach (var child in dictionary.Elements.Values)
                        {
                            if (child != null)
                                pending.Push(child);
                        }
                        break;

                    case PdfArray array:
                        foreach (var child in array.Elements)
                            pending.Push(child);
                        break;
                }
            }
            return count;
        }

        readonly PdfDocument[] _documents;
        long _limit = -1;
        long _left;
    }
}
