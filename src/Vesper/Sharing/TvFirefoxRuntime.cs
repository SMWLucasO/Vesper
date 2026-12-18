using System.IO;
using System.Security.Cryptography;

namespace Vesper;

/// <summary>Firefox profiles share a Windows audio preference when launched from the same
/// executable. Keep a second local copy of the user's installation for TV playback.</summary>
internal static class TvFirefoxRuntime
{
    internal static string Prepare(string installed, string localAppData, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(installed) || !Path.IsPathFullyQualified(localAppData))
            throw new IOException("The Firefox installation or local folder is unavailable.");
        string source = Path.GetDirectoryName(installed)!;
        string target = Path.Combine(localAppData, "Vesper", "TV Browser", "firefox.exe");
        string root = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(root);
        CheckDirectory(root);
        using var writer = new FileStream(Path.Combine(root, ".refresh"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var file in Directory.EnumerateFiles(source, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(source, file);
            if (!IsProgramFile(relative)) continue;
            string copy = Path.Combine(root, relative);
            var parent = root;
            foreach (var part in (Path.GetDirectoryName(relative) ?? "").Split(Path.DirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                parent = Path.Combine(parent, part);
                Directory.CreateDirectory(parent);
                CheckDirectory(parent);
            }

            // Do not run outdated code after the installed Firefox updates.
            if (File.Exists(copy))
            {
                if ((File.GetAttributes(copy) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Unexpected link in the TV Firefox folder.");
                if (SameContents(file, copy)) continue;
            }
            File.Copy(file, copy, overwrite: true);
            if (!SameContents(file, copy)) throw new IOException("Firefox changed during setup. Try again.");
        }
        if (!File.Exists(target) || !SameContents(installed, target))
            throw new IOException("Couldn’t prepare TV Firefox.");
        return target;
    }

    private static void CheckDirectory(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Unexpected folder link in the TV Firefox installation.");
    }

    private static bool IsProgramFile(string relative)
    {
        if (relative.Contains(Path.DirectorySeparatorChar))
            return relative.Split(Path.DirectorySeparatorChar)[0] is "browser" or "defaults" or "fonts"
                or "gmp-clearkey" or "installation_dir_layout" or "distribution";
        return Path.GetExtension(relative).ToLowerInvariant() is ".exe" or ".dll" or ".sig" or ".ja"
            or ".ini" or ".list" or ".xml" or ".manifest" || relative is "precomplete" or "removed-files";
    }

    private static bool SameContents(string first, string second)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        return a.Length == b.Length && SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
    }
}
