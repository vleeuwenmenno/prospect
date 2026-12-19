using Prospect.Client.Designs;
using Prospect.Client.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>The workshop's saved designs on disk: names that never become a path, writes that ask before they overwrite, and files never followed out of the folder.</summary>
public sealed class DesignFilesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "prospect-designs-" + Guid.NewGuid().ToString("N"));
    private readonly PartWorkshop _workshop = new();
    private readonly PartStore _store;

    public DesignFilesTests() => _store = new PartStore(Root, _workshop.Catalog);

    private string Root => Path.Combine(_folder, "parts");

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private DesignSaveResult Save(string name, bool overwrite = false) => _store.Save(name, _workshop.Example, overwrite);

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("..\\..\\windows\\system32")]
    [InlineData("a/b\\c")]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData("name\u0000with\u0007controls")]
    [InlineData("C:evil")]
    public void NamesNeverBecomeAPathOrReachOutOfTheFolder(string name)
    {
        var stem = DesignFiles.FileStem(name);
        Assert.DoesNotContain('/', stem);
        Assert.DoesNotContain('\\', stem);
        Assert.DoesNotContain("..", stem);
        Assert.DoesNotContain(':', stem);
        Assert.DoesNotContain('\0', stem);
        if (stem.Length > 0)
            Assert.StartsWith(Root + Path.DirectorySeparatorChar, Path.GetFullPath(Path.Combine(Root, stem + ".json")));
    }

    [Fact]
    public void EmptyReservedAndLongNamesAreHandled()
    {
        Assert.Equal("", DesignFiles.FileStem(""));
        Assert.Equal("", DesignFiles.FileStem("   "));
        Assert.Equal("", DesignFiles.FileStem("..."));
        Assert.Equal("", DesignFiles.FileStem("///"));
        Assert.Equal("_CON", DesignFiles.FileStem("CON"));
        Assert.Equal("_nul", DesignFiles.FileStem("nul"));
        Assert.Equal("_COM1", DesignFiles.FileStem("COM1"));
        Assert.Equal("Scout", DesignFiles.FileStem("  Scout  "));
        Assert.Equal(DesignFiles.MaxStemChars, DesignFiles.FileStem(new string('a', 500)).Length);

        Assert.Equal(DesignSaveStatus.BadName, Save("").Status);
        Assert.Equal(DesignSaveStatus.BadName, Save("...").Status);
        Assert.Equal(DesignSaveStatus.BadName, Save(new string('x', 33)).Status);
        Assert.False(Directory.Exists(Root), "a refused name makes nothing");
    }

    [Fact]
    public void ANameWithPathPiecesSavesInsideTheFolderOnly()
    {
        Assert.Equal(DesignSaveStatus.Saved, Save("../escape").Status);
        Assert.Empty(Directory.GetFiles(_folder));
        var file = Assert.Single(Directory.GetFiles(Root));
        Assert.EndsWith(".json", file);
    }

    [Fact]
    public void OverwritingAsksFirstAndLeavesNoTemporaryFile()
    {
        Assert.Equal(DesignSaveStatus.Saved, Save("Scout").Status);
        var path = Path.Combine(Root, "Scout.json");
        var first = File.ReadAllBytes(path);
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.Equal(DesignSaveStatus.Exists, Save("Scout").Status);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal(DesignSaveStatus.Saved, Save("Scout", overwrite: true).Status);
        Assert.Equal(first, File.ReadAllBytes(path));
        Assert.Equal("Scout.json", Path.GetFileName(Assert.Single(Directory.GetFiles(Root))));
    }

    [Fact]
    public void AFileThatIsNotAListedNameIsNeverRead()
    {
        Assert.Equal(DesignSaveStatus.Saved, Save("Good").Status);
        Assert.Null(_store.Read("../parts/Good.json"));
        Assert.Null(_store.Read(Path.Combine(Root, "Good.json")));
        Assert.Null(_store.Read("Good.txt"));
        Assert.Null(_store.Read(""));
        Assert.NotNull(_store.Read("Good.json"));
    }

    [Fact]
    public void ALinkIsNotFollowed()
    {
        Assert.Equal(DesignSaveStatus.Saved, Save("Real").Status);
        var link = Path.Combine(Root, "link.json");
        try { File.CreateSymbolicLink(link, Path.Combine(Root, "Real.json")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }
        Assert.Null(_store.Read("link.json"));
    }

    [Fact]
    public void AMissingFolderListsNothing() => Assert.Empty(_store.List());

    [Fact]
    public void AListIsSortedAndCapped()
    {
        Directory.CreateDirectory(Root);
        for (var i = DesignFiles.MaxListed + 4; i >= 0; i--)
            File.WriteAllText(Path.Combine(Root, $"d{i:D3}.json"), "{}");
        var listed = _store.List();
        Assert.Equal(DesignFiles.MaxListed, listed.Length);
        Assert.Equal("d000.json", listed[0].File);
        Assert.True(listed.Select(e => e.File).SequenceEqual(listed.Select(e => e.File).Order(StringComparer.Ordinal)));
    }
}
