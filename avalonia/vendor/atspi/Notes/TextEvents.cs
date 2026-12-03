using System;

namespace Avalonia.FreeDesktop.AtSpi;

/// <summary>Translates committed snapshots into the actual AT-SPI event arguments.</summary>
internal static class AtSpiTextEvents
{
    internal static void Dispatch(AtSpiTextChangedEventArgs e,
        Action<string, int, int, string> changed, Action<int> caret, Action selection)
    {
        var old = e.Before.Text; var current = e.After.Text;
        if (old != current)
        {
            int prefix = 0, suffix = 0;
            while (prefix < old.Length && prefix < current.Length && old[prefix] == current[prefix]) prefix++;
            while (prefix > 0 && (AtSpiTextOffsets.ToScalar(old, prefix) < 0 || AtSpiTextOffsets.ToScalar(current, prefix) < 0)) prefix--;
            while (suffix < old.Length - prefix && suffix < current.Length - prefix && old[old.Length - suffix - 1] == current[current.Length - suffix - 1]) suffix++;
            while (suffix > 0 && (AtSpiTextOffsets.ToScalar(old, old.Length - suffix) < 0 || AtSpiTextOffsets.ToScalar(current, current.Length - suffix) < 0)) suffix--;
            int offset = AtSpiTextOffsets.ToScalar(old, prefix);
            var removed = old.Substring(prefix, old.Length - prefix - suffix);
            var inserted = current.Substring(prefix, current.Length - prefix - suffix);
            if (removed.Length > 0) changed("delete", offset, AtSpiTextOffsets.Count(removed), removed);
            if (inserted.Length > 0) changed("insert", offset, AtSpiTextOffsets.Count(inserted), inserted);
        }
        if (e.IsInitial || e.Before.Focus != e.After.Focus || old != current)
            caret(Math.Max(0, AtSpiTextOffsets.ToScalar(current, e.After.Focus)));
        // Moving a collapsed caret does not change a text selection. Orca processes
        // selection events separately from navigation and must not be given false ones.
        bool hadSelection = e.Before.Anchor != e.Before.Focus;
        bool hasSelection = e.After.Anchor != e.After.Focus;
        if ((hadSelection || hasSelection) && (e.IsInitial ||
            e.Before.Anchor != e.After.Anchor || e.Before.Focus != e.After.Focus || old != current))
            selection();
    }
}
