using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NeuroJack.Radio;

public partial class MainWindow : Window
{
    const string Hex = "0123456789ABCDEF";
    readonly RadioSession _session;
    readonly Action _onClose;
    readonly DispatcherTimer _timer;
    readonly ComboBox _boards;
    readonly TextBlock _status;
    readonly TextBlock _detail;
    readonly TextBlock _batteryIcon;
    readonly TextBlock _batteryText;
    readonly Button _connect;
    readonly Button _rebase;
    readonly Grid _deviceRow;
    readonly Border _settings;
    readonly TextBox[] _mac = new TextBox[6];
    readonly TextBlock _macMark;
    readonly RadioButton _dark;
    readonly RadioButton _light;
    readonly RadioButton _system;
    readonly BarMeter _focus;
    readonly BarMeter _relax;
    readonly BarMeter _movement;
    readonly BarMeter[] _bands = new BarMeter[5];
    readonly TextBlock[] _bandValues = new TextBlock[5];
    readonly Slider _bandSlider;
    readonly TextBlock _bandWindow;
    readonly Slider _trendSlider;
    readonly TextBlock _trendWindow;
    readonly TrendMeter _trend;
    readonly TextBlock _extra;
    readonly TraceBoard _traces;
    readonly StackPanel _left;
    readonly List<Border> _rules = new();
    readonly CheckBox _trayClose;
    readonly TextBlock _trayCloseLabel;
    readonly TrayHost _tray;
    readonly string _portError;
    readonly TextBlock _disclaimer;
    bool _exit;
    bool _hiding;
    bool _linked;
    int _bandShown;
    int _trendShown;
    string _theme = "system";
    Palette _colors = Palette.For(Palette.SystemDark());

    internal MainWindow(RadioSession session, Action onClose, string portError = "")
    {
        InitializeComponent();
        _session = session;
        _onClose = onClose;
        _portError = portError ?? "";
        Title = RadioHost.WindowTitle;
        var saved = AppSettings.Load();
        _bandShown = AppSettings.BandSeconds(saved);
        _trendShown = AppSettings.TrendSeconds(saved);
        _theme = AppSettings.Theme(saved);
        _colors = Palette.For(WantsDark());
        InstallBrushes();

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(276) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(root);

        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/NeuroJack.ico", UriKind.Absolute));
        var leftHost = new Grid { Margin = new Thickness(0, 0, 2, 0) };
        leftHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(leftHost, 0);
        root.Children.Add(leftHost);
        var header = new StackPanel();
        Grid.SetRow(header, 0);
        leftHost.Children.Add(header);
        _left = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _left,
        };
        Grid.SetRow(scroll, 1);
        leftHost.Children.Add(scroll);

        var statusRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        _status = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Text = _portError.Length > 0 ? "Ports unavailable" : "Disconnected",
            TextWrapping = TextWrapping.Wrap,
        };
        DockPanel.SetDock(_status, Dock.Left);
        _batteryText = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        _batteryIcon = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        var gear = new TextBlock
        {
            Text = "\uE713",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 16,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        gear.MouseLeftButtonUp += (_, _) =>
        {
            if (_settings == null)
                return;
            _settings.Visibility = _settings.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        };
        DockPanel.SetDock(gear, Dock.Right);
        DockPanel.SetDock(_batteryText, Dock.Right);
        DockPanel.SetDock(_batteryIcon, Dock.Right);
        statusRow.Children.Add(gear);
        statusRow.Children.Add(_batteryText);
        statusRow.Children.Add(_batteryIcon);
        statusRow.Children.Add(_status);
        header.Children.Add(statusRow);

        _settings = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(8),
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Top,
            MinHeight = 132,
        };
        var settingsBody = new StackPanel();
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _dark = ThemeButton("Dark", "dark");
        _light = ThemeButton("Light", "light");
        _system = ThemeButton("System", "system");
        _dark.Margin = new Thickness(0, 0, 12, 0);
        _light.Margin = new Thickness(0, 0, 12, 0);
        themeRow.Children.Add(_dark);
        themeRow.Children.Add(_light);
        themeRow.Children.Add(_system);
        themeRow.Margin = new Thickness(0, 16, 0, 0);
        _trayCloseLabel = new TextBlock { Text = "Minimize to system tray on close", TextWrapping = TextWrapping.Wrap };
        _trayClose = new CheckBox
        {
            Content = _trayCloseLabel,
            Margin = new Thickness(0, 12, 0, 0),
            IsChecked = AppSettings.TrayOnClose(saved),
        };
        _trayClose.Checked += (_, _) => AppSettings.RememberTrayOnClose(true);
        _trayClose.Unchecked += (_, _) => AppSettings.RememberTrayOnClose(false);
        settingsBody.Children.Add(new TextBlock { Text = "MAC, if a second radio is nearby", Margin = new Thickness(0, 0, 0, 4) });
        var macRow = new Grid();
        macRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        macRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var macBoxes = new Grid { Margin = new Thickness(0, 0, 5, 0) };
        string savedMac = MacAddress.Format(AppSettings.Mac(saved));
        var pairs = savedMac.Split(':');
        for (int i = 0; i < 6; i++)
        {
            macBoxes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var box = new TextBox
            {
                MaxLength = 2,
                FontFamily = new FontFamily("Consolas"),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 3, 0),
                Text = i < pairs.Length ? pairs[i] : "",
            };
            int index = i;
            box.PreviewTextInput += (sender, e) => OnMacText(index, e);
            box.PreviewKeyDown += (sender, e) => OnMacKey(index, e);
            DataObject.AddPastingHandler(box, (sender, e) => OnMacPaste(index, e));
            _mac[i] = box;
            Grid.SetColumn(box, i);
            macBoxes.Children.Add(box);
        }
        Grid.SetColumn(macBoxes, 0);
        macRow.Children.Add(macBoxes);
        _macMark = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 16,
            Width = 18,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_macMark, 1);
        macRow.Children.Add(_macMark);
        settingsBody.Children.Add(macRow);
        settingsBody.Children.Add(_trayClose);
        settingsBody.Children.Add(themeRow);
        _settings.Child = settingsBody;
        Panel.SetZIndex(_settings, 2);
        Grid.SetRow(_settings, 1);
        leftHost.Children.Add(_settings);

        _deviceRow = new Grid();
        _deviceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _deviceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _deviceRow.Children.Add(new TextBlock { Text = "Device", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        _boards = new ComboBox { IsEditable = false, MinHeight = 28, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_boards, 1);
        foreach (var choice in BoardCatalog.BoardChoices)
            _boards.Items.Add(choice.Name);
        int savedId = AppSettings.BoardId(saved);
        string savedName = BoardCatalog.BoardName(savedId);
        _boards.SelectedItem = BoardCatalog.BoardChoices.Any(choice => choice.Id == savedId) ? savedName : BoardCatalog.BoardChoices[0].Name;
        _boards.SelectionChanged += (_, _) => RememberChoice();
        _deviceRow.Children.Add(_boards);
        _detail = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Text = _portError,
            Visibility = _portError.Length > 0 ? Visibility.Visible : Visibility.Hidden,
        };
        if (_portError.Length > 0)
            _deviceRow.Visibility = Visibility.Hidden;
        var slot = new Grid { MinHeight = 28, Margin = new Thickness(0, 0, 0, 9) };
        slot.Children.Add(_deviceRow);
        slot.Children.Add(_detail);
        _left.Children.Add(slot);

        _connect = new Button { Content = "Connect", Margin = new Thickness(0, 0, 0, 8), MinHeight = 36, IsEnabled = _portError.Length == 0 };
        _connect.Click += (_, _) => Toggle();
        _left.Children.Add(_connect);
        _rebase = new Button { Content = "Reset Baseline", IsEnabled = false, Margin = new Thickness(0, 0, 0, 4), MinHeight = 36 };
        _rebase.Click += (_, _) => _session.RequestRebase();
        _left.Children.Add(_rebase);
        AddRule();

        _focus = AddMeter("Focus", tick: true, Color.FromRgb(0x5d, 0xad, 0xe2));
        _relax = AddMeter("Relaxation", tick: true, Color.FromRgb(0x58, 0xd6, 0x8d));
        _movement = AddMeter("Movement", tick: false, Color.FromRgb(0xe0, 0x9a, 0x4a));
        AddRule();

        double secondsWidth = SecondsLabelWidth();
        var riseHead = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
        _trendWindow = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 12, Width = secondsWidth, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_trendWindow, Dock.Right);
        riseHead.Children.Add(_trendWindow);
        _trendSlider = new Slider { Minimum = 15, Maximum = 180, Value = _trendShown, Width = 70, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = true, TickFrequency = 1 };
        DockPanel.SetDock(_trendSlider, Dock.Right);
        _trendSlider.ValueChanged += (_, _) => OnTrend();
        _trendSlider.MouseDoubleClick += (_, _) => _trendSlider.Value = 60;
        riseHead.Children.Add(_trendSlider);
        riseHead.Children.Add(new TextBlock { Text = "Pulse/Heartrate Trend", VerticalAlignment = VerticalAlignment.Center });
        _left.Children.Add(riseHead);
        _trend = new TrendMeter { Height = 108, Margin = new Thickness(0, 4, 0, 6) };
        _left.Children.Add(_trend);
        _disclaimer = new TextBlock
        {
            Text = "This is a personal biofeedback toy, not a medical device.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 2),
        };
        _left.Children.Add(_disclaimer);
        AddRule();

        var bandHead = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
        _bandWindow = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 12, Width = secondsWidth, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_bandWindow, Dock.Right);
        bandHead.Children.Add(_bandWindow);
        _bandSlider = new Slider { Minimum = 2, Maximum = 20, Value = _bandShown, Width = 70, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = true, TickFrequency = 1 };
        DockPanel.SetDock(_bandSlider, Dock.Right);
        _bandSlider.ValueChanged += (_, _) => OnBands();
        _bandSlider.MouseDoubleClick += (_, _) => _bandSlider.Value = 10;
        bandHead.Children.Add(_bandSlider);
        bandHead.Children.Add(new TextBlock { Text = "Brainwave Bands", VerticalAlignment = VerticalAlignment.Center });
        _left.Children.Add(bandHead);

        var bandRow = new Grid { Height = 140, Margin = new Thickness(0, 0, 0, 6) };
        var bandColors = new[]
        {
            Color.FromRgb(0x7f, 0x8c, 0x8d),
            Color.FromRgb(0x5d, 0xad, 0xe2),
            Color.FromRgb(0x58, 0xd6, 0x8d),
            Color.FromRgb(0xf4, 0xd0, 0x3f),
            Color.FromRgb(0xe6, 0x7e, 0x22),
        };
        string[] ranges = { "2–4 Hz", "4–8 Hz", "8–13 Hz", "13–30 Hz", "30–45 Hz" };
        for (int i = 0; i < 5; i++)
        {
            bandRow.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new DockPanel();
            Grid.SetColumn(column, i);
            var hz = new TextBlock { Text = ranges[i], FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            var name = new TextBlock { Text = FeatureEngine.Bands[i].Name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            var value = new TextBlock { Text = "—", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            DockPanel.SetDock(hz, Dock.Bottom);
            DockPanel.SetDock(name, Dock.Bottom);
            DockPanel.SetDock(value, Dock.Bottom);
            column.Children.Add(hz);
            column.Children.Add(name);
            column.Children.Add(value);
            var meter = new BarMeter { Vertical = true, Fill = bandColors[i] };
            column.Children.Add(meter);
            _bands[i] = meter;
            _bandValues[i] = value;
            bandRow.Children.Add(column);
        }
        _left.Children.Add(bandRow);
        _extra = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
        _left.Children.Add(_extra);

        _traces = new TraceBoard { Margin = new Thickness(7, 0, 0, 0) };
        Grid.SetColumn(_traces, 1);
        root.Children.Add(_traces);

        (_theme switch
        {
            "dark" => _dark,
            "light" => _light,
            _ => _system,
        }).IsChecked = true;
        Loaded += (_, _) => ApplyTheme();
        ApplyTheme();
        OnBands();
        OnTrend();
        MarkMac();
        _tray = new TrayHost();
        _tray.ShowRequested += ToggleFromTray;
        _tray.ToggleRequested += TrayToggle;
        _tray.QuitRequested += QuitFromTray;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.0 / FeatureEngine.PollHz) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _tray.Dispose();
            _session.RequestDisconnect();
            _onClose();
        };
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized)
            HideToTray();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_exit && _trayClose.IsChecked == true)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        base.OnClosing(e);
    }

    void HideToTray()
    {
        if (_hiding)
            return;
        _hiding = true;
        _session.SetDraw(false);
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        Hide();
        WindowState = WindowState.Normal;
        _hiding = false;
    }

    void ToggleFromTray()
    {
        if (IsVisible)
            HideToTray();
        else
            ShowFromTray();
    }

    void ShowFromTray()
    {
        _session.SetDraw(true);
        _timer.Interval = TimeSpan.FromSeconds(1.0 / FeatureEngine.PollHz);
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Refresh();
    }

    void TrayToggle()
    {
        if (_session.Snapshot().Frame.State == "disconnected" && !MacAddress.Complete(MacAddress.Join(_mac.Select(box => box.Text))))
            ShowFromTray();
        Toggle();
    }

    void QuitFromTray()
    {
        _exit = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyCaption();
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(ThemeHook);
    }

    IntPtr ThemeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int SettingChange = 0x001A;
        if (msg != SettingChange || _theme != "system")
            return IntPtr.Zero;
        string? key = Marshal.PtrToStringAuto(lParam);
        if (key == "ImmersiveColorSet")
            Dispatcher.BeginInvoke(ApplyTheme);
        return IntPtr.Zero;
    }

    public void RaiseFromShow() => ShowFromTray();

    public void ToggleFromSocket() => ToggleFromTray();

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    void ApplyCaption()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        int dark = _colors.Dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        int caption = _colors.Dark ? 0x0029221E : 0x00F3F3F3;
        int text = _colors.Dark ? 0x00EDEAE8 : 0x001C1C1C;
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, 36, ref text, sizeof(int));
    }

    void AddRule()
    {
        var rule = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8) };
        _rules.Add(rule);
        _left.Children.Add(rule);
    }

    BarMeter AddMeter(string title, bool tick, Color fill)
    {
        _left.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 6, 0, 2) });
        var meter = new BarMeter { Height = 22, Tick = tick, Fill = fill, Margin = new Thickness(0, 0, 0, 2) };
        _left.Children.Add(meter);
        return meter;
    }

    RadioButton ThemeButton(string label, string mode)
    {
        var button = new RadioButton { Content = label, Margin = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center, GroupName = "theme" };
        button.Checked += (_, _) =>
        {
            _theme = mode;
            AppSettings.RememberTheme(mode);
            ApplyTheme();
        };
        return button;
    }

    void Toggle()
    {
        if (_portError.Length > 0)
            return;
        var frame = _session.Snapshot().Frame;
        if (frame.State == "disconnected")
        {
            string mac = MacAddress.Join(_mac.Select(box => box.Text));
            if (!MacAddress.Complete(mac))
            {
                _settings.Visibility = Visibility.Visible;
                MarkMac();
                return;
            }
            _session.RequestConnect(SelectedBoard(), mac);
        }
        else
        {
            _session.RequestDisconnect();
        }
    }

    int SelectedBoard()
    {
        string? label = _boards.SelectedItem as string;
        foreach (var choice in BoardCatalog.BoardChoices)
        {
            if (choice.Name == label)
                return choice.Id;
        }
        return BoardCatalog.DefaultBoardId;
    }

    void Refresh()
    {
        if (!IsVisible)
        {
            var hidden = _session.Frame();
            bool hiddenRelease = hidden.State == "disconnecting";
            bool hiddenLink = hidden.State != "disconnected";
            string hiddenLabel = hiddenRelease ? "Disconnecting..." : hiddenLink ? "Disconnect" : "Connect";
            UpdateTray(hidden, hiddenRelease, hiddenLink, hiddenLabel);
            return;
        }
        var (frame, traces, strip) = _session.Snapshot();
        bool releasing = frame.State == "disconnecting";
        bool linked = frame.State != "disconnected";
        string connectLabel = releasing ? "Disconnecting..." : linked ? "Disconnect" : "Connect";
        bool portsDown = _portError.Length > 0;
        bool canConnect = !releasing && !portsDown;
        if (linked != _linked || _connect.Content as string != connectLabel || _connect.IsEnabled != canConnect)
        {
            _linked = linked;
            _connect.IsEnabled = canConnect;
            _connect.Content = connectLabel;
            foreach (var box in _mac)
                box.IsEnabled = !linked;
        }
        _detail.Text = portsDown ? _portError : Detail(frame);
        bool showList = !linked && _detail.Text.Length == 0;
        _deviceRow.Visibility = showList ? Visibility.Visible : Visibility.Hidden;
        _detail.Visibility = showList ? Visibility.Hidden : Visibility.Visible;
        _status.Text = portsDown ? "Ports unavailable" : frame.State switch
        {
            "disconnected" => "Disconnected",
            "disconnecting" => "Disconnecting...",
            "connecting" => frame.Reason == "reconnecting" ? "Reconnecting..." : "Connecting...",
            "warming" => "Warming up",
            _ => "Running",
        };
        _rebase.IsEnabled = frame.State is "warming" or "running";
        UpdateTray(frame, releasing, linked, connectLabel);
        ShowBattery(frame.State == "disconnected" ? null : frame.Battery);
        _focus.Value = frame.Focus;
        _relax.Value = frame.Relax;
        _movement.Value = frame.Movement;
        _focus.InvalidateVisual();
        _relax.InvalidateVisual();
        _movement.InvalidateVisual();
        for (int i = 0; i < _bands.Length; i++)
        {
            BandReading? band = frame.Bands?.FirstOrDefault(item => item.Name == FeatureEngine.Bands[i].Name);
            if (band == null)
            {
                _bandValues[i].Text = "—";
                _bands[i].Value = null;
            }
            else
            {
                _bandValues[i].Text = (band.Power * 100).ToString("0") + "%";
                _bands[i].Value = band.Power;
            }
            _bands[i].InvalidateVisual();
        }
        _trend.Rise = frame.HrRise;
        _trend.Bpm = frame.HeartRate;
        _trend.Samples = frame.Trend;
        _trend.Seconds = (int)Math.Round(_trendSlider.Value);
        _trend.Baseline = Baseline(frame);
        _trend.Colors = _colors;
        _trend.InvalidateVisual();
        if (frame.Oxygen == null)
        {
            _extra.Text = "";
        }
        else
        {
            _extra.Text = "Oxygen " + frame.Oxygen.Value.ToString("0") + "%";
        }
        _traces.Traces = traces;
        _traces.Strip = strip;
        _traces.Channels = frame.Channels;
        _traces.Colors = _colors;
        _traces.InvalidateVisual();
    }

    static string Detail(Reading frame)
    {
        var bits = new List<string>();
        if (frame.State == "connecting")
        {
            if (frame.BoardName.Length > 0)
                bits.Add(frame.BoardName);
            if (frame.Reason == "reconnecting")
                bits.Add("reconnecting");
        }
        else if (frame.State == "disconnecting")
        {
            if (frame.BoardName.Length > 0)
                bits.Add(frame.BoardName);
            bits.Add("releasing");
        }
        else if (frame.State == "disconnected")
        {
            if (frame.Reason is not ("" or "helper has no radio open"))
                bits.Add(frame.Reason);
        }
        else if (frame.Paused == true)
        {
            if (frame.BoardName.Length > 0)
                bits.Add(frame.BoardName);
            bits.Add("signal paused");
        }
        else
        {
            if (frame.BoardName.Length > 0)
                bits.Add(frame.BoardName);
            bits.Add("Contact " + (int)Math.Round(frame.Contact * 100) + "%");
            string extra = frame.Reason.StartsWith("warming up") ? frame.Reason["warming up".Length..].Trim(' ', '·') : frame.Reason;
            if (extra.Length > 0 && extra != "contact")
                bits.Add(extra);
        }
        return string.Join("  ·  ", bits.Where(bit => bit.Length > 0));
    }

    static string Baseline(Reading frame)
    {
        if (frame.State is "disconnected" or "connecting")
            return "";
        if (frame.HrBase == null)
            return frame.HeartRate == null ? "" : "Baseline calculating...";
        return "Baseline " + (int)Math.Round(frame.HrBase.Value);
    }

    void ShowBattery(double? value)
    {
        if (value == null)
        {
            _batteryIcon.Text = "";
            _batteryText.Text = "";
            return;
        }
        int percent = Math.Max(0, Math.Min(100, (int)Math.Round(value.Value)));
        _batteryText.Text = percent + "%";
        int step = Math.Min(10, percent / 10);
        _batteryIcon.Text = step >= 10 ? "\uE83F" : char.ConvertFromUtf32(0xE850 + step);
    }

    static double SecondsLabelWidth()
    {
        var text = new FormattedText(
            "180s",
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            12,
            Brushes.Black,
            1.0);
        return Math.Ceiling(text.Width) + 4;
    }

    void OnBands()
    {
        int seconds = Math.Max(2, Math.Min(20, (int)Math.Round(_bandSlider.Value)));
        _bandWindow.Text = seconds.ToString("0") + "s";
        _session.SetBandSeconds(seconds, seconds != _bandShown);
        _bandShown = seconds;
    }

    void OnTrend()
    {
        int seconds = Math.Max(15, Math.Min(180, (int)Math.Round(_trendSlider.Value)));
        _trendWindow.Text = seconds.ToString("0") + "s";
        _session.SetTrendSeconds(seconds, seconds != _trendShown);
        _trendShown = seconds;
    }

    void OnMacText(int index, TextCompositionEventArgs e)
    {
        e.Handled = true;
        string typed = new string(e.Text.ToUpperInvariant().Where(ch => Hex.Contains(ch)).ToArray());
        if (typed.Length == 0)
            return;
        PutMac(index, typed);
        MarkMac();
    }

    void OnMacKey(int index, KeyEventArgs e)
    {
        if (e.Key != Key.Back)
            return;
        e.Handled = true;
        if (_mac[index].Text.Length > 0)
            _mac[index].Text = _mac[index].Text[..^1];
        else if (index > 0)
        {
            _mac[index - 1].Focus();
            if (_mac[index - 1].Text.Length > 0)
                _mac[index - 1].Text = _mac[index - 1].Text[..^1];
        }
        MarkMac();
    }

    void OnMacPaste(int index, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        if (!e.DataObject.GetDataPresent(DataFormats.Text))
            return;
        string text = e.DataObject.GetData(DataFormats.Text) as string ?? "";
        PutMac(index, MacAddress.Digits(text));
        MarkMac();
    }

    void PutMac(int index, string digits)
    {
        int cursor = index;
        foreach (char ch in digits)
        {
            if (cursor >= _mac.Length)
                break;
            if (_mac[cursor].Text.Length >= 2)
                cursor++;
            if (cursor >= _mac.Length)
                break;
            _mac[cursor].Text += ch;
            if (_mac[cursor].Text.Length >= 2)
                cursor++;
        }
        int focus = Math.Min(cursor, _mac.Length - 1);
        _mac[focus].Focus();
        _mac[focus].CaretIndex = _mac[focus].Text.Length;
    }

    void MarkMac()
    {
        string mac = MacAddress.Join(_mac.Select(box => box.Text));
        if (mac.Length == 0)
        {
            _macMark.Text = "";
            if (_boards != null)
                RememberChoice();
            return;
        }
        bool complete = MacAddress.Complete(mac);
        _macMark.Text = complete ? "\uE73E" : "\uE711";
        _macMark.Foreground = complete ? Brushes.MediumSeaGreen : Brushes.IndianRed;
        if (_boards != null)
            RememberChoice();
    }

    void RememberChoice()
    {
        if (_boards == null)
            return;
        AppSettings.Save(SelectedBoard(), MacAddress.Join(_mac.Select(box => box.Text)));
    }

    bool WantsDark()
    {
        if (_theme == "dark")
            return true;
        if (_theme == "light")
            return false;
        return Palette.SystemDark();
    }

    void InstallBrushes()
    {
        var colors = Palette.For(WantsDark());
        PaintBrushes(colors);
    }

    void PaintBrushes(Palette colors)
    {
        // A brush placed in the window resources is frozen, so each theme change replaces it.
        Put("NjBg", colors.Bg);
        Put("NjFg", colors.Fg);
        Put("NjMuted", colors.Muted);
        Put("NjField", colors.Field);
        Put("NjPanel", colors.Panel);
        Put("NjInput", colors.Input);
        Put("NjChip", colors.Chip);
        Put("NjChipHover", colors.Dark ? Color.FromRgb(0x54, 0x60, 0x74) : Color.FromRgb(0xe7, 0xed, 0xf3));
        Put("NjChipOn", colors.ChipOn);
        Put("NjChipEdge", colors.Dark ? Color.FromRgb(0x68, 0x74, 0x84) : colors.Faint);
        Put("NjChipOnEdge", colors.Dark ? Color.FromRgb(0xa8, 0xb7, 0xc8) : Color.FromRgb(0x8e, 0x9a, 0xab));
        Put("NjFaint", colors.Faint);
        Put("NjButton", colors.Button);
        Put("NjButtonHover", colors.Dark ? Color.FromRgb(0x4c, 0x55, 0x66) : Color.FromRgb(0xea, 0xee, 0xf3));
        Put("NjButtonDown", colors.ButtonDown);
        Put("NjTrack", colors.Track);
        Put("NjSliderTrack", colors.SliderTrack);
    }

    void Put(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    void ApplyTheme()
    {
        _colors = Palette.For(WantsDark());
        PaintBrushes(_colors);
        Background = (Brush)Resources["NjBg"];
        Root.Background = (Brush)Resources["NjBg"];
        var fg = (Brush)Resources["NjFg"];
        Foreground = fg;
        var muted = (Brush)Resources["NjMuted"];
        var host = (DependencyObject)Root;
        foreach (var block in FindText(host))
        {
            if (block == _macMark || InsideChrome(block))
                continue;
            block.Foreground = block == _detail || block == _extra || block == _disclaimer ? muted : fg;
        }
        foreach (var box in _mac)
        {
            box.Foreground = fg;
            box.CaretBrush = fg;
            box.Background = (Brush)Resources["NjInput"];
            box.BorderBrush = (Brush)Resources["NjChipEdge"];
        }
        if (_trayCloseLabel != null)
            _trayCloseLabel.Foreground = fg;
        _settings.Background = (Brush)Resources["NjPanel"];
        _settings.BorderBrush = (Brush)Resources["NjChipEdge"];
        _settings.BorderThickness = new Thickness(1);
        foreach (var rule in _rules)
            rule.Background = (Brush)Resources["NjFaint"];
        ApplyCaption();
        var track = _colors.Track;
        var ink = _colors.Ink;
        foreach (var meter in new[] { _focus, _relax, _movement }.Concat(_bands))
        {
            if (meter == null)
                continue;
            meter.Track = track;
            meter.Ink = ink;
            meter.InvalidateVisual();
        }
        if (_trend != null)
        {
            _trend.Colors = _colors;
            _trend.InvalidateVisual();
        }
        if (_traces != null)
        {
            _traces.Colors = _colors;
            _traces.InvalidateVisual();
        }
    }

    void UpdateTray(Reading frame, bool releasing, bool linked, string connectLabel)
    {
        bool streaming = frame.State is "warming" or "running";
        bool lost = streaming && frame.Paused == true;
        bool good = streaming && !lost && frame.Contact >= 0.5;
        string tip = lost
            ? "NeuroJack Radio - signal lost"
            : frame.State switch
            {
                "warming" or "running" => good ? "NeuroJack Radio - good contact" : "NeuroJack Radio - weak contact",
                "connecting" => "NeuroJack Radio - connecting",
                "disconnecting" => "NeuroJack Radio - disconnecting",
                _ => "NeuroJack Radio",
            };
        _tray.Apply(streaming, good, lost, tip, connectLabel, !releasing && _portError.Length == 0);
    }

    static bool InsideChrome(DependencyObject node)
    {
        for (DependencyObject? current = VisualTreeHelper.GetParent(node); current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button or ComboBox or ComboBoxItem or RadioButton or TextBox or Slider or Thumb or RepeatButton or ToggleButton)
                return true;
        }
        return false;
    }

    static IEnumerable<TextBlock> FindText(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>();
        foreach (var block in WalkText(root, seen))
            yield return block;
    }

    // The scroll viewer's content is a logical child before its template is applied.
    // A visual-only walk on the first paint misses those labels and leaves them black.
    static IEnumerable<TextBlock> WalkText(DependencyObject node, HashSet<DependencyObject> seen)
    {
        if (node is not Visual)
            yield break;
        if (!seen.Add(node))
            yield break;
        if (node is TextBlock block)
            yield return block;
        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is Visual next)
            {
                foreach (var nested in WalkText(next, seen))
                    yield return nested;
            }
        }
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            foreach (var nested in WalkText(VisualTreeHelper.GetChild(node, i), seen))
                yield return nested;
        }
    }
}

static class MacAddress
{
    const string Hex = "0123456789ABCDEF";

    public static string Digits(string text) => new string(text.ToUpperInvariant().Where(ch => Hex.Contains(ch)).Take(12).ToArray());

    public static string Format(string text)
    {
        string digits = Digits(text);
        var pairs = new List<string>();
        for (int i = 0; i < digits.Length; i += 2)
            pairs.Add(digits.Substring(i, Math.Min(2, digits.Length - i)));
        return string.Join(":", pairs);
    }

    public static string Join(IEnumerable<string> boxes)
    {
        var parts = boxes.Select(text => new string((text ?? "").ToUpperInvariant().Where(ch => Hex.Contains(ch)).Take(2).ToArray())).ToArray();
        if (parts.All(part => part.Length == 0))
            return "";
        return string.Join(":", parts);
    }

    public static bool Complete(string text)
    {
        if (text.Length == 0)
            return true;
        var parts = text.Split(':');
        if (parts.Length != 6)
            return false;
        return parts.All(part => part.Length == 2 && part.All(ch => Hex.Contains(ch)));
    }
}
