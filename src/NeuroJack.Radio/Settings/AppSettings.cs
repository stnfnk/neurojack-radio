using System.Text.Json.Nodes;

namespace NeuroJack.Radio;

static class AppSettings
{
    static readonly object Gate = new();
    public static string Path => Place("config", "neurojack.json");

    static string Place(string folderName, string fileName)
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, folderName);
        Directory.CreateDirectory(folder);
        string path = System.IO.Path.Combine(folder, fileName);
        string legacy = System.IO.Path.Combine(AppContext.BaseDirectory, fileName);
        if (!File.Exists(path) && File.Exists(legacy))
        {
            try { File.Move(legacy, path); }
            catch (IOException) { }
        }
        return path;
    }

    public static JsonObject Load()
    {
        lock (Gate)
            return Read();
    }

    public static void Save(int boardId, string mac)
    {
        Edit(data =>
        {
            data["board_id"] = boardId;
            data["mac"] = mac ?? "";
        });
    }

    public static void RememberBandSeconds(int seconds)
    {
        Edit(data => data["band_seconds"] = seconds);
    }

    public static void RememberTrendSeconds(int seconds)
    {
        Edit(data => data["trend_seconds"] = seconds);
    }

    public static void RememberTheme(string theme)
    {
        Edit(data => data["theme"] = NormalizeTheme(theme));
    }

    public static void RememberTrayOnClose(bool enabled)
    {
        Edit(data => data["tray_on_close"] = enabled);
    }

    public static int BoardId(JsonObject data)
    {
        try
        {
            return data["board_id"]?.GetValue<int>() ?? BoardCatalog.DefaultBoardId;
        }
        catch
        {
            return BoardCatalog.DefaultBoardId;
        }
    }

    public static string Mac(JsonObject data) => data["mac"]?.GetValue<string>() ?? "";

    public static string Theme(JsonObject data) => NormalizeTheme(data["theme"]?.GetValue<string>() ?? "system");

    public static bool TrayOnClose(JsonObject data)
    {
        try
        {
            return data["tray_on_close"]?.GetValue<bool>() ?? true;
        }
        catch
        {
            return true;
        }
    }

    static string NormalizeTheme(string? theme) => theme is "dark" or "light" or "system" ? theme : "system";

    public static int BandSeconds(JsonObject data) => Clamp(ReadInt(data, "band_seconds", 10), 2, 20);

    public static int TrendSeconds(JsonObject data) => Clamp(ReadInt(data, "trend_seconds", 60), 15, 180);

    static int ReadInt(JsonObject data, string key, int fallback)
    {
        try
        {
            if (data[key] == null)
                return fallback;
            return (int)Math.Round(data[key]!.GetValue<double>());
        }
        catch
        {
            return fallback;
        }
    }

    static int Clamp(int value, int low, int high) => Math.Max(low, Math.Min(high, value));

    static JsonObject Defaults() => new()
    {
        ["board_id"] = BoardCatalog.DefaultBoardId,
        ["mac"] = "",
    };

    static void Edit(Action<JsonObject> change)
    {
        lock (Gate)
        {
            var data = Read();
            change(data);
            Write(data);
        }
    }

    static JsonObject Read()
    {
        if (!File.Exists(Path))
            return Defaults();
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path)) as JsonObject;
            if (node == null)
                return Defaults();
            if (node["board_id"] == null)
                node["board_id"] = BoardCatalog.DefaultBoardId;
            if (node["mac"] == null)
                node["mac"] = "";
            return node;
        }
        catch (Exception ex)
        {
            RadioLog.Warning("neurojack", "could not read " + Path + " " + ex.Message);
            return Defaults();
        }
    }

    static void Write(JsonObject data)
    {
        string path = Path;
        string temp = path + ".tmp";
        File.WriteAllText(temp, data.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }
}
