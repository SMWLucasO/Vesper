using Vesper.Player;
using System.Diagnostics;
using System.IO;

namespace Vesper;

/// <summary>Firefox shares playback across windows in a profile. An explicit,
/// separate profile gives the TV its own process tree and keeps normal tabs local.</summary>
internal static class TvFirefox
{
    private static readonly string? Executable = new[] { Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
        .Select(Environment.GetFolderPath)
        .Where(Path.IsPathFullyQualified)
        .Select(folder => Path.Combine(folder, "Mozilla Firefox", "firefox.exe"))
        .FirstOrDefault(File.Exists);

    internal static bool Available => Executable != null;

    internal static ProcessStartInfo StartInfo(string executable, string localAppData)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(localAppData))
            throw new IOException("Firefox or the local profile folder is unavailable.");
        string profile = Path.Combine(localAppData, "Vesper", "Firefox-TV");
        return new(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            ArgumentList = { "-profile", profile, "-new-window", "about:blank" }
        };
    }

    internal static async Task<bool> OpenAsync(CancellationToken ct)
    {
        string installed = Executable ?? throw new IOException("Firefox is unavailable.");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        bool isolated = TvAudioOutput.Find() != null;
        string profile = Path.Combine(local, "Vesper", "Firefox-TV");
        Directory.CreateDirectory(profile);
        string executable = installed;
        if (isolated)
        {
            if (ProfileBusy(profile))
                throw new IOException("TV Firefox is already open. Close only its window before reopening it here.");
            try { executable = await Task.Run(() => TvFirefoxRuntime.Prepare(installed, local, ct), ct); }
            catch (IOException ex) { throw new IOException("Couldn’t refresh TV Firefox. Check free space and close TV Firefox.", ex); }
        }
        ct.ThrowIfCancellationRequested();
        using var browser = Process.Start(StartInfo(executable, local)) ?? throw new IOException("Firefox didn't open.");
        return isolated;
    }

    private static bool ProfileBusy(string profile)
    {
        string file = Path.Combine(profile, "parent.lock");
        if (!File.Exists(file)) return false;
        try
        {
            using var check = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
    }
}
