using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace Vesper.Server;

/// <summary>
/// A private directory populated by a single encoder. FFmpeg publishes each file by
/// renaming a temporary file, so an open segment is always immutable and complete.
/// </summary>
public sealed class SegmentedVideo(string folder, Task completion, bool adaptive = false, bool live = false)
{
    public static ReadOnlySpan<int> AdaptiveRatesKbps => [2000, 4500, 10000];
    internal bool IsAdaptive => adaptive;
    internal bool IsLive { get; } = live && adaptive
        ? throw new ArgumentException("Live capture uses a single video stream.", nameof(adaptive)) : live;
    public const string Playlist = "video.m3u8";
    public const string SegmentPattern = "part%08d.ts";
    public const string PlaylistType = "application/vnd.apple.mpegurl";
    public const string TransportType = "video/mp2t";
    private string VariantFolder(int variant) => adaptive
        ? Path.Combine(folder, variant.ToString(CultureInfo.InvariantCulture)) : folder;
    internal string PlaylistPath => Path.Combine(VariantFolder(0), Playlist);
    internal string SegmentPath(int index, int variant = 0) =>
        Path.Combine(VariantFolder(variant), FormattableString.Invariant($"part{index:D8}.ts"));

    // Never combine a client-supplied filename with the scratch directory. The two
    // endpoints are the playlist and the exact fixed-width part names we generate.
    internal static bool TryParsePart(ReadOnlySpan<char> name, out int index)
    {
        index = 0;
        return name.Length == 15 && name.StartsWith("part", StringComparison.Ordinal)
            && name.EndsWith(".ts", StringComparison.Ordinal)
            && int.TryParse(name.Slice(4, 8), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    public async Task WaitForBufferAsync(bool useHls, CancellationToken ct)
    {
        int hlsParts = IsLive ? 3 : 4;
        if (IsLive && !useHls)
        {
            if (await OpenLivePartAsync(0, TimeSpan.FromSeconds(20), ct) is not { } first)
                throw new IOException("Screen capture ended before producing any video.");
            first.Handle.Dispose();
            return;
        }
        if (!IsLive)
        {
            // A continuous movie needs two files, or one if it already finished.
            await WaitForPartAsync(useHls ? hlsParts - 1 : 1, ct);
            if (!HasData(SegmentPath(0)))
                throw new IOException("The encoder produced no video. Try Smaller MP4 or Direct play.");
            if (!useHls) return;
        }

        // FFmpeg renames the .ts file *before* replacing the playlist. Wait
        // for the handoff so Cast gets the advertised startup window in full.
        var clock = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(IsLive ? 20 : 10);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool finished = completion.IsCompleted;
            if (finished) await completion.ConfigureAwait(false);
            try
            {
                if (PlaylistReady(hlsParts, finished)) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                clock.Elapsed < (finished ? TimeSpan.FromSeconds(1) : timeout))
            {
                // A concurrent Windows rename can briefly prevent opening this path.
                await Task.Delay(50, ct).ConfigureAwait(false);
                continue;
            }
            if (finished || clock.Elapsed >= timeout)
                throw new IOException(IsLive ? "Screen capture didn't publish a playable live playlist."
                    : "The encoder didn’t publish a usable video playlist. Try Smaller MP4 or Direct play.");
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    private bool PlaylistReady(int required, bool finished)
    {
        // Keep this snapshot open only for the first few lines. File.ReadLines
        // would deny delete sharing and can block the encoder's next rename.
        using var file = new FileStream(PlaylistPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        int? next = IsLive ? null : 0;
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            var entry = line.AsSpan().Trim();
            if (entry.SequenceEqual("#EXT-X-ENDLIST")) return !IsLive && finished && count > 0;
            if (entry.IsEmpty || entry[0] == '#') continue;
            if (!TryParsePart(entry, out int index) || (next.HasValue && index != next)
                || !HasData(SegmentPath(index)))
                return false;
            next = index + 1;
            if (++count == required) return true;
        }
        return false;
    }

    private static bool HasData(string path) => new FileInfo(path) is { Exists: true, Length: > 0 };

    internal static SafeFileHandle OpenPart(string path) => File.OpenHandle(path,
        FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal async ValueTask<(int Index, SafeFileHandle Handle)?> OpenNextAsync(int next, int variant, CancellationToken ct)
    {
        if (IsLive) return await OpenLivePartAsync(next, TimeSpan.FromSeconds(10), ct);
        if (!await WaitForPartAsync(next, ct)) return null;
        return (next, OpenPart(SegmentPath(next, variant)));
    }

    private async ValueTask<(int Index, SafeFileHandle Handle)?> OpenLivePartAsync(
        int next, TimeSpan timeout, CancellationToken ct)
    {
        // The live folder holds only the encoder's rolling window plus its deletion grace period.
        // Use the newest complete file on every reconnect and after network backpressure.
        var directory = new DirectoryInfo(folder);
        var expected = SegmentPath(next);
        var clock = Stopwatch.StartNew();
        var scanAt = TimeSpan.Zero;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool finished = completion.IsCompleted;
            if (finished) await completion.ConfigureAwait(false);
            try
            {
                // Poll a single path between publications. Rescan periodically even when
                // that path is missing because the encoder may already have expired it.
                if (finished || next == 0 || clock.Elapsed >= scanAt || File.Exists(expected))
                {
                    scanAt = clock.Elapsed + TimeSpan.FromMilliseconds(250);
                    int newest = next - 1;
                    foreach (var part in directory.EnumerateFiles("part????????.ts"))
                        if (TryParsePart(part.Name, out int index) && index > newest && part.Length > 0)
                            newest = index;
                    if (newest >= next) return (newest, OpenPart(SegmentPath(newest)));
                    if (finished) return null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                clock.Elapsed < (finished ? TimeSpan.FromSeconds(1) : timeout))
            {
                // A rename or deletion raced the scan. Use a fresh snapshot on the next try.
                scanAt = TimeSpan.Zero;
            }
            if (clock.Elapsed >= timeout) throw new IOException("Screen capture stopped producing video.");
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
    }

    internal async Task<bool> WaitForPartAsync(int index, CancellationToken ct)
    {
        // A switch is safe only when the encoder has published the entire set
        // of independently decodable, time-aligned segments for this index.
        int variants = adaptive ? AdaptiveRatesKbps.Length : 1;
        int ready = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool finished = completion.IsCompleted;
            if (finished) await completion.ConfigureAwait(false);
            while (ready < variants && HasData(SegmentPath(index, ready))) ready++;
            if (ready == variants) return true;
            if (finished)
            {
                for (int i = ready + 1; i < variants; i++)
                    if (HasData(SegmentPath(index, i))) ready++;
                if (ready > 0) throw new IOException("The encoder produced misaligned video segments.");
                return false;
            }
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }
}
