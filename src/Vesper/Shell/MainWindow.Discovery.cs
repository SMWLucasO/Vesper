using System.Net;
using System.Windows;
using System.Windows.Controls;
using Vesper.Core;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private readonly ReceiverDiscovery discovery;
    private readonly ReceiverPreference preference;
    private bool userSelected;

    private static int Priority(Receiver tv)
    {
        if (tv.Kind == ReceiverKind.Dlna && (tv.Name.Contains("hisense", StringComparison.OrdinalIgnoreCase)
            || tv.Name.Contains("vidaa", StringComparison.OrdinalIgnoreCase))) return 0;
        return tv.Kind == ReceiverKind.Dlna ? 1 : 2;
    }

    private async void Rescan(object sender, RoutedEventArgs e) => await ScanAsync();

    internal async Task ScanAsync(IPAddress? manual = null)
    {
        if (!ScanButton.IsEnabled || closing || Busy) return;
        if (manual == null)
        {
            preference.Load();
            Devices.Items.Clear();
        }
        Empty.Visibility = Devices.Items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = "Looking for TVs…";
        EmptyDetail.Text = "Searching your local network.";
        ScanText.Text = "Scanning…";
        ScanButton.IsEnabled = false;
        ManualButton.IsEnabled = false;

        void Report(Receiver receiver)
        {
            Dispatcher.Invoke(() =>
            {
                if (closing) return;
                var current = Devices.Items.Cast<Receiver>().FirstOrDefault(d => d.Id == receiver.Id);
                if (current == null)
                {
                    var index = Devices.Items.Cast<Receiver>().Count(d => Priority(d) <= Priority(receiver));
                    Devices.Items.Insert(index, receiver);
                }
                Empty.Visibility = Visibility.Collapsed;
                if (!Busy && (manual != null || Devices.SelectedIndex < 0 ||
                    (!userSelected && receiver.Id == preference.Selected)))
                    Devices.SelectedItem = current ?? receiver;
            });
        }

        try
        {
            int found = await discovery.ScanAsync(manual, preference.Selected, Report, lifetime.Token);
            if (closing || Busy) return;
            if (found == 0)
            {
                EmptyTitle.Text = "No TVs found";
                EmptyDetail.Text = "Enable Content Sharing on your TV, then select Rescan.";
                if (manual != null) Warn($"No compatible receiver responded at {manual}.");
            }
            else if (manual == null && !userSelected)
            {
                Devices.SelectedItem = Devices.Items.Cast<Receiver>().FirstOrDefault(d => d.Id == preference.Selected) ?? Devices.Items[0];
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

    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        tvAudio.Disconnect();
        CloseSound();
        if (Devices.SelectedItem is Receiver selected && (Devices.IsKeyboardFocusWithin || Devices.IsMouseOver))
        {
            userSelected = true;
            preference.Selected = selected.Id;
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
            resumePosition is TimeSpan saved ? $"Resume from {PlaybackText.Time(saved)}" : "Play on TV";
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
