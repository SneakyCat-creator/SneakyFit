using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static SneakyFit.Desktop.Views.D;

namespace SneakyFit.Desktop.Controls;

public sealed class ProgressChart : FrameworkElement
{
    public double[] Values { get; init; } = [];
    public string[] Labels { get; init; } = [];
    public bool Bars { get; init; }
    public string ValueFormat { get; init; } = "0.0#";
    public string Color { get; init; } = "#8C59DC";
    public ProgressChart() { Height = 300; ClipToBounds = true; }
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 150 || Values.Length == 0) return;
        double top = 28, height = ActualHeight - 63;
        double min = Bars ? 0 : Values.Min() - Math.Max(.5, (Values.Max() - Values.Min()) * .3), max = Values.Max() + Math.Max(.5, (Values.Max() - Values.Min()) * .25);
        if (max <= min) max = min + 1;
        if (Bars && ValueFormat == "N0") max = 3 * Math.Ceiling(max / 3);
        var brush = B(Color); var ru = CultureInfo.GetCultureInfo("ru-RU");
        FormattedText Label(string value, string color = "#A396B3", bool bold = false) => new(value, ru, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), 12, B(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var ticks = Enumerable.Range(0, 4).Select(i => min + (max - min) * i / 3).ToArray();
        var tickLabels = ticks.Select(v => Label(v.ToString(ValueFormat == "N0" ? "N0" : "0.0", ru))).ToArray();
        double left = Math.Max(48, tickLabels.Max(t => t.Width) + 10), width = ActualWidth - left - 22;
        double CenteredLeft(FormattedText text, double x) => Math.Clamp(x - text.Width / 2, left, Math.Max(left, ActualWidth - text.Width));
        double Y(double value) => top + height - (value - min) / (max - min) * height;
        var gridPen = new Pen(B("#EEE7F6"), 1) { DashStyle = DashStyles.Dash };
        for (var i = 0; i < ticks.Length; i++)
        {
            double y = Y(ticks[i]);
            dc.DrawLine(gridPen, new(left, y), new(left + width, y));
            dc.DrawText(tickLabels[i], new(0, y - tickLabels[i].Height / 2));
        }
        var step = width / Values.Length; var points = Values.Select((v, i) => new Point(left + step * (i + .5), Y(v))).ToArray();
        if (Bars) { for (var i = 0; i < points.Length; i++) { var bar = B(Color).Clone(); bar.Opacity = i == points.Length - 1 ? 1 : .42; dc.DrawRoundedRectangle(bar, null, new(points[i].X - Math.Min(16, step * .3), points[i].Y, Math.Min(32, step * .6), top + height - points[i].Y), 7, 7); } }
        else
        {
            var area = new StreamGeometry(); using (var ctx = area.Open()) { ctx.BeginFigure(new(points[0].X, top + height), true, true); foreach (var p in points) ctx.LineTo(p, true, false); ctx.LineTo(new(points[^1].X, top + height), true, false); }
            var fill = new LinearGradientBrush(((SolidColorBrush)brush).Color, Colors.Transparent, 90) { Opacity = .18 }; dc.DrawGeometry(fill, null, area);
            for (int i = 1; i < points.Length; i++) dc.DrawLine(new Pen(brush, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, points[i - 1], points[i]);
            foreach (var p in points) dc.DrawEllipse(Brushes.White, new Pen(brush, 2), p, 4, 4);
        }
        var lastDateIndex = Math.Min(Labels.Length, points.Length) - 1;
        if (lastDateIndex >= 0)
        {
            var lastDate = Label(Labels[lastDateIndex]);
            double lastDateX = CenteredLeft(lastDate, points[lastDateIndex].X);
            double dateY = top + height + 16, nextFreeX = left;
            int stride = Math.Max(1, (int)Math.Ceiling((lastDateIndex + 1) / 7.0));
            for (var i = 0; i < lastDateIndex; i += stride)
            {
                var date = Label(Labels[i]);
                double x = CenteredLeft(date, points[i].X);
                if (x < nextFreeX || x + date.Width + 6 > lastDateX) continue;
                dc.DrawText(date, new(x, dateY));
                nextFreeX = x + date.Width + 6;
            }
            dc.DrawText(lastDate, new(lastDateX, dateY));
        }
        var last = points[^1];
        var lastValue = Label(Values[^1].ToString(ValueFormat, ru), Color, true);
        dc.DrawText(lastValue, new(CenteredLeft(lastValue, last.X), last.Y - lastValue.Height - 6));
    }
}
