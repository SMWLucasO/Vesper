using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Vesper.Cast;

// Cast v2: big-endian size followed by a CastMessage protobuf. Only the UTF-8
// payload is relevant to the Default Media Receiver and the heartbeat.
internal sealed record CastFrame(string Source, string Destination, string Namespace, JsonElement Body)
{
    private const int MaxFrameSize = 64 * 1024;

    internal static ReadOnlyMemory<byte> Encode(string from, string to, string ns, object body)
    {
        using var buffer = new MemoryStream(512);
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write(0); // reserve the length
        writer.Write((byte)8);
        writer.Write((byte)0); // CASTV2_1_0
        WriteString(2, from);
        WriteString(3, to);
        WriteString(4, ns);
        writer.Write((byte)40);
        writer.Write((byte)0); // STRING
        WriteString(6, JsonSerializer.Serialize(body));
        int size = checked((int)buffer.Length);
        if (size - 4 > MaxFrameSize)
            throw new InvalidDataException("This URL or title is too long for Google Cast.");
        var result = buffer.GetBuffer().AsMemory(0, size);
        BinaryPrimitives.WriteInt32BigEndian(result.Span, size - 4);
        return result;

        void WriteString(int field, string value)
        {
            writer.Write((byte)((field << 3) | 2));
            writer.Write(value); // BinaryWriter prefixes UTF-8 with a 7-bit encoded byte count
        }
    }

    internal static async Task<CastFrame> ReadAsync(Stream stream, CancellationToken ct)
    {
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, ct).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length is <= 0 or > MaxFrameSize)
            throw new InvalidDataException("Invalid Google Cast frame length.");
        byte[] buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        using var input = new MemoryStream(buffer);
        using var reader = new BinaryReader(input, Encoding.UTF8);
        string source = "", destination = "", ns = "";
        JsonElement payload = default;
        while (input.Position < input.Length)
        {
            int tag = reader.Read7BitEncodedInt();
            switch (tag & 7)
            {
                case 0:
                    reader.Read7BitEncodedInt64();
                    break;
                case 2:
                    int count = reader.Read7BitEncodedInt();
                    if (count < 0 || count > input.Length - input.Position)
                        throw new InvalidDataException("Invalid Google Cast field length.");
                    var value = buffer.AsSpan((int)input.Position, count);
                    switch (tag >> 3)
                    {
                        case 2: source = Encoding.UTF8.GetString(value); break;
                        case 3: destination = Encoding.UTF8.GetString(value); break;
                        case 4: ns = Encoding.UTF8.GetString(value); break;
                        case 6: payload = JsonSerializer.Deserialize<JsonElement>(value); break;
                    }
                    input.Position += count;
                    break;
                case 1: input.Position += 8; break;
                case 5: input.Position += 4; break;
                default: throw new InvalidDataException("Unsupported Google Cast field type.");
            }
        }
        if (input.Position != input.Length)
            throw new InvalidDataException("Truncated Google Cast frame.");
        return new(source, destination, ns, payload);
    }
}
