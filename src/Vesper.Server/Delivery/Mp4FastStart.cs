using System.Text;
using Microsoft.Win32.SafeHandles;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Vesper.Server;

/// <summary>
/// Presents [ftyp][moov][remaining boxes] instead of [ftyp][remaining boxes][moov].
/// Only the relocated movie index lives in memory. All following reads map back
/// to the original file at virtual offset minus Shift, including concurrent seeks.
/// </summary>
internal sealed class Mp4FastStart
{
    private const int MaxMovieBytes = 16 * 1024 * 1024;
    private readonly int _fileTypeLength;
    private readonly byte[] _movie;
    public long PrefixLength => _fileTypeLength + _movie.Length;
    public int Shift => _movie.Length;

    private Mp4FastStart(int fileTypeLength, byte[] movie)
    {
        _fileTypeLength = fileTypeLength;
        _movie = movie;
    }

    public async ValueTask<int> ReadPrefixAsync(SafeFileHandle file, Memory<byte> output, long offset, CancellationToken ct)
    {
        int count = (int)Math.Min(output.Length, PrefixLength - offset);
        int fromFile = (int)Math.Clamp(_fileTypeLength - offset, 0, count);
        if (fromFile > 0)
            await ReadExactlyAsync(file, output[..fromFile], offset, ct).ConfigureAwait(false);
        if (fromFile < count)
            _movie.AsMemory((int)offset + fromFile - _fileTypeLength, count - fromFile).CopyTo(output[fromFile..]);
        return count;
    }

    private static async ValueTask ReadExactlyAsync(SafeFileHandle file, Memory<byte> bytes, long offset, CancellationToken ct)
    {
        while (!bytes.IsEmpty)
        {
            int read = await RandomAccess.ReadAsync(file, bytes, offset, ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
            bytes = bytes[read..];
        }
    }

    public static async Task<Mp4FastStart?> TryCreateAsync(SafeFileHandle file, CancellationToken ct)
    {
        try
        {
            long length = RandomAccess.GetLength(file);
            var header = new byte[16];
            long position = 0, mediaStart = 0, mediaEnd = 0;
            int typeLength = 0;
            // Skip the media payload by size. Never scan for byte signatures.
            for (int box = 0; box < 32 && length - position >= 8; box++)
            {
                await ReadExactlyAsync(file, header.AsMemory(0, 8), position, ct).ConfigureAwait(false);
                int headerSize = 8;
                long size = ReadUInt32BigEndian(header);
                if (size == 1)
                {
                    if (length - position < 16) return null;
                    headerSize = 16;
                    await ReadExactlyAsync(file, header.AsMemory(8), position + 8, ct).ConfigureAwait(false);
                    size = ReadInt64BigEndian(header.AsSpan(8));
                }
                if (size < headerSize || size > length - position) return null;
                var name = Encoding.ASCII.GetString(header, 4, 4);
                if (box == 0 && name != "ftyp") return null;
                switch (name)
                {
                    case "ftyp" when box == 0 && size >= headerSize + 8 && size <= 4096 && size % 4 == 0:
                        typeLength = (int)size;
                        break;
                    case "free" or "skip":
                        break;
                    case "mdat" when mediaStart == 0 && size > headerSize:
                        mediaStart = position + headerSize;
                        mediaEnd = position + size;
                        break;
                    case "moov" when mediaStart != 0 && size == length - position && size <= MaxMovieBytes:
                        var movie = GC.AllocateUninitializedArray<byte>((int)size);
                        header.AsSpan(0, headerSize).CopyTo(movie);
                        await ReadExactlyAsync(file, movie.AsMemory(headerSize), position + headerSize, ct).ConfigureAwait(false);
                        var patch = new IndexPatch((ulong)mediaStart, (ulong)mediaEnd, (uint)size, ct);
                        return patch.Visit("moov", movie.AsSpan(headerSize)) ? new Mp4FastStart(typeLength, movie) : null;
                    default:
                        return null; // Already optimized, fragmented, multi-mdat or unknown layout.
                }
                position += size;
            }
        }
        catch (IOException) { ct.ThrowIfCancellationRequested(); }
        return null;
    }

    // A deliberately narrow ISO BMFF subset. An unsupported box or a bad offset
    // discards the entire private copy, including all earlier tracks' patches.
    private sealed class IndexPatch(ulong mediaStart, ulong mediaEnd, uint delta, CancellationToken ct)
    {
        private int _boxesLeft = 4096;

        public bool Visit(string parent, Span<byte> data)
        {
            var seen = new HashSet<string>();
            while (!data.IsEmpty)
            {
                if (--_boxesLeft < 0 || data.Length < 8) return false;
                int length = ReadInt32BigEndian(data);
                if (length < 8 || length > data.Length) return false;
                string type = Encoding.ASCII.GetString(data.Slice(4, 4));
                Span<byte> body = data[8..length];
                data = data[length..];
                if (type is "free" or "skip") continue;
                if (!seen.Add(type) && type != "trak") return false;
                bool valid = (parent, type) switch
                {
                    ("moov", "trak" or "udta") or ("trak", "mdia" or "edts" or "udta") or
                    ("mdia", "minf") or ("minf", "dinf" or "stbl") => Visit(type, body),
                    ("moov", "mvhd") => Header(body, 100),
                    ("trak", "tkhd") => Header(body, 84),
                    ("mdia", "mdhd") => Header(body, 24),
                    ("mdia" or "meta", "hdlr") => body.Length >= 24,
                    ("edts", "elst") => body.Length >= 8 && body[0] <= 1 && Table(body, body[0] == 1 ? 20 : 12),
                    ("minf", "vmhd") => body.Length == 12,
                    ("minf", "smhd") => body.Length == 8,
                    ("dinf", "dref") => LocalReference(body),
                    ("stbl", "stco" or "co64") => PatchOffsets(body, type == "co64" ? 8 : 4),
                    ("stbl", "stsd") => SampleDescription(body),
                    ("stbl", "stts" or "ctts") => Table(body, 8),
                    ("stbl", "stsc") => Table(body, 12),
                    ("stbl", "stss") => Table(body, 4),
                    ("stbl", "stsz") => body.Length >= 12 && (ReadUInt32BigEndian(body[4..]) == 0
                        ? Table(body[4..], 4) : body.Length == 12),
                    ("stbl", "sgpd" or "sbgp") => body.Length >= 12 && body.Slice(4, 4).SequenceEqual("roll"u8),
                    ("udta", "meta") => body.Length >= 4 && ReadUInt32BigEndian(body) == 0 && Visit("meta", body[4..]),
                    ("meta", "ilst" or "keys") => true,
                    // Whitelist decoder configuration only. No protected entries
                    // (encv, enca, sinf), auxiliary offsets or movie fragments.
                    ("sample", "avcC" or "hvcC" or "av1C" or "vpcC" or "esds" or "dac3" or "dec3" or
                        "dOps" or "btrt" or "pasp" or "colr" or "clap" or "fiel" or "chan") => true,
                    _ => false
                };
                if (!valid) return false;
            }
            return parent switch
            {
                "moov" => seen.Contains("mvhd") && seen.Contains("trak"),
                "trak" => seen.Contains("tkhd") && seen.Contains("mdia"),
                "mdia" => seen.Contains("mdhd") && seen.Contains("hdlr") && seen.Contains("minf"),
                "minf" => seen.Contains("dinf") && seen.Contains("stbl") && (seen.Contains("vmhd") ^ seen.Contains("smhd")),
                "dinf" => seen.Contains("dref"),
                "edts" => seen.Contains("elst"),
                "stbl" => seen.Contains("stsd") && seen.Contains("stts") && seen.Contains("stsc") &&
                    seen.Contains("stsz") && (seen.Contains("stco") ^ seen.Contains("co64")),
                _ => true
            };
        }

        private static bool Header(ReadOnlySpan<byte> body, int size) =>
            body.Length > 0 && body[0] <= 1 && body.Length == size + 12 * body[0];

        // Version zero, one self-contained URL entry. No external files.
        private static bool LocalReference(ReadOnlySpan<byte> body) =>
            body.Length == 20 && ReadUInt32BigEndian(body) == 0 && ReadUInt32BigEndian(body[4..]) == 1 &&
            ReadUInt32BigEndian(body[8..]) == 12 && body.Slice(12, 4).SequenceEqual("url "u8) &&
            ReadUInt32BigEndian(body[16..]) == 1;

        private static bool Table(ReadOnlySpan<byte> body, int width) =>
            body.Length >= 8 && (body.Length - 8) % width == 0 &&
            ReadUInt32BigEndian(body[4..]) == (body.Length - 8) / width;

        private bool SampleDescription(Span<byte> body)
        {
            if (body.Length < 24 || ReadUInt32BigEndian(body) != 0 || ReadUInt32BigEndian(body[4..]) != 1 ||
                ReadInt32BigEndian(body[8..]) != body.Length - 8 || ReadUInt16BigEndian(body[22..]) != 1) return false;
            int fixedBytes = Encoding.ASCII.GetString(body.Slice(12, 4)) switch
            {
                "avc1" or "avc3" or "hev1" or "hvc1" or "av01" or "vp09" or "mp4v" => 78,
                "mp4a" or "ac-3" or "ec-3" or "Opus" => 28,
                _ => 0
            };
            return fixedBytes != 0 && body.Length > 16 + fixedBytes && Visit("sample", body[(16 + fixedBytes)..]);
        }

        private bool PatchOffsets(Span<byte> body, int width)
        {
            if (!Table(body, width) || body.Length == 8 || ReadUInt32BigEndian(body) != 0) return false;
            for (int i = 8; i < body.Length; i += width)
            {
                if ((i & 65535) == 8) ct.ThrowIfCancellationRequested();
                var field = body[i..];
                ulong original = width == 4 ? ReadUInt32BigEndian(field) : ReadUInt64BigEndian(field);
                if (original < mediaStart || original >= mediaEnd) return false;
                // mediaEnd + delta is bounded by the original file size.
                ulong shifted = original + delta;
                if (width == 8) WriteUInt64BigEndian(field, shifted);
                else if (shifted <= uint.MaxValue) WriteUInt32BigEndian(field, (uint)shifted);
                else return false;
            }
            return true;
        }
    }
}
