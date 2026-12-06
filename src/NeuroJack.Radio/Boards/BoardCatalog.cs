using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using brainflow;

namespace NeuroJack.Radio;

sealed class PresetInfo
{
    public int Preset;
    public string Kind = "extra";
    public int SamplingRate;
    public List<int> Eeg = new();
    public List<string> EegNames = new();
    public List<int> Ppg = new();
    public List<int> Gyro = new();
    public int? Battery;
    public int? Timestamp;
    public JsonElement Descr;
}

sealed class BoardInfo : IDisposable
{
    public int BoardId;
    public string Name = "";
    public List<PresetInfo> Presets = new();
    public JsonDocument? Document;

    public void Dispose() => Document?.Dispose();
}

static class BoardCatalog
{
    public const int WsPort = 8765;
    public const int TcpPort = 8766;
    public const string Host = "127.0.0.1";

    public static int DefaultBoardId => (int)BoardIds.MUSE_S_BOARD;

    public static readonly int[] MusePpgBoards =
    {
        (int)BoardIds.MUSE_S_BOARD,
        (int)BoardIds.MUSE_2_BOARD,
        (int)BoardIds.MUSE_S_BLED_BOARD,
        (int)BoardIds.MUSE_2_BLED_BOARD,
    };

    static readonly (int Id, string Name)[] Choices =
    {
        ((int)BoardIds.MUSE_S_BOARD, "Muse S"),
        ((int)BoardIds.MUSE_2_BOARD, "Muse 2"),
        ((int)BoardIds.MUSE_2016_BOARD, "Muse 2016"),
        ((int)BoardIds.MUSE_S_BLED_BOARD, "Muse S (BLED dongle)"),
        ((int)BoardIds.MUSE_2_BLED_BOARD, "Muse 2 (BLED dongle)"),
        ((int)BoardIds.MUSE_S_ATHENA_BOARD, "Muse S Athena"),
        ((int)BoardIds.SYNTHETIC_BOARD, "Synthetic Board"),
    };

    public static IReadOnlyList<(int Id, string Name)> BoardChoices => Choices;

    public static string BoardName(int boardId)
    {
        foreach (var choice in Choices)
        {
            if (choice.Id == boardId)
                return choice.Name;
        }
        return "Board " + boardId;
    }

    public static bool IsMusePpg(int boardId)
    {
        foreach (int id in MusePpgBoards)
        {
            if (id == boardId)
                return true;
        }
        return false;
    }

    public static BoardInfo Describe(int boardId)
    {
        string payload = DescribeChild(boardId);
        var info = new BoardInfo { BoardId = boardId, Name = BoardName(boardId) };
        if (string.IsNullOrWhiteSpace(payload))
            return info;
        var document = JsonDocument.Parse(payload);
        info.Document = document;
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return info;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("descr", out var descr))
                continue;
            int preset = item.TryGetProperty("preset", out var presetEl) ? ReadInt(presetEl, 0) : 0;
            var eeg = ReadIndexes(descr, "eeg_channels");
            info.Presets.Add(new PresetInfo
            {
                Preset = preset,
                Kind = preset switch
                {
                    0 => "default",
                    1 => "auxiliary",
                    2 => "ancillary",
                    _ => "extra",
                },
                SamplingRate = descr.TryGetProperty("sampling_rate", out var rate) ? ReadInt(rate, 0) : 0,
                Eeg = eeg,
                EegNames = EegNames(descr, eeg.Count),
                Ppg = ReadIndexes(descr, "ppg_channels"),
                Gyro = ReadIndexes(descr, "gyro_channels"),
                Battery = ReadOptionalInt(descr, "battery_channel"),
                Timestamp = ReadOptionalInt(descr, "timestamp_channel"),
                Descr = descr,
            });
        }
        return info;
    }

    public static (int Red, int Infrared)? OxygenPair(JsonElement descr)
    {
        int? red = null;
        int? infrared = null;
        foreach (var prop in descr.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Array)
                continue;
            string namesKey = prop.Name.Replace("_channels", "_names");
            if (!descr.TryGetProperty(namesKey, out var namesEl))
                continue;
            var indexes = IntList(prop.Value);
            var labels = NameList(namesEl);
            int count = Math.Min(indexes.Count, labels.Count);
            for (int i = 0; i < count; i++)
            {
                string label = labels[i].Trim().ToLowerInvariant();
                if (label.Contains("infrared") || label is "ir" or "ir led")
                    infrared = indexes[i];
                else if (label.Contains("red"))
                    red = indexes[i];
            }
        }
        if (red == null || infrared == null)
            return null;
        return (red.Value, infrared.Value);
    }

    public static int DescribeMain(int boardId)
    {
        try
        {
            BoardShim.set_log_level((int)LogLevels.LEVEL_OFF);
        }
        catch
        {
        }
        var found = new JsonArray();
        for (int preset = 0; preset <= 2; preset++)
        {
            string? raw = TryDescr(boardId, preset);
            if (raw == null)
                break;
            JsonNode? descr;
            try
            {
                descr = JsonNode.Parse(raw);
            }
            catch
            {
                break;
            }
            found.Add(new JsonObject
            {
                ["preset"] = preset,
                ["descr"] = descr,
            });
        }
        Console.Out.WriteLine(found.ToJsonString());
        Console.Out.Flush();
        return 0;
    }

    static string DescribeChild(int boardId)
    {
        string exe = Environment.ProcessPath ?? "";
        if (exe.Length == 0)
            return "[]";
        var start = new ProcessStartInfo(exe, "--describe " + boardId)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Directory.GetCurrentDirectory(),
        };
        try
        {
            using var process = Process.Start(start);
            if (process == null)
                return "[]";
            if (!process.WaitForExit(30_000))
            {
                try { process.Kill(true); } catch { }
                return "[]";
            }
            string stdout = process.StandardOutput.ReadToEnd();
            string? last = null;
            foreach (string line in stdout.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith('['))
                    last = trimmed;
            }
            return last ?? "[]";
        }
        catch (Exception ex)
        {
            RadioLog.Warning("neurojack", "board describe failed: " + ex.Message);
            return "[]";
        }
    }

    static string? TryDescr(int boardId, int preset)
    {
        var bytes = new byte[16000];
        var len = new int[1];
        int res = BoardControllerLibrary.get_board_descr(boardId, preset, bytes, len, bytes.Length);
        if (res != (int)BrainFlowExitCodes.STATUS_OK || len[0] <= 0)
            return null;
        return Encoding.UTF8.GetString(bytes, 0, Math.Min(len[0], bytes.Length));
    }

    static List<int> ReadIndexes(JsonElement descr, string key)
    {
        if (!descr.TryGetProperty(key, out var value))
            return new List<int>();
        if (value.ValueKind == JsonValueKind.Number)
            return new List<int> { ReadInt(value, 0) };
        if (value.ValueKind != JsonValueKind.Array)
            return new List<int>();
        return IntList(value);
    }

    static List<int> IntList(JsonElement value)
    {
        var list = new List<int>();
        if (value.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number)
                list.Add(ReadInt(item, 0));
        }
        return list;
    }

    static List<string> EegNames(JsonElement descr, int count)
    {
        var names = new List<string>();
        if (descr.TryGetProperty("eeg_names", out var raw))
            names.AddRange(NameList(raw));
        while (names.Count < count)
            names.Add("EEG " + (names.Count + 1));
        if (names.Count > count)
            names.RemoveRange(count, names.Count - count);
        return names;
    }

    static List<string> NameList(JsonElement raw)
    {
        var names = new List<string>();
        if (raw.ValueKind == JsonValueKind.String)
        {
            foreach (string part in (raw.GetString() ?? "").Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0)
                    names.Add(trimmed);
            }
            return names;
        }
        if (raw.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in raw.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    names.Add(item.GetString() ?? "");
                else
                    names.Add(item.ToString());
            }
        }
        return names;
    }

    static int? ReadOptionalInt(JsonElement descr, string key)
    {
        if (!descr.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number)
            return null;
        return ReadInt(value, 0);
    }

    static int ReadInt(JsonElement value, int fallback)
    {
        if (value.ValueKind != JsonValueKind.Number)
            return fallback;
        if (value.TryGetInt32(out int whole))
            return whole;
        return (int)Math.Round(value.GetDouble());
    }
}
