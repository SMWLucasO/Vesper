using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Vesper.Core;

namespace Vesper.Dlna;

/// <summary>Master volume and mute on the selected renderer's own UPnP RenderingControl service.</summary>
public static class TvAudio
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";

    public static bool IsSupported(Receiver receiver) =>
        receiver is
        {
            Kind: ReceiverKind.Dlna, Address: not null, Endpoint: not null,
            RenderingControl: { ServiceType: not null, Endpoint: not null } service
        }
        && (receiver.ServiceType is null || Upnp.IsTransport(receiver.ServiceType))
        && Upnp.IsDeviceUrl(receiver.Endpoint, receiver.Address)
        && Upnp.IsRenderingControl(service.ServiceType) && Upnp.IsDeviceUrl(service.Endpoint, receiver.Address)
        && service.Endpoint.Port > 0 && service.Endpoint.Fragment.Length == 0;

    public static async Task<int> GetVolumeAsync(Receiver receiver, CancellationToken ct)
    {
        var result = await InvokeAsync(receiver, "GetVolume", ct).ConfigureAwait(false);
        return int.TryParse(Output(result, "CurrentVolume"), NumberStyles.None, CultureInfo.InvariantCulture,
            out int volume) && volume is >= 0 and <= 100
            ? volume : throw new InvalidDataException("The TV returned an invalid volume.");
    }

    public static async Task<bool> GetMuteAsync(Receiver receiver, CancellationToken ct)
    {
        var result = await InvokeAsync(receiver, "GetMute", ct).ConfigureAwait(false);
        return Output(result, "CurrentMute").ToLowerInvariant() switch
        {
            "1" or "true" or "yes" => true,
            "0" or "false" or "no" => false,
            _ => throw new InvalidDataException("The TV returned an invalid mute setting.")
        };
    }

    public static Task SetVolumeAsync(Receiver receiver, int volume, CancellationToken ct)
    {
        if (volume is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(volume));
        return InvokeAsync(receiver, "SetVolume", ct, new XElement("DesiredVolume", volume));
    }

    public static Task SetMuteAsync(Receiver receiver, bool mute, CancellationToken ct) =>
        InvokeAsync(receiver, "SetMute", ct, new XElement("DesiredMute", mute ? 1 : 0));

    private static string Output(XElement result, string name)
    {
        if (result.Elements().Where(e => e.Name.LocalName == name).Take(2).ToArray() is not [var field]
            || field.HasElements || (field.Name.Namespace != XNamespace.None && field.Name.Namespace != result.Name.Namespace))
            throw new InvalidDataException($"The TV returned an unexpected {name} field.");
        return field.Value.Trim();
    }

    private static async Task<XElement> InvokeAsync(Receiver receiver, string action, CancellationToken ct,
        params XElement[] args)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsSupported(receiver)) throw new NotSupportedException("This TV has no supported DLNA audio controls.");
        var service = receiver.RenderingControl!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(2500));
        try
        {
            // A lost response can mean a setter already succeeded. Never replay it.
            using var request = Upnp.SoapRequest(service.Endpoint, service.ServiceType, action,
                [new XElement("InstanceID", 0), new XElement("Channel", "Master"), .. args]);
            using var response = await Upnp.Http.SendAsync(request, limit.Token).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            XElement? reply = null;
            try
            {
                var envelope = Upnp.ReadXml(stream).Root;
                if (envelope?.Name == Soap + "Envelope" && envelope.Elements(Soap + "Body").Take(2).ToArray() is [var body]
                    && body.Elements().Take(2).ToArray() is [var result])
                    reply = result;
            }
            catch (XmlException ex)
            {
                response.EnsureSuccessStatusCode();
                throw new InvalidDataException($"The TV sent an invalid reply to {action}.", ex);
            }
            limit.Token.ThrowIfCancellationRequested();
            if (reply?.Name == Soap + "Fault")
            {
                var fault = reply.Descendants().FirstOrDefault(e => e.Name.LocalName == "UPnPError");
                string code = int.TryParse(fault?.Field("errorCode"), out int n) ? $" (DLNA {n})" : "";
                throw new InvalidOperationException($"The TV rejected {action}{code}.");
            }
            response.EnsureSuccessStatusCode();
            if (reply?.Name != XName.Get(action + "Response", service.ServiceType))
                throw new InvalidDataException($"The TV sent an unexpected reply to {action}.");
            return reply;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The TV did not respond to the audio command in time.", ex);
        }
    }
}
