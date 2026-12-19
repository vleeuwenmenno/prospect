namespace Prospect.Client.Render;

/// <summary>
/// Which shield shell each page of the renderer's shield geometry holds, and which frames in flight draw from it.
/// A page is one shell's room of vertices and of indices. A shell is copied to a page once and drawn from there for
/// as long as it lasts, by every hull that has it; a page is written again only when no frame slot reads it, since
/// a frame already submitted reads that memory until its slot comes round again. It belongs to the renderer, with
/// the buffers: the hulls of one session may leave while a frame that drew them is still in flight.
/// </summary>
internal sealed class ShieldPages
{
    private readonly long[] _shell;
    private readonly long[] _drawn;
    private readonly byte[] _readers;
    private byte _frame = 1;
    private long _draw;

    /// <summary>Pages for <paramref name="count"/> shells.</summary>
    public ShieldPages(int count)
    {
        _shell = new long[count];
        _drawn = new long[count];
        _readers = new byte[count];
    }

    /// <summary>The number of pages.</summary>
    public int Count => _shell.Length;

    /// <summary>How many shells were copied to a page: one for each shell that came to be drawn, not one a frame.</summary>
    public long Uploads { get; private set; }

    /// <summary>
    /// Starts the frame recorded into slot <paramref name="frameIndex"/>. Whatever that slot drew before is done,
    /// as it is for all the memory a frame slot owns, so it reads no page any more.
    /// </summary>
    public void Begin(int frameIndex)
    {
        _frame = (byte)(1 << frameIndex);
        _draw++;
        var others = (byte)~_frame;
        for (var i = 0; i < _readers.Length; i++)
            _readers[i] &= others;
    }

    /// <summary>
    /// The page this frame draws <paramref name="shell"/> from, a number no other shell ever had, among the first
    /// <paramref name="room"/> pages: those the caller has memory for. With <paramref name="upload"/> the caller
    /// copies the shell there first: it took the page, of those no frame reads, that was drawn longest ago. -1 when
    /// every page is read by a frame in flight; the shell is then left out of this frame, never written over one
    /// that is being drawn.
    /// </summary>
    public int Take(long shell, int room, out bool upload)
    {
        upload = false;
        var free = -1;
        room = Math.Min(room, _shell.Length);
        for (var i = 0; i < room; i++)
        {
            if (_shell[i] == shell)
            {
                _readers[i] |= _frame;
                _drawn[i] = _draw;
                return i;
            }

            if (_readers[i] == 0 && (free < 0 || _drawn[i] < _drawn[free]))
                free = i;
        }

        if (free < 0)
            return -1;
        _shell[free] = shell;
        _readers[free] = _frame;
        _drawn[free] = _draw;
        Uploads++;
        upload = true;
        return free;
    }
}
