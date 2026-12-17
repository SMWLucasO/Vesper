using System.IO;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

/// <summary>Keep the current selection in memory. Persist it only once the receiver accepts playback.</summary>
internal sealed class ReceiverPreference(string? path)
{
    public ReceiverId? Selected { get; set; }

    public void Load()
    {
        if (Selected.HasValue || path is null) return;
        try
        {
            if (File.ReadAllText(path).Trim().Split('/') is [var kind, var address] &&
                Enum.TryParse<ReceiverKind>(kind, out var protocol) && Enum.IsDefined(protocol) &&
                Network.TryParseLocal(address, out var ip))
                Selected = new ReceiverId(protocol, ip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Discovery also works before the first successful connection.
        }
    }

    public void Remember(ReceiverId receiver)
    {
        Selected = receiver;
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, $"{receiver.Kind}/{receiver.Address}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only profile should not end playback.
        }
    }
}
