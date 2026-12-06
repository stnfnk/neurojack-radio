using System.IO;
using System.Text;

namespace NeuroJack.Radio;

static class RadioLog
{
    const int Cap = 1_000_000;
    static readonly object Gate = new();
    static StreamWriter? _writer;
    static string _path = "";

    public static void Start()
    {
        string path = Place("logs", "neurojack.log");
        lock (Gate)
        {
            Trim(path);
            Open(path);
        }
        AttachBrainFlow(path);
    }

    public static void Info(string name, string message) => Write("INFO", name, message);

    public static void Warning(string name, string message) => Write("WARNING", name, message);

    public static void Error(string name, string message, Exception? ex = null)
    {
        if (ex != null)
            message = message + " " + ex;
        Write("ERROR", name, message);
    }

    static void Write(string level, string name, string message)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss,fff") + " " + level + " " + name + " " + message;
        string rotated = "";
        lock (Gate)
        {
            if (_writer != null && _writer.BaseStream.CanSeek && _writer.BaseStream.Length >= Cap)
            {
                string path = _path;
                _writer.Dispose();
                _writer = null;
                Trim(path);
                Open(path);
                rotated = path;
            }
            _writer?.WriteLine(line);
        }
        if (rotated.Length > 0)
            AttachBrainFlow(rotated);
        try
        {
            Console.Out.WriteLine(line);
        }
        catch (IOException)
        {
        }
    }

    static string Place(string folderName, string fileName)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, folderName);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, fileName);
        string legacy = Path.Combine(AppContext.BaseDirectory, fileName);
        if (!File.Exists(path) && File.Exists(legacy))
        {
            try { File.Move(legacy, path); }
            catch (IOException) { }
        }
        string oldPrevious = legacy + ".1";
        string previous = path + ".1";
        if (!File.Exists(previous) && File.Exists(oldPrevious))
        {
            try { File.Move(oldPrevious, previous); }
            catch (IOException) { }
        }
        return path;
    }

    static void Open(string path)
    {
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        _path = path;
    }

    static void AttachBrainFlow(string path)
    {
        try
        {
            // BrainFlow opens this file without sharing, so it cannot attach while we are writing it.
            // The Python radio tries the same call and continues when the native logger refuses.
            brainflow.BoardShim.set_log_file(path);
            brainflow.BoardShim.set_log_level((int)brainflow.LogLevels.LEVEL_INFO);
        }
        catch (Exception)
        {
        }
    }

    static void Trim(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < Cap)
                return;
            string previous = path + ".1";
            if (File.Exists(previous))
                File.Delete(previous);
            File.Move(path, previous);
        }
        catch (IOException)
        {
        }
    }
}
