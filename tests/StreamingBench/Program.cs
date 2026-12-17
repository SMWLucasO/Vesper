using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Vesper.Server;

// Explicit opt-in stress checks. Only loopback receivers are used.
const int MiB = 1 << 20;
const long length = 5120L * MiB + 12345;
if (args is ["--direct", var original])
{
    await ProgressiveBench.CheckDirectAsync(original);
    return;
}
if (args is ["--movie", var feature])
{
    await ProgressiveBench.CheckMovieAsync(feature);
    return;
}
if (args is ["--progressive", var testClip])
{
    await ProgressiveBench.RunAsync(testClip);
    return;
}
if (args is not ["--5gb"])
{
    Console.WriteLine("Run with --5gb to write, stream, verify and delete a 5 GiB temporary file.");
    Console.WriteLine("Use --direct <path> to verify the original audio and video through the local server.");
    Console.WriteLine("Use --progressive <path> with a local synthetic video of at least two minutes.");
    Console.WriteLine("Use --movie <path> with a local film longer than one hour to decode the entire stream.");
    return;
}

string path = Path.Combine(Path.GetTempPath(), $"Vesper-{Guid.NewGuid():N}.mkv");
var block = new byte[MiB];
new Random(27).NextBytes(block);
try
{
    var timer = Stopwatch.StartNew();
    await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
        FileOptions.Asynchronous | FileOptions.SequentialScan))
    {
        for (long offset = 0; offset < length; offset += MiB)
        {
            BitConverter.TryWriteBytes(block, offset);
            await output.WriteAsync(block.AsMemory(0, (int)Math.Min(length - offset, MiB)));
        }
        output.Flush(true);
    }
    Console.WriteLine($"Wrote {length:N0} bytes in {timer.Elapsed.TotalSeconds:F2}s");
    timer.Restart();
    await using var server = await MediaServer.StartAsync(path, "video/x-matroska", IPAddress.Loopback, IPAddress.Loopback);
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
    using var response = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead);
    response.EnsureSuccessStatusCode();
    if (response.Content.Headers.ContentLength != length) throw new InvalidDataException("Incorrect length");
    await using var stream = await response.Content.ReadAsStreamAsync();
    var buffer = new byte[MiB];
    await stream.ReadExactlyAsync(buffer.AsMemory(0, 1));
    Console.WriteLine($"Cold startup through first byte {timer.Elapsed.TotalMilliseconds:F1} ms");
    await Task.Delay(750);
    long ahead = server.BytesSent;
    Console.WriteLine($"Server bytes queued after paused reader (including TCP buffers) {ahead / (double)MiB:F1} MiB");
    if (ahead < 8 * MiB || ahead > 64 * MiB) throw new InvalidDataException("Unexpected backpressure");

    long seekStart = 4500L * MiB;
    using (var seek = new HttpRequestMessage(HttpMethod.Get, server.Url))
    {
        seek.Headers.Range = new RangeHeaderValue(seekStart, seekStart + MiB - 1);
        using var result = await client.SendAsync(seek);
        BitConverter.TryWriteBytes(block, seekStart);
        var copy = await result.Content.ReadAsByteArrayAsync();
        if (result.StatusCode != HttpStatusCode.PartialContent || !copy.AsSpan().SequenceEqual(block))
            throw new InvalidDataException("Parallel seek mismatch");
    }

    timer.Restart();
    for (long offset = 0; offset < length; offset += MiB)
    {
        int count = (int)Math.Min(length - offset, MiB);
        int start = offset == 0 ? 1 : 0;
        await stream.ReadExactlyAsync(buffer.AsMemory(start, count - start));
        BitConverter.TryWriteBytes(block, offset);
        if (!buffer.AsSpan(0, count).SequenceEqual(block.AsSpan(0, count)))
            throw new InvalidDataException($"Mismatch at {offset}");
    }
    if (await stream.ReadAsync(buffer) != 0 || server.BytesSent != length + MiB) throw new InvalidDataException("Incorrect EOF");
    Console.WriteLine($"Verified all bytes after stall and parallel seek. {timer.Elapsed.TotalSeconds:F2} s, " +
        $"{length * 8 / timer.Elapsed.TotalSeconds / 1e6:F0} Mbps over loopback including comparison, " +
        $"{Process.GetCurrentProcess().PeakWorkingSet64 / MiB} MiB peak process working set.");
}
finally { File.Delete(path); }
