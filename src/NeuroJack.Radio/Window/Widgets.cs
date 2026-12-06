using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace NeuroJack.Radio;

sealed class Palette
{
    public Color Bg;
    public Color Fg;
    public Color Muted;
    public Color Plot;
    public Color Track;
    public Color Ink;
    public Color Zero;
    public Color Faint;
    public Color SliderTrack;
    public Color SliderThumb;
    public Color Field;
    public Color Panel;
    public Color Input;
    public Color Chip;
    public Color ChipOn;
    public Color Button;
    public Color ButtonDown;
    public bool Dark;

    public static Palette For(bool dark)
    {
        if (dark)
        {
            return new Palette
            {
                Dark = true,
                Bg = Color.FromRgb(0x1e, 0x22, 0x29),
                Fg = Color.FromRgb(0xe8, 0xea, 0xed),
                Muted = Color.FromRgb(0xc5, 0xc9, 0xce),
                Plot = Color.FromRgb(0x14, 0x18, 0x1f),
                Track = Color.FromRgb(0x2c, 0x30, 0x38),
                Ink = Color.FromRgb(0xf7, 0xf9, 0xf9),
                Zero = Color.FromRgb(0x56, 0x60, 0x6c),
                Faint = Color.FromRgb(0x3d, 0x44, 0x50),
                SliderTrack = Color.FromRgb(0x5c, 0x65, 0x70),
                SliderThumb = Color.FromRgb(0x9a, 0xa0, 0xa6),
                Field = Color.FromRgb(0x2a, 0x30, 0x38),
                Panel = Color.FromRgb(0x32, 0x3a, 0x46),
                Input = Color.FromRgb(0x17, 0x1c, 0x24),
                Chip = Color.FromRgb(0x46, 0x50, 0x62),
                ChipOn = Color.FromRgb(0x6d, 0x7e, 0x96),
                Button = Color.FromRgb(0x3e, 0x46, 0x54),
                ButtonDown = Color.FromRgb(0x32, 0x38, 0x44),
            };
        }
        return new Palette
        {
            Bg = Color.FromRgb(0xf3, 0xf3, 0xf3),
            Fg = Color.FromRgb(0x1c, 0x1c, 0x1c),
            Muted = Color.FromRgb(0x3d, 0x44, 0x50),
            Plot = Color.FromRgb(0xf7, 0xf8, 0xfa),
            Track = Color.FromRgb(0xe4, 0xe7, 0xec),
            Ink = Color.FromRgb(0x1c, 0x28, 0x33),
            Zero = Color.FromRgb(0xb7, 0xbe, 0xc7),
            Faint = Color.FromRgb(0xc5, 0xca, 0xd3),
            SliderTrack = Color.FromRgb(0xc5, 0xc9, 0xce),
            SliderThumb = Color.FromRgb(0x6e, 0x75, 0x7c),
            Field = Colors.White,
            Panel = Colors.White,
            Input = Color.FromRgb(0xe3, 0xe8, 0xee),
            Chip = Color.FromRgb(0xf2, 0xf4, 0xf7),
            ChipOn = Color.FromRgb(0xd3, 0xdc, 0xe8),
            Button = Color.FromRgb(0xf7, 0xf8, 0xfa),
            ButtonDown = Color.FromRgb(0xd7, 0xdd, 0xe6),
        };
    }

    public static bool SystemDark()
    {
        try
        {
            object? value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            return Convert.ToInt32(value) == 0;
        }
        catch
        {
            return false;
        }
    }

    public Brush Brush(Color color) => new SolidColorBrush(color);
}

sealed class BarMeter : FrameworkElement
{
    public double? Value { get; set; }
    public bool Vertical { get; set; }
    public bool Tick { get; set; }
    public Color Fill { get; set; } = Color.FromRgb(0x5d, 0xad, 0xe2);
    public Color Track { get; set; }
    public Color Ink { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 2 || height < 2)
            return;
        var track = new SolidColorBrush(Track);
        var fill = new SolidColorBrush(Fill);
        double span = Value == null ? 0 : Math.Max(0, Math.Min(1, Value.Value));
        if (!Vertical)
        {
            dc.DrawRectangle(track, null, new Rect(0, 2, width, Math.Max(1, height - 4)));
            dc.DrawRectangle(fill, null, new Rect(0, 2, width * span, Math.Max(1, height - 4)));
            if (Tick)
                dc.DrawLine(new Pen(new SolidColorBrush(Ink), 1), new Point(width * 0.5, 1), new Point(width * 0.5, height - 1));
            return;
        }
        dc.DrawRectangle(track, null, new Rect(0, 0, width, height));
        double top = height - span * (height - 4) - 2;
        dc.DrawRectangle(fill, null, new Rect(2, top, Math.Max(1, width - 4), Math.Max(1, height - 2 - top)));
    }
}

sealed class TrendMeter : FrameworkElement
{
    public double? Rise { get; set; }
    public double? Bpm { get; set; }
    public string Baseline = "";
    public IReadOnlyList<double> Samples = Array.Empty<double>();
    public int Seconds = 60;
    public Palette Colors = Palette.For(true);
    double _limit = 10;
    DateTime? _shrink;

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 8 || height < 8)
            return;
        dc.DrawRectangle(new SolidColorBrush(Colors.Track), null, new Rect(0, 0, width, height));
        int slots = Math.Max(2, (int)Math.Round(Seconds * FeatureEngine.TrendHz));
        var visible = Samples.Skip(Math.Max(0, Samples.Count - slots)).ToList();
        double peak = visible.Count == 0 ? 0 : visible.Max(value => Math.Abs(value));
        double target = Math.Max(10, peak * 1.15);
        var now = DateTime.UtcNow;
        if (target > _limit * 1.08)
        {
            _limit = target;
            _shrink = null;
        }
        else if (target < _limit * 0.72)
        {
            if (_shrink == null)
                _shrink = now;
            else if ((now - _shrink.Value).TotalSeconds >= 5)
            {
                _limit = target;
                _shrink = null;
            }
        }
        else
        {
            _shrink = null;
        }
        double mid = height / 2.0;
        dc.DrawLine(new Pen(new SolidColorBrush(Colors.Faint), 1), new Point(0, mid), new Point(width, mid));
        if (visible.Count >= 2)
        {
            double span = mid - 6;
            double step = width / (slots - 1);
            double start = width - (visible.Count - 1) * step;
            var points = new PointCollection();
            for (int i = 0; i < visible.Count; i++)
            {
                double y = mid - (Math.Max(-_limit, Math.Min(_limit, visible[i])) / _limit) * span;
                points.Add(new Point(start + i * step, y));
            }
            FillRuns(dc, points, visible, mid);
            dc.DrawLine(new Pen(new SolidColorBrush(Colors.Zero), 1), new Point(0, mid), new Point(width, mid));
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Colors.Ink), 1.4), Line(points));
        }
        double size = 26;
        if (Bpm != null)
        {
            double period = 60.0 / Math.Max(35, Math.Min(200, Bpm.Value));
            double phase = (DateTime.UtcNow.TimeOfDay.TotalSeconds % period) / period;
            double thump = Math.Exp(-Math.Pow(phase * 4.2, 2));
            size = 26 + (int)Math.Round(thump * 2);
        }
        var heart = new FormattedText(
            "\uEB52",
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size,
            Brushes.IndianRed,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(heart, new Point(28 - heart.Width / 2, 27 - heart.Height / 2));
        if (Bpm != null)
        {
            string label = Bpm.Value.ToString("0");
            double font = 13;
            var bpm = Format(label, font, Brushes.White, FontWeights.Bold);
            double limit = 18;
            if (bpm.Width > limit)
                bpm = Format(label, font * limit / bpm.Width, Brushes.White, FontWeights.Bold);
            dc.DrawText(bpm, new Point(28 - bpm.Width / 2, 24 - bpm.Height / 2));
        }
        if (Baseline.Length > 0)
        {
            var text = Format(Baseline, 8, new SolidColorBrush(Colors.Muted), FontWeights.Normal);
            dc.DrawText(text, new Point(8, height - text.Height - 6));
        }
    }

    static void FillRuns(DrawingContext dc, PointCollection points, List<double> values, double mid)
    {
        var run = new PointCollection();
        int sign = 0;
        void Flush()
        {
            if (run.Count >= 2)
            {
                var figure = new PathFigure { StartPoint = run[0], IsFilled = true };
                for (int i = 1; i < run.Count; i++)
                    figure.Segments.Add(new LineSegment(run[i], true));
                figure.Segments.Add(new LineSegment(new Point(run[^1].X, mid), true));
                figure.Segments.Add(new LineSegment(new Point(run[0].X, mid), true));
                var geo = new PathGeometry(new[] { figure });
                var color = sign >= 0 ? Color.FromRgb(0x5d, 0xad, 0xe2) : Color.FromRgb(0xe6, 0x7e, 0x22);
                dc.DrawGeometry(new SolidColorBrush(color) { Opacity = 0.35 }, null, geo);
            }
            run.Clear();
            sign = 0;
        }
        for (int i = 0; i < points.Count; i++)
        {
            int next = values[i] >= 0 ? 1 : -1;
            if (sign != 0 && next != sign)
                Flush();
            sign = next;
            run.Add(points[i]);
        }
        Flush();
    }

    static StreamGeometry Line(PointCollection points)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        ctx.BeginFigure(points[0], false, false);
        ctx.PolyLineTo(points.Skip(1).ToList(), true, false);
        return geo;
    }

    static FormattedText Format(string text, double size, Brush brush, FontWeight weight)
    {
        return new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            1.0);
    }
}

sealed class TraceBoard : FrameworkElement
{
    public Dictionary<string, double[]> Traces = new();
    public List<double> Strip = new();
    public List<ChannelReading> Channels = new();
    public Palette Colors = Palette.For(true);
    readonly Dictionary<string, (double Low, double High, DateTime? Since)> _span = new();

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 40 || height < 40)
            return;
        dc.DrawRectangle(new SolidColorBrush(Colors.Track), null, new Rect(0, 0, width, height));
        if (Traces.Count == 0)
            return;
        var names = Traces.Keys.ToList();
        double line = 16;
        double contactH = line * 2 + 2;
        double topPad = 8;
        double sepGap = 6;
        var groups = new List<(string Kind, List<string> Names)>();
        foreach (string name in names)
        {
            string kind = name.StartsWith("PPG") ? "ppg" : name.StartsWith("Gyro") ? "gyro" : "eeg";
            if (groups.Count == 0 || groups[^1].Kind != kind)
                groups.Add((kind, new List<string>()));
            groups[^1].Names.Add(name);
        }
        double weight = names.Sum(LaneWeight);
        double unit = (height - topPad - contactH - groups.Count * sepGap - 2 - 4) / Math.Max(weight, 1);
        var sepYs = new List<double>();
        double y = topPad + contactH;
        sepYs.Add(y + sepGap / 2.0 + 2.0);
        y += sepGap + 2.0;
        var lanes = new List<(string Name, double Top, double Height)>();
        for (int g = 0; g < groups.Count; g++)
        {
            if (g > 0)
            {
                sepYs.Add(y + sepGap / 2.0);
                y += sepGap;
            }
            foreach (string name in groups[g].Names)
            {
                double laneH = unit * LaneWeight(name);
                lanes.Add((name, y, laneH));
                y += laneH;
            }
        }
        var live = Channels.ToDictionary(channel => channel.Name, channel => channel.Live);
        var muted = new SolidColorBrush(Colors.Muted);
        double longest = 0;
        foreach (string word in names.Concat(new[] { "Contact", "Quality" }))
            longest = Math.Max(longest, Text(word, 12, muted).Width);
        double plotX = 8 + longest + 6;
        double labelX = (4 + plotX - 6) / 2.0;
        foreach (var (name, top, rowH) in lanes)
        {
            var samples = Traces[name];
            var color = live.TryGetValue(name, out bool on) && on
                ? Color.FromRgb(0x7d, 0xce, 0xa0)
                : Color.FromRgb(0xc0, 0x39, 0x2b);
            var label = Text(name, 12, muted);
            dc.DrawText(label, new Point(labelX - label.Width / 2, top + rowH / 2 - label.Height / 2));
            if (samples.Length >= 2)
            {
                var (low, high) = Held(name, samples);
                var points = Columns(samples, plotX, top + 3, width - 12, top + rowH - 3, low, high);
                if (points.Count >= 2)
                    dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.2), Poly(points));
            }
        }
        double contactTop = topPad;
        var contactLabel = Text("Contact\nQuality", 12, muted);
        contactLabel.TextAlignment = TextAlignment.Center;
        contactLabel.MaxTextWidth = Math.Max(1, plotX - 10);
        dc.DrawText(contactLabel, new Point(4, contactTop + contactH / 2 - contactLabel.Height / 2));
        DrawContact(dc, plotX, contactTop + contactH / 2, width - 12, Math.Max(8, line - 4));
        var pen = new Pen(new SolidColorBrush(Colors.Faint), 1);
        foreach (double sepY in sepYs)
            dc.DrawLine(pen, new Point(8, sepY), new Point(width - 8, sepY));
    }

    void DrawContact(DrawingContext dc, double x0, double yMid, double x1, double bar)
    {
        const int slots = 60;
        double top = yMid - bar / 2;
        double step = Math.Max(1, x1 - x0) / slots;
        dc.DrawRectangle(new SolidColorBrush(Colors.Faint), null, new Rect(x0, top, x1 - x0, bar));
        var values = Strip.Skip(Math.Max(0, Strip.Count - slots)).ToList();
        int blank = slots - values.Count;
        for (int i = blank; i < slots; i++)
        {
            double level = values[i - blank];
            Color color = level >= 0.75
                ? Color.FromRgb(0x7d, 0xce, 0xa0)
                : level > 0 ? Color.FromRgb(0xe6, 0x7e, 0x22) : Color.FromRgb(0xc0, 0x39, 0x2b);
            dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(x0 + i * step, top, step + 0.6, bar));
        }
    }

    (double Low, double High) Held(string name, double[] samples)
    {
        double dataLow = samples.Min();
        double dataHigh = samples.Max();
        double span = Math.Max(dataHigh - dataLow, SpanFloor(name));
        double mid = (dataHigh + dataLow) / 2;
        double low = mid - span * 0.85;
        double high = mid + span * 0.85;
        var now = DateTime.UtcNow;
        if (!_span.TryGetValue(name, out var shown))
        {
            _span[name] = (low, high, null);
            return (low, high);
        }
        if (dataLow < shown.Low || dataHigh > shown.High)
            shown = (low, high, null);
        else if (span < (shown.High - shown.Low) * 0.45)
        {
            if (shown.Since == null)
                shown = (shown.Low, shown.High, now);
            else if ((now - shown.Since.Value).TotalSeconds >= 8)
                shown = (low, high, null);
        }
        else
        {
            shown = (shown.Low, shown.High, null);
        }
        _span[name] = shown;
        return (shown.Low, shown.High);
    }

    static List<Point> Columns(double[] samples, double x0, double y0, double x1, double y1, double low, double high)
    {
        var points = new List<Point>();
        double span = high - low;
        if (span == 0)
            span = 1;
        int last = samples.Length - 1;
        int width = Math.Max(2, (int)Math.Round(x1 - x0));
        for (int index = 0; index < width; index++)
        {
            double pos = index / (double)(width - 1) * last;
            int left = (int)pos;
            int right = Math.Min(last, left + 1);
            double mix = pos - left;
            double value = samples[left] * (1 - mix) + samples[right] * mix;
            double y = y1 - ((value - low) / span) * (y1 - y0);
            y = Math.Max(y0, Math.Min(y1, y));
            points.Add(new Point(x0 + index, y));
        }
        return points;
    }

    static double LaneWeight(string name) => name.StartsWith("PPG") || name.StartsWith("Gyro") ? 0.22 : 0.50;

    static double SpanFloor(string name)
    {
        if (name.StartsWith("Gyro"))
            return 8;
        if (name.StartsWith("PPG"))
            return 1e-3;
        return 25;
    }

    static StreamGeometry Poly(List<Point> points)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        ctx.BeginFigure(points[0], false, false);
        ctx.PolyLineTo(points.Skip(1).ToList(), true, false);
        return geo;
    }

    FormattedText Text(string text, double size, Brush brush)
    {
        return new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}
