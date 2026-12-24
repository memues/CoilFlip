using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OrbitSoundCapture;

public sealed class Waveform : FrameworkElement
{
    private static Brush ColorOf(string text)
    {
        var b=(SolidColorBrush)new BrushConverter().ConvertFromString(text)!;
        b.Freeze();
        return b;
    }
    private static readonly Brush Aqua = ColorOf("#78E6D0"), Lilac = ColorOf("#B6ABFF"),
        GridColor = ColorOf("#2E2E4C"), Mid = ColorOf("#484863"), Label = ColorOf("#B5B4CD"),
        Selected = ColorOf("#365F54BF"), Empty = ColorOf("#191932");
    private float[] data = [];
    private double seconds = 10, anchor, left, right = 1, playhead = -1;
    private bool live, selectable, dragged;
    public event Action<double, double>? SelectionChanged;

    public void Display(float[] samples, double duration, bool recording)
    {
        data = samples;
        seconds = duration;
        live = recording;
        left = 0;
        right = 1;
        playhead = -1;
        InvalidateVisual();
    }
    public void AllowSelection(bool on)
    {
        selectable = on;
        Cursor = on ? Cursors.Cross : Cursors.Arrow;
        if (!on && IsMouseCaptured) ReleaseMouseCapture();
    }
    public void Move(double point) { playhead = point; InvalidateVisual(); }
    public void All()
    {
        left = 0;
        right = 1;
        SelectionChanged?.Invoke(left, right);
        InvalidateVisual();
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!selectable || data.Length == 0) return;
        if (e.ClickCount == 2) { All(); return; }
        anchor = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        dragged = false;
        CaptureMouse();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || !selectable) return;
        double end = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        if (!dragged && Math.Abs(end - anchor) * ActualWidth < 3) return;
        dragged = true;
        left = Math.Min(anchor, end);
        right = Math.Max(anchor, end);
        SelectionChanged?.Invoke(left, right);
        InvalidateVisual();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (dragged && (right - left) * seconds < .05) All();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight - 26;
        if (width < 60 || height < 28) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var grid = new Pen(GridColor, 1);
        for (int i = 0; i <= 6; i++)
            dc.DrawLine(i == 3 ? new Pen(Mid, 1) : grid, new(0, height * i / 6), new(width, height * i / 6));
        for (int i = 0; i <= 20; i++)
        {
            double x = i * width / 20;
            dc.DrawLine(grid, new(x, 0), new(x, height));
            if (i % 5 == 0)
            {
                string stamp = live ? (i == 20 ? "Now" : $"−{(20-i) * .5:0.#} s") : Sound.Clock(i * seconds / 20);
                var label = Format(stamp, 12);
                dc.DrawText(label, new(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, width - label.Width)), height + 7));
            }
        }
        if (data.Length == 0)
        {
            var hint = Format("Your waveform will appear here when recording starts.", 13);
            double x = (width - hint.Width) / 2;
            dc.DrawRoundedRectangle(Empty, null, new Rect(x - 10, height/2 - 14, hint.Width + 20, 28), 6, 6);
            dc.DrawText(hint, new(x, (height - hint.Height)/2));
            return;
        }
        int steps = Math.Min((int)(width / 2.5), data.Length);
        var active = new Pen(Aqua, 1.65);
        var other = new Pen(Mid, 1.5);
        var clipped = new Pen(ColorOf("#FFA195"), 1.8);
        if (left > 0 || right < 1)
        {
            dc.DrawRectangle(Selected, null, new Rect(left * width, 0, (right - left)*width, height));
            foreach (double at in new[] { left * width, right * width })
                dc.DrawLine(new Pen(Lilac, 1.5), new(at, 0), new(at, height));
        }
        for (int i = 0; i < steps; i++)
        {
            float peak = 0;
            for (int k = i * data.Length / steps; k < (i + 1)*data.Length / steps; k++)
                peak = Math.Max(peak, data[k]);
            double f = (i + .5) / steps, x = f * width;
            double span = Math.Sqrt(Math.Min(1, peak)) * height * .48;
            if (span < .4) continue;
            dc.DrawLine(f < left || f > right ? other : peak >= .9999f ? clipped : active,
                new(x, height/2-span), new(x, height/2+span));
        }
        if (playhead >= 0 && playhead <= 1)
            dc.DrawLine(new Pen(Brushes.White, 1.7), new(playhead*width,0), new(playhead*width,height));
    }

    private FormattedText Format(string text, double size) => new(text,
        CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), size, Label, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
