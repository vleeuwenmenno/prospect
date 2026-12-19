using System.Text;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Client.Designs;

/// <summary>How a save ended.</summary>
internal enum DesignSaveStatus : byte
{
    /// <summary>The file is written.</summary>
    Saved,

    /// <summary>A design of that name is already there and overwriting was not asked for. Nothing was written.</summary>
    Exists,

    /// <summary>The name is empty or leaves nothing a file can be called.</summary>
    BadName,

    /// <summary>The written design would be larger than <see cref="DesignFiles.MaxFileBytes"/>.</summary>
    TooBig,

    /// <summary>The disk refused: the folder cannot be made or written, or is full.</summary>
    Failed,
}

/// <summary>The result of a save: how it ended and, when it did not save, a sentence on why.</summary>
internal readonly record struct DesignSaveResult(DesignSaveStatus Status, string Message);

/// <summary>
/// The file rules of the folder a player's ship designs are saved in (<see cref="PartStore"/>). The folder is the
/// player's and its files are not trusted: a file is read only up to <see cref="MaxFileBytes"/>, never through a
/// link, and whatever is wrong with one is a refusal, never an exception. A name becomes a file name only through
/// <see cref="FileStem"/>; a write goes to a temporary file in the same folder and is renamed over the target.
/// Nothing here is for the frame or the tick: call it on a worker.
/// </summary>
internal static class DesignFiles
{
    /// <summary>The most bytes of a design file that are read or written: far more than any design the server accepts takes.</summary>
    public const int MaxFileBytes = 8 * 1024 * 1024;

    /// <summary>The most files listed; the rest of a crowded folder is left out.</summary>
    public const int MaxListed = 200;

    /// <summary>The most characters of a name that make up its file name.</summary>
    public const int MaxStemChars = 64;

    /// <summary>The most characters of a stored name that are shown.</summary>
    public const int MaxShownChars = 48;

    private const string Extension = ".json";
    private const string TempMark = ".tmp-";

    /// <summary>
    /// The file name (without extension) a design name is saved under, or empty when nothing is left of it: letters,
    /// digits, space, <c>-</c>, <c>_</c> and <c>.</c> are kept and everything else (path separators, quotes, control
    /// characters) becomes <c>_</c>; runs of dots become one underscore so no <c>..</c> survives, leading and trailing dots and
    /// spaces go, the result is cut to <see cref="MaxStemChars"/>, and a name Windows reserves (<c>CON</c>, <c>NUL</c>,
    /// <c>COM1</c>...) gets an underscore in front.
    /// </summary>
    public static string FileStem(string name)
    {
        var text = new StringBuilder(Math.Min(name.Length, MaxStemChars + 8));
        var dots = 0;
        foreach (var rune in name.Trim().EnumerateRunes())
        {
            if (text.Length >= MaxStemChars)
                break;
            var c = rune.Value;
            if (c == '.')
            {
                dots++;
                if (dots == 1)
                    text.Append('.');
                else if (dots == 2)
                    text[^1] = '_';
                continue;
            }

            dots = 0;
            if (Rune.IsLetterOrDigit(rune))
                text.Append(rune.ToString());
            else
                text.Append(c is ' ' or '-' or '_' ? (char)c : '_');
        }

        var stem = text.ToString().Trim(' ', '.');
        if (stem.Length == 0 || stem.Trim('_').Length == 0)
            return "";
        var head = stem.Split('.')[0].Trim().ToUpperInvariant();
        if (head is "CON" or "PRN" or "AUX" or "NUL" || head.Length == 4 && head.StartsWith("COM", StringComparison.Ordinal) && char.IsDigit(head[3])
            || head.Length == 4 && head.StartsWith("LPT", StringComparison.Ordinal) && char.IsDigit(head[3]))
            stem = "_" + stem;
        return stem;
    }

    internal static DesignSaveResult WriteFile(string root, string path, byte[] bytes, bool overwrite)
    {
        var temp = path + TempMark + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(root);
            if (!overwrite && File.Exists(path))
                return new DesignSaveResult(DesignSaveStatus.Exists, "");
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }

            File.Move(temp, path, overwrite);
            return new DesignSaveResult(DesignSaveStatus.Saved, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return new DesignSaveResult(DesignSaveStatus.Failed, "The designs folder could not be written. Check that it has room.");
        }
    }

    internal static List<string> Files(string root)
    {
        if (!Directory.Exists(root))
            return [];
        var files = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(root, "*" + Extension, new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false }))
                if (path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                    files.Add(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        if (files.Count > MaxListed)
            files.RemoveRange(MaxListed, files.Count - MaxListed);
        return files;
    }

    internal static byte[]? ReadBytes(string path, out string problem)
    {
        problem = "";
        try
        {
            var info = new FileInfo(path);
            // A pipe, a socket or a device has no length, and opening one can wait for ever. No design is empty.
            if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length <= 0)
            {
                problem = "That file is not a design.";
                return null;
            }

            if (info.Length > MaxFileBytes)
            {
                problem = "That file is too big to be a design.";
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bytes = new byte[(int)Math.Min(stream.Length, MaxFileBytes + 1L)];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            problem = "This file is not a design this version can read.";
            return null;
        }
    }

    // A name longer than a ship's, or with a control character, is not saved: the file would not load as a ship name.
    internal static bool NameProblems(string name)
    {
        ShipName probe = default;
        return !probe.Set(name);
    }

    // What a list or a notice shows of a stored name: control characters out, cut to a readable length.
    internal static string Shown(string name)
    {
        var text = new StringBuilder();
        var count = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (count++ >= MaxShownChars)
                break;
            text.Append(Rune.IsControl(rune) ? "?" : rune.ToString());
        }

        return text.Length == 0 ? "?" : text.ToString();
    }
}
