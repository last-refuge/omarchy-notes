using System.Globalization;
using global::Avalonia.Media.TextFormatting.Unicode;

namespace OmarchyNotes.Avalonia.Editor;

public sealed partial class RichEditorModel
{
    /// <summary>Logical document motion, including Unicode word segments across paragraph/cell boundaries.</summary>
    public void MoveHorizontal(bool forward, bool extend = false, bool word = false)
    {
        var caret = Global(Selection.Head); var range = Range; int next;
        if (!extend && HasSelection) next = forward ? range.End : range.Start;
        else if (word)
        {
            var text = Text; var words = new WordBreakEnumerator(text.AsSpan()); next = forward ? text.Length : 0;
            while (words.MoveNext(out var segment))
            {
                if (forward && segment.Offset + segment.Length > caret) { next = segment.Offset + segment.Length; break; }
                if (!forward && segment.Offset < caret) next = segment.Offset;
                if (!forward && segment.Offset >= caret) break;
            }
        }
        else
        {
            var boundaries = StringInfo.ParseCombiningCharacters(Text);
            next = forward ? boundaries.FirstOrDefault(x => x > caret, TextLength) : boundaries.LastOrDefault(x => x < caret, 0);
        }
        var at = Position(next); Select(extend ? Selection.Anchor : at, at);
    }
}
