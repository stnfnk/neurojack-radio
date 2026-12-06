using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using brainflow;

namespace NeuroJack.Radio;

static class RadioHost
{
    const string VersionLabel = "1.0";
    public const string WindowTitle = "NeuroJack Radio " + VersionLabel;
    static Mutex? _instance;

    const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetDefaultDllDirectories(uint directoryFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr AddDllDirectory(string newDirectory);

    public static int? Start(string[] args, Application app)
    {
        PrepareNativeLibraries();
        if (Has(args, "--describe"))
        {
            int? described = OptionalInt(args, "--describe");
            if (described == null && args.Length >= 2 && int.TryParse(args[1], out int positional))
                described = positional;
            return BoardCatalog.DescribeMain(described ?? IntArg(args, "--board", BoardCatalog.DefaultBoardId));
        }
        AttachOutput();
        RadioLog.Start();
        if (Has(args, "--frame-check"))
            return FrameCheck();
        if (Has(args, "--probe"))
            return Probe(IntArg(args, "--board", BoardCatalog.DefaultBoardId));
        if (!TryOwnInstance())
        {
            if (ReachRunningRadio())
                RadioLog.Info("neurojack", "another helper is already running");
            else
                RadioLog.Warning("neurojack", "the radio is already running, but the window did not answer");
            return 0;
        }
        var session = new RadioSession();
        MainWindow? window = null;
        var server = new FrameServer(session, () =>
        {
            if (window == null)
                return;
            window.Dispatcher.BeginInvoke(window.RaiseFromShow);
        }, () =>
        {
            if (window == null)
                return;
            window.Dispatcher.BeginInvoke(window.ToggleFromSocket);
        });
        session.Start();
        bool listening = server.Start();
        string portError = listening ? "" : server.BindFailure.Length > 0 ? server.BindFailure : "Plugin ports did not open";
        window = new MainWindow(session, () =>
        {
            session.RequestDisconnect();
            session.Stop();
            if (!session.Join(TimeSpan.FromSeconds(30)))
                RadioLog.Warning("neurojack", "the radio was still open when the window closed");
            server.Stop();
        }, portError);
        app.ShutdownMode = ShutdownMode.OnMainWindowClose;
        app.MainWindow = window;
        window.Show();
        return null;
    }

    static void PrepareNativeLibraries()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "native");
        if (!Directory.Exists(folder))
            return;
        SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs);
        AddDllDirectory(folder);
    }

    static int FrameCheck()
    {
        var session = new RadioSession();
        var server = new FrameServer(session, () => { });
        session.Start();
        if (!server.Start())
        {
            string reason = server.BindFailure.Length > 0 ? server.BindFailure : "plugin ports did not open";
            RadioLog.Error("neurojack", reason);
            session.RequestDisconnect();
            session.Stop();
            session.Join(TimeSpan.FromSeconds(5));
            server.Stop();
            Console.WriteLine(reason);
            return 1;
        }
        Thread.Sleep(400);
        session.RequestConnect((int)BoardIds.SYNTHETIC_BOARD, "");
        var deadline = DateTime.UtcNow.AddSeconds(12);
        Reading frame = session.Snapshot().Frame;
        while (DateTime.UtcNow < deadline)
        {
            frame = session.Snapshot().Frame;
            if (frame.State is "warming" or "running" && frame.Channels.Count > 0)
            {
                Thread.Sleep(2000);
                frame = session.Snapshot().Frame;
                break;
            }
            Thread.Sleep(250);
        }
        session.RequestDisconnect();
        session.Stop();
        session.Join(TimeSpan.FromSeconds(30));
        server.Stop();
        Console.WriteLine(FrameJson.Public(frame).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return frame.Channels.Count > 0 ? 0 : 1;
    }

    static int Probe(int boardId)
    {
        var settings = AppSettings.Load();
        var session = new RadioSession();
        session.Start();
        string mac = AppSettings.Mac(settings);
        RadioLog.Info(
            "neurojack",
            "probe board " + boardId + " (" + (boardId == (int)BoardIds.MUSE_S_BOARD ? "Muse S" : boardId.ToString())
            + ") against Athena " + (int)BoardIds.MUSE_S_ATHENA_BOARD);
        session.RequestConnect(boardId, mac);
        var deadline = DateTime.UtcNow.AddSeconds(40);
        Reading? last = null;
        bool opened = false;
        while (DateTime.UtcNow < deadline)
        {
            last = session.Snapshot().Frame;
            if (last.State is "warming" or "running" && last.Channels.Count > 0)
                break;
            if (last.State is "connecting" or "warming" or "running" or "disconnecting")
                opened = true;
            if (opened && last.State == "disconnected")
                break;
            Thread.Sleep(500);
        }
        session.RequestDisconnect();
        session.Stop();
        session.Join(TimeSpan.FromSeconds(30));
        Console.WriteLine(last == null
            ? "{}"
            : FrameJson.Public(last).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        if (last == null || last.State == "disconnected")
        {
            RadioLog.Info("neurojack", "probe finished without samples. board requested " + boardId);
            return 1;
        }
        var counts = new Dictionary<string, (int Live, int Total)>();
        foreach (var channel in last.Channels)
        {
            counts.TryGetValue(channel.Kind, out var count);
            counts[channel.Kind] = (count.Live + (channel.Live ? 1 : 0), count.Total + 1);
        }
        RadioLog.Info("neurojack", "probe counts " + string.Join(", ", counts.Select(pair => pair.Key + " " + pair.Value.Live + "/" + pair.Value.Total)));
        return 0;
    }

    static bool TryOwnInstance()
    {
        var mutex = new Mutex(false, @"Local\NeuroJack.Radio");
        try
        {
            if (!mutex.WaitOne(0))
            {
                mutex.Dispose();
                return false;
            }
        }
        catch (AbandonedMutexException)
        {
        }
        _instance = mutex;
        return _instance != null;
    }

    static bool ReachRunningRadio()
    {
        var deadline = DateTime.UtcNow.AddSeconds(1.2);
        while (true)
        {
            if (FrameServer.HandoffShow())
                return true;
            if (DateTime.UtcNow >= deadline)
                return false;
            Thread.Sleep(150);
        }
    }

    static void AttachOutput()
    {
        if (!AttachConsole(-1))
            return;
        try
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }
        catch (IOException)
        {
        }
    }

    static bool Has(string[] args, string name) => args.Any(arg => arg == name);

    static int IntArg(string[] args, string name, int fallback)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name && int.TryParse(args[i + 1], out int value))
                return value;
        }
        return fallback;
    }

    static int? OptionalInt(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name && int.TryParse(args[i + 1], out int value))
                return value;
        }
        return null;
    }
}
