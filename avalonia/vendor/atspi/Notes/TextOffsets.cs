using System;
using System.Text;

namespace Avalonia.FreeDesktop.AtSpi;

/// <summary>AT-SPI counts Unicode scalar values, never UTF-16 code units.</summary>
public static class AtSpiTextOffsets
{
    public static int Count(string text) { int count = 0; foreach (var _ in text.EnumerateRunes()) count++; return count; }
    public static int ToUtf16(string text, int scalar)
    {
        if (scalar < 0) return -1;
        int count = 0, offset = 0;
        foreach (var rune in text.EnumerateRunes()) { if (count == scalar) return offset; offset += rune.Utf16SequenceLength; count++; }
        return count == scalar ? offset : -1;
    }
    public static int ToScalar(string text, int utf16)
    {
        if (utf16 < 0 || utf16 > text.Length) return -1;
        int count = 0, offset = 0;
        foreach (var rune in text.EnumerateRunes()) { if (offset == utf16) return count; offset += rune.Utf16SequenceLength; count++; if (offset > utf16) return -1; }
        return offset == utf16 ? count : -1;
    }
    public static string Slice(string text, int start, int end)
    {
        if (end == -1) end = Count(text);
        int a = ToUtf16(text, start), b = ToUtf16(text, end);
        return a < 0 || b < a ? string.Empty : text[a..b];
    }
}
