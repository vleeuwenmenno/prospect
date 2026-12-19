using Prospect.Client.World;

namespace Prospect.Client.Render;

/// <summary>One range per shell per frame in flight. Unchanged shells share a range across frames.</summary>
internal sealed class ShieldPages
{
    private struct Page
    {
        internal long Version;
        internal int Readers;
    }

    private readonly Page[] _pages = new Page[ShieldVisuals.MaxShields * FrameRenderer.FramesInFlight];
    private int _reader;

    /// <summary>Only the frame slot whose fence has just signalled can release its reads.</summary>
    internal void Begin(int frameIndex)
    {
        _reader = 1 << frameIndex;
        foreach (ref var page in _pages.AsSpan())
            page.Readers &= ~_reader;
    }

    /// <summary>Reserves a range until this frame completes and reports whether it needs filling.</summary>
    internal int Use(int slot, long version, out bool upload)
    {
        // Update finishes every replacement before drawing starts. Each frame can therefore
        // reference only one version of a slot, leaving a free range for a changed shell.
        var free = -1;
        for (var i = slot; i < _pages.Length; i += ShieldVisuals.MaxShields)
        {
            ref var page = ref _pages[i];
            if (page.Version == version)
            {
                page.Readers |= _reader;
                upload = false;
                return i;
            }
            if (page.Readers == 0 && free < 0) free = i;
        }
        if (free < 0) throw new InvalidOperationException("All shield ranges are in flight.");
        _pages[free] = new Page { Version = version, Readers = _reader };
        upload = true;
        return free;
    }
}
