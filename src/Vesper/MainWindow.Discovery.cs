using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private string? preferred;
    private readonly string? preferencePath;

    private static string DeviceKey(Receiver tv) => $"{tv.Kind}/{tv.Address}";
    private static int Priority(Receiver tv)
    {
        if (tv.Kind == ReceiverKind.Dlna && (tv.Name.Contains("hisense", StringComparison.OrdinalIgnoreCase)
            || tv.Name.Contains("vidaa", StringComparison.OrdinalIgnoreCase))) return 0;
        return tv.Kind == ReceiverKind.Dlna ? 1 : 2;
    }

    private void Remember(Receiver tv)
    {
        preferred = DeviceKey(tv);
        if (preferencePath == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(preferencePath)!);
            File.WriteAllText(preferencePath, preferred);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async void Rescan(object sender, RoutedEventArgs e) => await ScanAsync();

    internal async Task ScanAsync(IPAddress? manual = null)
    {
        if (!ScanButton.IsEnabled || closing || Busy) return;
        if (manual == null)
        {
            if (preferred == null && preferencePath != null)
            {
                try { preferred = File.ReadAllText(preferencePath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Devices.Items.Clear();
        }
        Empty.Visibility = Devices.Items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = "Looking for TVs…";
        EmptyDetail.Text = "Searching your local network.";
        ScanText.Text = "Scanning…";
        ScanButton.IsEnabled = false;
        ManualButton.IsEnabled = false;
        var found = new HashSet<string>();
        var ct = lifetime.Token;
        void Report(Receiver receiver)
        {
            Dispatcher.Invoke(() =>
            {
                if (closing || !found.Add(DeviceKey(receiver))) return;
                var current = Devices.Items.Cast<Receiver>().FirstOrDefault(d => DeviceKey(d) == DeviceKey(receiver));
                if (current == null)
                {
                    var index = Devices.Items.Cast<Receiver>().Count(d => Priority(d) <= Priority(receiver));
                    Devices.Items.Insert(index, receiver);
                }
                Empty.Visibility = Visibility.Collapsed;
                if (!Busy && (manual != null || Devices.SelectedIndex < 0 ||
                    (!userSelected && DeviceKey(receiver) == preferred)))
                    Devices.SelectedItem = current ?? receiver;
            });
        }

        async Task QueryAsync(IReceiverProvider provider, IPAddress? address)
        {
            try
            {
                if (address == null) await provider.DiscoverAsync(Report, ct);
                else if (await provider.FindAsync(address, ct) is Receiver receiver) Report(receiver);
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException
                or System.Net.NetworkInformation.NetworkInformationException)
            { }
        }

        try
        {
            var queries = providers.Select(p => Task.Run(() => QueryAsync(p, manual))).ToList();
            // Validate the last DLNA address directly too. Multicast often misses
            // a receiver on Wi-Fi, especially immediately after wake-up.
            if (manual == null && preferred?.Trim().Split('/') is ["Dlna", var last] &&
                Network.TryParseLocal(last, out var saved) &&
                providers.FirstOrDefault(p => p.Kind == ReceiverKind.Dlna) is { } dlna)
                queries.Add(Task.Run(() => QueryAsync(dlna, saved)));
            await Task.WhenAll(queries);
            if (closing || Busy) return;
            if (found.Count == 0)
            {
                EmptyTitle.Text = "No TVs found";
                EmptyDetail.Text = "Enable Content Sharing on your TV, then select Rescan.";
                if (manual != null) Warn($"No compatible receiver responded at {manual}.");
            }
            else if (manual == null && !userSelected)
            {
                Devices.SelectedItem = Devices.Items.Cast<Receiver>().FirstOrDefault(d => DeviceKey(d) == preferred) ?? Devices.Items[0];
            }
        }
        catch (Exception ex) { if (!closing) Warn(ex.Message); }
        finally
        {
            ScanButton.IsEnabled = true;
            ManualButton.IsEnabled = true;
            ScanText.Text = "Rescan";
            userSelected = false;
            RefreshPlay();
        }
    }

    private bool userSelected;
    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        tvAudio.Disconnect();
        CloseSound();
        if (Devices.SelectedItem is Receiver selected && (Devices.IsKeyboardFocusWithin || Devices.IsMouseOver))
        {
            userSelected = true;
            preferred = DeviceKey(selected);
        }
        if (Devices.SelectedItem is Receiver device) Devices.ScrollIntoView(device);
        if (IsCapture && !Busy) RefreshDetails();
        RefreshPlay();
    }

    private void RefreshPlay()
    {
        RefreshSoundButton();
        RefreshModeHint();
        Play.IsEnabled = video != null && Devices.SelectedItem is Receiver && !Busy && !ReceiverMismatch;
        PlayLabel.Text = IsCapture ? "Start sharing" :
            resumePosition is TimeSpan saved ? $"Resume from {FormatTime(saved)}" : "Play on TV";
        PlayFromStart.Visibility = resumePosition.HasValue ? Visibility.Visible : Visibility.Collapsed;
        PlayGlyph.Visibility = IsCapture || resumePosition.HasValue ? Visibility.Collapsed : Visibility.Visible;
        ShareGlyph.Visibility = IsCapture ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Manual(object sender, RoutedEventArgs e)
    {
        var text = new Prompt(this, "Add a receiver", "Enter the local IPv4 address shown in your TV or Chromecast network settings.",
            "Find TV", "").Ask();
        if (text == null) return;
        if (!Network.TryParseLocal(text, out var ip)) { Warn("Enter a local IPv4 address, for example 192.168.1.25."); return; }
        ClearNotice();
        await ScanAsync(ip);
    }
}
