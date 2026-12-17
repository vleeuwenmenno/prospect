using Prospect.Game.World;

namespace Prospect.Client.Designs;

// Called on workers. Names live in the directory, so files round-trip through the ordinary part importer.
internal sealed class PartStore(string root, PartCatalog catalog)
{
    internal (string File, string Title)[] List() => DesignStore.Files(root)
        .Select(path => (Path.GetFileName(path), DesignStore.Shown(Path.GetFileNameWithoutExtension(path)))).ToArray();

    internal DesignSaveResult Save(string name, PartTree tree, bool overwrite)
    {
        name = name.Trim();
        var stem = DesignStore.FileStem(name);
        if (stem.Length == 0 || DesignStore.NameProblems(name))
            return new(DesignSaveStatus.BadName, "Choose a shorter name with letters or digits.");
        var bytes = PartBytes.ToJson(tree);
        if (bytes.Length > Math.Min(DesignStore.MaxFileBytes, catalog.Limits.MaxJsonBytes))
            return new(DesignSaveStatus.TooBig, "Design too large.");
        return DesignStore.WriteFile(root, Path.Combine(root, stem + ".json"), bytes, overwrite);
    }

    internal PartTree? Read(string file)
    {
        if (file != Path.GetFileName(file) || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
        var bytes = DesignStore.ReadBytes(Path.Combine(root, file), out _);
        return bytes != null && PartBytes.TryJson(catalog, bytes, out var tree, out _) ? tree : null;
    }
}
