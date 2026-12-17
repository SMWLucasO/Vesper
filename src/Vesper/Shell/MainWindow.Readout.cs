using System.Windows;
using System.Windows.Media;
using Vesper.Player;

namespace Vesper;

public partial class MainWindow
{
    private const int SampleCount = 32;
    private readonly Queue<double> sendRates = new(SampleCount);
    private (long Bytes, TimeSpan Time)? previous;

    private void ResetReadout()
    {
        previous = null;
        sendRates.Clear();
        SendTrace.Points = [];
        LiveReadout.Visibility = Visibility.Collapsed;
    }

    // The encoder reports its session average. The transfer rate is a separate
    // measurement between polls. Neither counter describes the TV's display.
    internal void UpdateReadout(PlayerUpdate update, TimeSpan elapsed)
    {
        if (update.BytesSent is not long sent || sent <= 0 || update.WaitingForRequest)
        {
            ResetReadout();
            return;
        }
        LiveReadout.Visibility = Visibility.Visible;
        EncodeLabel.Text = update.CaptureEncoder is { Length: > 0 } encoder ? $"Encoding · {encoder}" : "Encoding";
        EncodeRate.Text = update.CaptureFps is > 0 and double fps && double.IsFinite(fps) ? $"{fps:0.#} fps" : "—";
        if (previous is { } last && sent >= last.Bytes && elapsed > last.Time)
        {
            double rate = (sent - last.Bytes) * 8d / (elapsed - last.Time).TotalSeconds / 1e6;
            SendRate.Text = rate is > 0 and < 1 ? $"{rate * 1000:0} kbps" : $"{rate:0.#} Mbps";
            if (sendRates.Count == SampleCount) sendRates.Dequeue();
            sendRates.Enqueue(rate);
            DrawHistory();
        }
        else
        {
            sendRates.Clear();
            SendTrace.Points = [];
            SendRate.Text = "—";
        }
        previous = (sent, elapsed);
    }

    private void ResizeHistory(object sender, SizeChangedEventArgs e) => DrawHistory();

    private void DrawHistory()
    {
        if (sendRates.Count < 2 || History.ActualWidth <= 0) return;
        double step = (History.ActualWidth - 2) / (SampleCount - 1);
        double scale = (History.ActualHeight - 4) / Math.Max(1, sendRates.Max());
        int index = SampleCount - sendRates.Count;
        var points = new PointCollection(sendRates.Count);
        foreach (double rate in sendRates)
            points.Add(new Point(1 + step * index++, History.ActualHeight - 2 - rate * scale));
        points.Freeze();
        SendTrace.Points = points;
    }
}
