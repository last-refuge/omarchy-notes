using System;
using System.Threading.Tasks;
using System.Text;
using Avalonia.Automation.Provider;
using Avalonia.FreeDesktop.AtSpi.DBusXml;
using static Avalonia.FreeDesktop.AtSpi.AtSpiConstants;
namespace Avalonia.FreeDesktop.AtSpi.Handlers;
internal sealed class AtSpiEditableTextHandler(AtSpiNode node) : IOrgA11yAtspiEditableText
{
    public uint Version => EditableTextVersion;
    private bool Replace(int start, int end, string text)
    {
        if (node.Peer.GetProvider<IAtSpiTextProvider>() is { } p)
        {
            var s = p.CaptureText(); if (s.IsReadOnly || s.IsComposing) return false;
            int a = AtSpiTextOffsets.ToUtf16(s.Text, start), b = AtSpiTextOffsets.ToUtf16(s.Text, end == -1 ? AtSpiTextOffsets.Count(s.Text) : end);
            return a >= 0 && b >= a && p.ReplaceText(s.Revision, a, b, text);
        }
        if (node.Peer.GetProvider<IValueProvider>() is not { IsReadOnly: false } fallback) return false;
        var value = fallback.Value ?? string.Empty; int from = AtSpiTextOffsets.ToUtf16(value, start), to = AtSpiTextOffsets.ToUtf16(value, end == -1 ? AtSpiTextOffsets.Count(value) : end);
        if (from < 0 || to < from) return false;
        fallback.SetValue(value[..from] + text + value[to..]); return true;
    }
    public ValueTask<bool> SetTextContentsAsync(string newContents) => ValueTask.FromResult(Replace(0, -1, newContents));
    public ValueTask<bool> InsertTextAsync(int position, string text, int length)
    {
        if (length < -1) return ValueTask.FromResult(false);
        int bytes = Encoding.UTF8.GetByteCount(text), prefix = text.Length;
        if (length >= 0 && length < bytes)
        {
            int consumed = 0; prefix = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (consumed + rune.Utf8SequenceLength > length) break;
                consumed += rune.Utf8SequenceLength; prefix += rune.Utf16SequenceLength;
            }
            if (consumed != length) return ValueTask.FromResult(false);
        }
        return ValueTask.FromResult(Replace(position, position, text[..prefix]));
    }
    public ValueTask<bool> DeleteTextAsync(int startPos, int endPos) => ValueTask.FromResult(endPos > startPos && Replace(startPos, endPos, string.Empty));
    // Clipboard transport remains owned by the app, not this low-level bridge.
    public ValueTask CopyTextAsync(int startPos, int endPos) => ValueTask.CompletedTask;
    public ValueTask<bool> CutTextAsync(int startPos, int endPos) => ValueTask.FromResult(false);
    public ValueTask<bool> PasteTextAsync(int position) => ValueTask.FromResult(false);
}
