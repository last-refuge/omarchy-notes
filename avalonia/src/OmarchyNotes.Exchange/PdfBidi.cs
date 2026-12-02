using System.Runtime.InteropServices;
using System.Text;
using OmarchyNotes.Core;

namespace OmarchyNotes.Exchange;

/// <summary>
/// Unicode paragraph resolution and wrapped-line ordering. Logical Unicode is
/// retained for HarfBuzz: FriBidi supplies levels/maps, never replacement text.
/// Native ABI: https://github.com/fribidi/fribidi (fribidi-bidi.h).
/// </summary>
internal sealed class PdfBidi
{
    readonly uint[] types;
    readonly byte[] levels;
    readonly int[] utf16ToScalar;
    readonly int[] map;
    uint direction = 0x40; // FRIBIDI_PAR_ON: resolve from the first strong character.
    public bool RightToLeft => (direction & 1) != 0;

    public PdfBidi(string text)
    {
        OperationCancellation.Check();
        if (text.Length > 2_000_000) throw new InvalidDataException("A PDF paragraph exceeds the Unicode layout limit.");
        var scalars = text.EnumerateRunes().Select(r => (uint)r.Value).ToArray();
        if (scalars.Length > 1_000_000) throw new InvalidDataException("A PDF paragraph exceeds one million Unicode scalars.");
        types = new uint[scalars.Length]; levels = new byte[scalars.Length];
        map = new int[scalars.Length];
        utf16ToScalar = new int[text.Length + 1];
        var offset = 0; var scalar = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if ((scalar & 4095) == 0) OperationCancellation.Check();
            for (var n = 0; n < rune.Utf16SequenceLength; n++) utf16ToScalar[offset++] = scalar;
            scalar++;
        }
        utf16ToScalar[^1] = scalar;
        if (scalars.Length == 0) return;
        try
        {
            Native.GetTypes(scalars, scalars.Length, types);
            var brackets = new uint[scalars.Length];
            Native.GetBrackets(scalars, scalars.Length, types, brackets);
            if (Native.GetLevels(types, brackets, scalars.Length, ref direction, levels) == 0)
                throw new InvalidDataException("PDF bidirectional paragraph resolution failed.");
        }
        catch (DllNotFoundException error)
        {
            throw new InvalidOperationException("Unicode PDF layout requires the native FriBidi library (libfribidi.so.0). The existing output is preserved.", error);
        }
        OperationCancellation.Check();
    }

    public int ScalarAt(int utf16Offset) => utf16ToScalar[utf16Offset];
    public byte LevelAt(int utf16Offset) => levels[ScalarAt(utf16Offset)];

    public int[] VisualOrder(IReadOnlyList<(int Start, int Length)> runs)
    {
        if (runs.Count == 0) return [];
        OperationCancellation.Check();
        var start = runs[0].Start;
        var end = runs[^1].Start + runs[^1].Length;
        // Passing the original paragraph arrays plus line offset implements L1
        // whitespace resetting and L2 ordering after wrapping. Do not reverse
        // characters/combining marks: each logical run is shaped by HarfBuzz.
        for (var index = start; index < end; index++)
        {
            if ((index & 4095) == 0) OperationCancellation.Check();
            map[index] = index;
        }
        if (Native.ReorderLine(0, types, end - start, start, direction, levels, IntPtr.Zero, map) == 0)
            throw new InvalidDataException("PDF bidirectional line ordering failed.");
        var positions = new int[end - start];
        for (var visual = start; visual < end; visual++) positions[map[visual] - start] = visual;
        return Enumerable.Range(0, runs.Count).OrderBy(i =>
        {
            var run = runs[i]; var first = int.MaxValue;
            for (var n = run.Start; n < run.Start + run.Length; n++) first = Math.Min(first, positions[n - start]);
            return first;
        }).ToArray();
    }

    static class Native
    {
        const string Library = "libfribidi.so.0";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "fribidi_get_bidi_types")]
        internal static extern void GetTypes([In] uint[] text, int length, [Out] uint[] types);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "fribidi_get_bracket_types")]
        internal static extern void GetBrackets([In] uint[] text, int length, [In] uint[] types, [Out] uint[] brackets);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "fribidi_get_par_embedding_levels_ex")]
        internal static extern byte GetLevels([In] uint[] types, [In] uint[] brackets, int length, ref uint direction, [Out] byte[] levels);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "fribidi_reorder_line")]
        internal static extern byte ReorderLine(uint flags, [In] uint[] types, int length, int offset, uint direction, [In, Out] byte[] levels, IntPtr visual, [In, Out] int[] map);
    }
}
