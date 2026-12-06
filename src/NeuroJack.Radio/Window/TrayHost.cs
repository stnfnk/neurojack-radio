using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

namespace NeuroJack.Radio;

sealed class TrayHost : IDisposable
{
    readonly WinForms.NotifyIcon _icon;
    readonly WinForms.ToolStripMenuItem _toggle;
    readonly Icon _idle;
    readonly Icon _linked;
    readonly Icon _good;
    readonly Icon _lost;
    Icon _shown;
    string _tip = "";
    string _label = "";
    bool _enabled = true;
    bool _disposed;
    long _lastClick;

    public event Action? ShowRequested;
    public event Action? ToggleRequested;
    public event Action? QuitRequested;

    public TrayHost()
    {
        _idle = Make(null);
        _linked = Make(System.Drawing.Color.FromArgb(224, 154, 74));
        _good = Make(System.Drawing.Color.FromArgb(88, 214, 141));
        _lost = Make(System.Drawing.Color.FromArgb(220, 70, 70));
        _shown = _idle;
        _toggle = new WinForms.ToolStripMenuItem("Connect");
        _toggle.Click += (_, _) => ToggleRequested?.Invoke();
        var quit = new WinForms.ToolStripMenuItem("Quit");
        quit.Click += (_, _) => QuitRequested?.Invoke();
        var menu = new WinForms.ContextMenuStrip { ShowImageMargin = false };
        menu.Items.Add(_toggle);
        menu.Items.Add(quit);
        _icon = new WinForms.NotifyIcon
        {
            Icon = _idle,
            Text = "NeuroJack Radio",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                RaiseClick();
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                RaiseClick();
        };
    }

    void RaiseClick()
    {
        long now = Environment.TickCount64;
        if (now - _lastClick < 400)
            return;
        _lastClick = now;
        ShowRequested?.Invoke();
    }

    public void Apply(bool linked, bool goodContact, bool lost, string tip, string toggleLabel, bool toggleEnabled)
    {
        if (_disposed)
            return;
        var next = lost ? _lost : !linked ? _idle : goodContact ? _good : _linked;
        if (!ReferenceEquals(next, _shown))
        {
            _icon.Icon = next;
            _shown = next;
        }
        if (tip != _tip)
        {
            _tip = tip;
            _icon.Text = tip.Length > 63 ? tip[..63] : tip;
        }
        if (toggleLabel != _label)
        {
            _label = toggleLabel;
            _toggle.Text = toggleLabel;
        }
        if (toggleEnabled != _enabled)
        {
            _enabled = toggleEnabled;
            _toggle.Enabled = toggleEnabled;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _idle.Dispose();
        _linked.Dispose();
        _good.Dispose();
        _lost.Dispose();
    }

    static Icon Make(System.Drawing.Color? badge)
    {
        using var bmp = Brain(32);
        if (badge != null)
        {
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const float dot = 13f;
            const float pad = 1.5f;
            float x = bmp.Width - dot - 1;
            float y = bmp.Height - dot - 1;
            using var edge = new SolidBrush(System.Drawing.Color.FromArgb(255, 18, 20, 26));
            using var fill = new SolidBrush(badge.Value);
            g.FillEllipse(edge, x - pad, y - pad, dot + pad * 2, dot + pad * 2);
            g.FillEllipse(fill, x, y, dot, dot);
        }
        IntPtr handle = bmp.GetHicon();
        try
        {
            using var raw = Icon.FromHandle(handle);
            return (Icon)raw.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    static Bitmap Brain(int size)
    {
        var uri = new Uri("pack://application:,,,/Assets/NeuroJack.ico", UriKind.Absolute);
        var decoder = BitmapDecoder.Create(uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        BitmapFrame frame = decoder.Frames.OrderByDescending(item => item.PixelWidth).First();
        BitmapSource source = frame;
        if (frame.PixelWidth != size || frame.PixelHeight != size)
        {
            double scale = size / (double)frame.PixelWidth;
            var scaled = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            scaled.Freeze();
            source = scaled;
        }
        if (source.Format != PixelFormats.Bgra32)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            source = converted;
        }
        var bmp = new Bitmap(source.PixelWidth, source.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bits = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        source.CopyPixels(new System.Windows.Int32Rect(0, 0, bmp.Width, bmp.Height), bits.Scan0, bits.Stride * bmp.Height, bits.Stride);
        bmp.UnlockBits(bits);
        return bmp;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr handle);
}
