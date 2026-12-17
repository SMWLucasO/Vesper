using System.Net;
using System.Net.Http.Headers;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Vesper.Server.Tests;

public sealed class Mp4FastStartTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"FastStart-{Guid.NewGuid():N}.mp4");
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseProxy = false });
    private static readonly byte[] Ftyp = Box("ftyp", "isom"u8.ToArray(), U32(512), "isomiso2"u8.ToArray());
    private static readonly byte[] Gap = Box("free");

    public void Dispose()
    {
        _client.Dispose();
        File.Delete(_path);
    }

    private Task<MediaServer> StartAsync(bool enabled = true, string contentType = "video/mp4") =>
        MediaServer.StartAsync(_path, contentType, IPAddress.Loopback, IPAddress.Loopback, fastStart: enabled);

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 180_000)]
    public async Task RelocatesBothTracksWithoutEditingFileAndServesIndependentRanges(bool largeSize, int padding)
    {
        byte[] payload = new byte[380_000];
        new Random(231).NextBytes(payload);
        var mdat = largeSize ? Join(U32(1), "mdat"u8.ToArray(), U64((ulong)payload.Length + 16), payload) : Box("mdat", payload);
        uint start = (uint)(Ftyp.Length + Gap.Length + (largeSize ? 16 : 8));
        var oldMovie = Movie(start, padding);
        var original = Join(Ftyp, Gap, mdat, oldMovie);
        var newMovie = Movie(start + (uint)oldMovie.Length, padding);
        var expected = Join(Ftyp, newMovie, Gap, mdat);
        await File.WriteAllBytesAsync(_path, original);
        await using var server = await StartAsync();
        using var head = await _client.SendAsync(new(HttpMethod.Head, server.Url));
        Assert.Equal(expected.Length, head.Content.Headers.ContentLength);
        Assert.Equal(0, server.BytesSent);
        int split = Ftyp.Length + newMovie.Length;
        var ranges = new (int Offset, int Size)[]
        {
            (0, 1), (Ftyp.Length - 1, 5), (Ftyp.Length, 200), (0, split + 21), (split - 1, 32),
            (split, 100), (split + 150, 260_000), (expected.Length - 57, 57)
        };
        await Task.WhenAll(ranges.Select(async r =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
            int end = r.Offset + r.Size;
            request.Headers.Range = end == expected.Length ? new RangeHeaderValue(null, r.Size) : new RangeHeaderValue(r.Offset, end - 1);
            using var response = await _client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal($"bytes {r.Offset}-{end - 1}/{expected.Length}", response.Content.Headers.ContentRange?.ToString());
            Assert.Equal(expected[r.Offset..end], await response.Content.ReadAsByteArrayAsync());
        }));
        Assert.Equal(expected, await _client.GetByteArrayAsync(server.Url));
        Assert.Equal(expected.Length + ranges.Sum(r => r.Size), server.BytesSent);
        Assert.Equal(original, await File.ReadAllBytesAsync(_path));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("different-type")]
    [InlineData("optimized")]
    [InlineData("trailing-box")]
    [InlineData("extra-mdat")]
    [InlineData("truncated")]
    [InlineData("fragment")]
    [InlineData("mvex")]
    [InlineData("pssh")]
    [InlineData("senc")]
    [InlineData("protected-entry")]
    [InlineData("external-reference")]
    [InlineData("offset-before-media")]
    [InlineData("offset-after-media")]
    [InlineData("bad-second-track")]
    [InlineData("overflow-co64")]
    [InlineData("bad-box-length")]
    [InlineData("unbounded")]
    [InlineData("huge-size")]
    [InlineData("too-many-boxes")]
    public async Task FallsBackByteForByteForUnsupportedOrUnsafeInput(string scenario)
    {
        var mdat = Box("mdat", new byte[100]);
        uint start = (uint)(Ftyp.Length + Gap.Length + 8);
        var movie = Movie(start, 0, scenario);
        var original = scenario switch
        {
            "optimized" => Join(Ftyp, movie, Gap, mdat),
            "trailing-box" => Join(Ftyp, Gap, mdat, movie, Gap),
            "extra-mdat" => Join(Ftyp, Gap, mdat, mdat, movie),
            "truncated" => Join(Ftyp, Gap, mdat, movie[..^1]),
            "fragment" => Join(Ftyp, Gap, mdat, Box("moof"), movie),
            "unbounded" => Join(Ftyp, Gap, mdat, U32(0), movie[4..]),
            "huge-size" => Join(Ftyp, U32(1), "mdat"u8.ToArray(), U64(ulong.MaxValue), movie),
            "too-many-boxes" => Join(Ftyp, Gap, mdat, Join(Enumerable.Repeat(Gap, 32).ToArray()), movie),
            _ => Join(Ftyp, Gap, mdat, movie)
        };
        await File.WriteAllBytesAsync(_path, original);
        await using var server = await StartAsync(scenario != "disabled", scenario == "different-type" ? "video/webm" : "video/mp4");
        Assert.Equal(original, await _client.GetByteArrayAsync(server.Url));
    }

    [Fact]
    public async Task OverSizeIndexIsSkipped()
    {
        const int padding = 16 << 20;
        var movie = Movie((uint)(Ftyp.Length + Gap.Length + 8), 0);
        WriteInt32BigEndian(movie, movie.Length + padding);
        WriteInt32BigEndian(movie.AsSpan(^8), padding + 8); // extend final free box
        var original = Join(Ftyp, Gap, Box("mdat", new byte[100]), movie);
        await using (var file = File.Create(_path))
        {
            await file.WriteAsync(original);
            file.SetLength(original.Length + padding);
        }
        await using var server = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
        request.Headers.Range = new RangeHeaderValue(0, 63);
        using var response = await _client.SendAsync(request);
        Assert.Equal(original[..64], await response.Content.ReadAsByteArrayAsync());
    }

    private static byte[] Movie(uint start, int padding, string scenario = "")
    {
        var videoOffset = scenario switch
        {
            "offset-before-media" => start - 1,
            "offset-after-media" => start + 100,
            _ => start
        };
        var video = Box("stco", U32(0), U32(2), U32(videoOffset), U32(start + 24));
        var audio = Box("co64", U32(0), U32(scenario == "bad-second-track" ? 9u : 2u), U64(start + 12),
            U64(scenario == "overflow-co64" ? ulong.MaxValue : start + 36));
        var extra = scenario switch
        {
            "bad-box-length" => Join(U32(7), "free"u8.ToArray()),
            "mvex" or "pssh" => Box(scenario),
            _ => Box("free", new byte[padding])
        };
        return Box("moov", Box("mvhd", new byte[100]), Track(true, video), Track(false, audio), extra);

        byte[] Track(bool visual, byte[] table)
        {
            var url = Box("url ", U32(scenario == "external-reference" ? 0u : 1u));
            var dinf = Box("dinf", Box("dref", U32(0), U32(1), url));
            var entry = new byte[visual ? 78 : 28];
            entry[7] = 1;
            string codec = visual ? "avc1" : scenario == "protected-entry" ? "enca" : "mp4a";
            var sample = Box(codec, entry, Box(visual ? "avcC" : "esds", new byte[12]));
            var stbl = Box("stbl", Box("stsd", U32(0), U32(1), sample),
                Box("stts", U32(0), U32(1), U32(2), U32(10)),
                Box("stsc", U32(0), U32(1), U32(1), U32(1), U32(1)),
                Box("stsz", U32(0), U32(12), U32(2)), table,
                scenario == "senc" ? Box("senc") : []);
            var media = Box("minf", visual ? Box("vmhd", new byte[12]) : Box("smhd", new byte[8]), dinf, stbl);
            return Box("trak", Box("tkhd", new byte[84]),
                Box("mdia", Box("mdhd", new byte[24]), Box("hdlr", new byte[24]), media));
        }
    }

    private static byte[] Box(string type, params byte[][] contents) =>
        Join(U32((uint)(8 + contents.Sum(x => x.Length))), Encoding.ASCII.GetBytes(type), Join(contents));

    private static byte[] Join(params byte[][] arrays)
    {
        byte[] result = new byte[arrays.Sum(a => a.Length)];
        int position = 0;
        foreach (var array in arrays)
        {
            array.CopyTo(result, position);
            position += array.Length;
        }
        return result;
    }

    private static byte[] U32(uint value)
    {
        var result = new byte[4];
        WriteUInt32BigEndian(result, value);
        return result;
    }

    private static byte[] U64(ulong value)
    {
        var result = new byte[8];
        WriteUInt64BigEndian(result, value);
        return result;
    }
}
