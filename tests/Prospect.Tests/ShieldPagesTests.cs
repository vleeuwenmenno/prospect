using Prospect.Client.Render;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The book of the renderer's shield geometry: a shell is copied to a page once, and a page is written again only
/// when no frame in flight reads it.
/// </summary>
public sealed class ShieldPagesTests
{
    [Fact]
    public void AShellKeepsItsPageAndIsCopiedOnlyTheFirstTime()
    {
        var pages = new ShieldPages(4);
        pages.Begin(0);
        var page = pages.Take(7, 4, out var upload);
        Assert.True(upload);
        Assert.Equal(page, pages.Take(7, 4, out upload));
        Assert.False(upload);
        var other = pages.Take(8, 4, out upload);
        Assert.True(upload);
        Assert.NotEqual(page, other);

        for (var frame = 1; frame < 9; frame++)
        {
            pages.Begin(frame % 2);
            Assert.Equal(other, pages.Take(8, 4, out upload));
            Assert.False(upload);
            Assert.Equal(page, pages.Take(7, 4, out upload));
            Assert.False(upload);
        }

        Assert.Equal(2, pages.Uploads);
    }

    [Fact]
    public void APageAFrameInFlightReadsIsNeverGivenToAnotherShell()
    {
        var pages = new ShieldPages(2);
        pages.Begin(0);
        var a = pages.Take(1, 2, out _);
        var b = pages.Take(2, 2, out _);
        Assert.NotEqual(a, b);

        // Slot 1 draws neither, but slot 0's frame still reads both: a third shell is left out.
        pages.Begin(1);
        Assert.Equal(-1, pages.Take(3, 2, out var upload));
        Assert.False(upload);
        Assert.Equal(2, pages.Uploads);

        // Slot 0 again: its old frame is done. It draws the first shell again, so only the second's page is free.
        pages.Begin(0);
        Assert.Equal(a, pages.Take(1, 2, out upload));
        Assert.False(upload);
        Assert.Equal(b, pages.Take(3, 2, out upload));
        Assert.True(upload);
        Assert.Equal(-1, pages.Take(4, 2, out _));

        // The second shell lost its page with it: drawn again it needs a page and a copy like any new shell, and
        // while slot 0's frame reads both pages there is none.
        pages.Begin(1);
        Assert.Equal(-1, pages.Take(2, 2, out _));
        pages.Begin(0);
        pages.Begin(1);
        Assert.NotEqual(-1, pages.Take(2, 2, out upload));
        Assert.True(upload);
    }

    [Fact]
    public void TheFreePageDrawnLongestAgoIsTheOneWrittenOver()
    {
        var pages = new ShieldPages(3);
        pages.Begin(0);
        var old = pages.Take(1, 3, out _);
        pages.Begin(0);
        var newer = pages.Take(2, 3, out _);
        pages.Begin(0);
        var newest = pages.Take(3, 3, out _);
        Assert.Equal(3, new HashSet<int> { old, newer, newest }.Count);

        // All three are free now; the one whose shell was drawn longest ago goes first, so a shell that was only
        // out of view for a frame is still there when it comes back.
        pages.Begin(0);
        Assert.Equal(old, pages.Take(4, 3, out var upload));
        Assert.True(upload);
        Assert.Equal(newest, pages.Take(3, 3, out upload));
        Assert.False(upload);
        Assert.Equal(newer, pages.Take(5, 3, out upload));
        Assert.True(upload);
    }

    [Fact]
    public void OnlyThePagesTheCallerHasMemoryForAreGiven()
    {
        var pages = new ShieldPages(4);
        pages.Begin(0);
        Assert.Equal(0, pages.Take(1, 1, out _));
        Assert.Equal(-1, pages.Take(2, 1, out _));
        Assert.Equal(-1, pages.Take(2, 0, out _));
        Assert.InRange(pages.Take(2, 9, out _), 1, 3);
    }

    [Fact]
    public void WithAPageAShellForEveryFrameInFlightAFullFrameAlwaysFindsRoomAndNothingTakesMemory()
    {
        // Every frame draws as many shells as a frame may, and every one of them is new: the worst there is.
        const int shells = 8;
        var pages = new ShieldPages(shells * 2);
        long next = 1;
        var refused = 0;
        var kept = 0;
        void Frame(int slot)
        {
            pages.Begin(slot);
            for (var i = 0; i < shells; i++)
            {
                refused += pages.Take(next++, shells * 2, out var upload) < 0 ? 1 : 0;
                kept += upload ? 0 : 1;
            }
        }

        for (var frame = 0; frame < 20; frame++)
            Frame(frame % 2);
        var slot = 0;
        var allocation = new AllocationProbe();
        while (allocation.Measuring()) Frame(slot++ % 2);
        Assert.Equal(0, allocation.Bytes);
        Assert.Equal((0, 0), (refused, kept));
    }
}
