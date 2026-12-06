using System.Text.Json.Nodes;
using brainflow;

namespace NeuroJack.Radio;

sealed class RadioSession
{
    const double ReconnectSeconds = 3.0;
    const double BaselineGapSeconds = 20.0;
    static readonly long PollTicks = System.Diagnostics.Stopwatch.Frequency / FeatureEngine.PollHz;

    readonly object _lock = new();
    readonly ManualResetEvent _stop = new(false);
    readonly AutoResetEvent _wake = new(false);
    readonly Thread _thread;
    readonly FeatureEngine _engine = new();

    int? _wantId;
    string _wantMac = "";
    string _notice = "";
    bool _disconnect;
    bool _open;
    int _epoch;
    double? _signalLostAt;
    bool _rebase;
    bool _heartBaseLogged;
    double _bandSeconds;
    Reading _frame;
    Dictionary<string, double[]> _traces = new();
    bool _draw = true;
    List<double> _contactStrip = new();

    public RadioSession()
    {
        var saved = AppSettings.Load();
        _bandSeconds = AppSettings.BandSeconds(saved);
        _engine.BandSeconds = _bandSeconds;
        _frame = DisconnectedFrame();
        _thread = new Thread(Run) { IsBackground = true, Name = "neurojack-session" };
    }

    public void Start() => _thread.Start();

    public void RequestConnect(int boardId, string mac)
    {
        lock (_lock)
        {
            _wantId = boardId;
            _wantMac = (mac ?? "").Trim();
            _notice = "";
            _disconnect = false;
            _epoch++;
            _signalLostAt = null;
            _rebase = false;
            _engine.Reset();
            _engine.BandSeconds = _bandSeconds;
            _frame = ConnectingFrame(_wantId.Value);
            _traces = new Dictionary<string, double[]>();
            _contactStrip = new List<double>();
        }
        _wake.Set();
    }

    public void SetBandSeconds(double seconds, bool persist)
    {
        seconds = Math.Max(2, Math.Min(20, seconds));
        lock (_lock)
        {
            _bandSeconds = seconds;
            if (Math.Abs(_engine.BandSeconds - seconds) > 0.01)
                _engine.InvalidateBandPowers();
            _engine.BandSeconds = seconds;
        }
        if (persist)
            AppSettings.RememberBandSeconds((int)Math.Round(seconds));
    }

    public void SetTrendSeconds(double seconds, bool persist)
    {
        if (!persist)
            return;
        int saved = (int)Math.Round(Math.Max(15, Math.Min(180, seconds)));
        AppSettings.RememberTrendSeconds(saved);
    }

    public void RequestRebase()
    {
        lock (_lock)
            _rebase = true;
    }

    public void RequestDisconnect()
    {
        lock (_lock)
        {
            _disconnect = true;
            _epoch++;
            _wantId = null;
            _notice = "";
            _signalLostAt = null;
            if (_open)
            {
                var releasing = DisconnectedFrame();
                releasing.State = "disconnecting";
                releasing.BoardId = _frame.BoardId;
                releasing.BoardName = _frame.BoardName;
                releasing.Reason = "releasing the radio";
                _frame = releasing;
            }
            else
            {
                _frame = DisconnectedFrame();
            }
            _traces = new Dictionary<string, double[]>();
            _contactStrip = new List<double>();
        }
        _wake.Set();
    }

    public void Stop()
    {
        _stop.Set();
        _wake.Set();
    }

    public bool Join(TimeSpan timeout) => _thread.Join(timeout);

    public void SetDraw(bool draw)
    {
        lock (_lock)
            _draw = draw;
    }

    public Reading Frame()
    {
        lock (_lock)
            return Clone(_frame);
    }

    public (Reading Frame, Dictionary<string, double[]> Traces, List<double> Strip) Snapshot()
    {
        lock (_lock)
        {
            return (Clone(_frame), _traces.ToDictionary(pair => pair.Key, pair => (double[])pair.Value.Clone()), new List<double>(_contactStrip));
        }
    }

    public JsonObject PublicFrame()
    {
        Reading frame;
        lock (_lock)
            frame = Clone(_frame);
        return FrameJson.Public(frame);
    }

    public JsonObject History(string? series, object? seconds, object? at)
    {
        string name = (series ?? "bands").Trim().ToLowerInvariant();
        double span = 30;
        if (seconds != null && double.TryParse(Convert.ToString(seconds, System.Globalization.CultureInfo.InvariantCulture), out double parsed))
            span = parsed;
        span = Math.Max(1, Math.Min(FeatureEngine.HistoryKeepSeconds, span));
        double? when = null;
        if (at != null && Convert.ToString(at) != "")
        {
            if (double.TryParse(Convert.ToString(at, System.Globalization.CultureInfo.InvariantCulture), out double moment))
                when = moment;
        }
        JsonObject body;
        if (name == "bands")
            body = _engine.BandHistory(span, when);
        else if (name == "gyro")
            body = _engine.GyroHistory(span, when);
        else if (name == "contact")
            body = _engine.ContactHistory(span, when);
        else if (name == "movement")
            body = _engine.MovementHistory(span, when);
        else if (name == "focus")
            body = _engine.FocusHistory(span, when);
        else if (name == "relax")
            body = _engine.RelaxHistory(span, when);
        else if (name == "heart")
            body = _engine.HeartHistory(span, when);
        else if (name == "traces")
        {
            body = new JsonObject();
            if (when != null)
            {
                body["traces"] = new JsonObject();
                body["error"] = "traces only cover the live picture";
            }
            else
            {
                var traces = new JsonObject();
                lock (_lock)
                {
                    foreach (var pair in _traces)
                        traces[pair.Key] = NumberArray(pair.Value);
                }
                body["traces"] = traces;
            }
        }
        else
        {
            body = new JsonObject { ["error"] = "unknown series" };
        }
        body["cmd"] = "history";
        body["series"] = name;
        body["seconds"] = span;
        body["kept"] = FeatureEngine.HistoryKeepSeconds;
        if (when != null)
            body["at"] = when.Value;
        return body;
    }

    void Run()
    {
        while (!_stop.WaitOne(0))
        {
            int? boardId;
            string mac;
            int epoch;
            lock (_lock)
            {
                boardId = _wantId;
                mac = _wantMac;
                epoch = _epoch;
                _disconnect = false;
            }
            if (boardId == null)
            {
                PublishDisconnected();
                _wake.WaitOne(500);
                continue;
            }
            PublishConnecting(boardId.Value);
            if (Aborted(boardId.Value, epoch))
                continue;
            Stream(boardId.Value, mac, epoch);
        }
    }

    bool Aborted(int boardId, int epoch)
    {
        lock (_lock)
        {
            return _stop.WaitOne(0) || _disconnect || _epoch != epoch || _wantId != boardId;
        }
    }

    bool Pause(double seconds, int boardId, int epoch)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!Aborted(boardId, epoch))
        {
            double remaining = (deadline - DateTime.UtcNow).TotalSeconds;
            if (remaining <= 0)
                return true;
            if (_stop.WaitOne(TimeSpan.FromSeconds(Math.Min(0.05, remaining))))
                return false;
        }
        return false;
    }

    void PublishDisconnected()
    {
        lock (_lock)
        {
            if (_wantId != null)
                return;
            var frame = DisconnectedFrame();
            if (_notice.Length > 0)
                frame.Reason = _notice;
            _frame = frame;
            _traces = new Dictionary<string, double[]>();
            _contactStrip = new List<double>();
        }
    }

    void GiveUp(int boardId, int epoch)
    {
        lock (_lock)
        {
            if (_epoch != epoch || _wantId != boardId)
                return;
            _wantId = null;
            _notice = "Address not found";
            var frame = DisconnectedFrame();
            frame.Reason = _notice;
            _frame = frame;
            _traces = new Dictionary<string, double[]>();
            _contactStrip = new List<double>();
        }
    }

    void PublishConnecting(int boardId)
    {
        lock (_lock)
        {
            if (_wantId != boardId)
                return;
            if (_traces.Count > 0 || _frame.State is "running" or "warming")
            {
                var frame = Clone(_frame);
                frame.State = "connecting";
                frame.Reason = "reconnecting";
                frame.Paused = true;
                frame.BoardId = boardId;
                frame.BoardName = BoardCatalog.BoardName(boardId);
                _frame = frame;
                return;
            }
            _frame = ConnectingFrame(boardId);
            _traces = new Dictionary<string, double[]>();
            _contactStrip = new List<double>();
        }
    }

    void Stream(int boardId, string mac, int epoch)
    {
        _heartBaseLogged = false;
        using var info = BoardCatalog.Describe(boardId);
        RadioLog.Info("neurojack.session", "opening board " + boardId + " (" + info.Name + ") mac=" + (mac.Length == 0 ? "-" : mac)
            + " presets=" + string.Join(",", info.Presets.Select(preset => preset.Preset + ":" + preset.Kind + "@" + preset.SamplingRate)));
        var parameters = new BrainFlowInputParams { timeout = 20 };
        if (mac.Length > 0)
            parameters.mac_address = mac;
        if (BoardCatalog.IsMusePpg(boardId))
            parameters.other_info = "preset=p61";
        var board = new BoardShim(boardId, parameters);
        bool signalGone = false;
        lock (_lock)
            _open = true;
        try
        {
            if (Aborted(boardId, epoch))
                return;
            board.prepare_session();
            if (Aborted(boardId, epoch))
            {
                RadioLog.Info("neurojack.session", "connection cancelled for board " + boardId);
                return;
            }
            board.start_stream(450000);
            if (!Pause(BoardCatalog.IsMusePpg(boardId) ? 2.0 : 0.5, boardId, epoch))
            {
                RadioLog.Info("neurojack.session", "connection cancelled for board " + boardId);
                return;
            }
            if (BoardCatalog.IsMusePpg(boardId) && !AncillaryHasSamples(board))
            {
                RadioLog.Info("neurojack.session", "ancillary PPG empty after preset=p61, sending p50 then p61");
                board.config_board("p50");
                if (!Pause(0.4, boardId, epoch))
                    return;
                board.config_board("p61");
                if (!Pause(2.0, boardId, epoch))
                    return;
            }
            signalGone = ReadLoop(board, info, mac, epoch);
        }
        catch (Exception ex)
        {
            if (Aborted(boardId, epoch))
                RadioLog.Info("neurojack.session", "connection cancelled for board " + boardId);
            else if (mac.Length > 0)
            {
                RadioLog.Error("neurojack.session", "board " + boardId + " was not found at " + mac, ex);
                GiveUp(boardId, epoch);
            }
            else
            {
                RadioLog.Error("neurojack.session", "board " + boardId + " failed", ex);
                PublishConnecting(boardId);
                Pause(2.0, boardId, epoch);
            }
        }
        finally
        {
            Release(board, boardId, signalGone);
            lock (_lock)
                _open = false;
            RadioLog.Info("neurojack.session", "radio closed for board " + boardId);
        }
    }

    bool ReadLoop(BoardShim board, BoardInfo info, string mac, int epoch)
    {
        double? lastStamp = null;
        double lastChange = Mono();
        bool saved = false;
        long nextPoll = System.Diagnostics.Stopwatch.GetTimestamp() + PollTicks;
        var packets = new Dictionary<string, SampleRing>();
        foreach (var preset in info.Presets)
            packets[preset.Kind] = new SampleRing();
        while (!_stop.WaitOne(0))
        {
            if (Aborted(info.BoardId, epoch))
                return false;
            double? newest = null;
            foreach (var preset in info.Presets)
            {
                var ring = packets[preset.Kind];
                int keep = KeepSamples(preset);
                try
                {
                    for (int pass = 0; pass < 32; pass++)
                    {
                        int have = board.get_board_data_count(preset.Preset);
                        if (have <= 0)
                            break;
                        // Drain only the samples that arrived. get_board_data removes them,
                        // so the next poll does not copy the window again. The ring keeps
                        // the stretch the band bars and the other features read.
                        int take = Math.Min(have, Math.Max(keep, 256));
                        var chunk = board.get_board_data(take, preset.Preset);
                        if (chunk == null || chunk.GetLength(1) == 0)
                            break;
                        ring.Append(chunk, keep);
                        if (preset.Timestamp != null)
                        {
                            double stamp = ring.Latest(preset.Timestamp.Value);
                            if (!double.IsNaN(stamp) && (newest == null || stamp > newest))
                                newest = stamp;
                        }
                        if (chunk.GetLength(1) >= have)
                            break;
                    }
                }
                catch
                {
                }
            }
            bool fresh = false;
            double now = Mono();
            if (newest != null && newest != lastStamp)
            {
                if (_signalLostAt != null)
                    ResumeBaseline(now);
                lastStamp = newest;
                lastChange = now;
                fresh = true;
                if (!saved)
                {
                    AppSettings.Save(info.BoardId, mac);
                    saved = true;
                    RadioLog.Info("neurojack.session", "streaming board " + info.BoardId + " " + info.Name);
                }
            }
            else if (now - lastChange <= 1.0)
            {
                fresh = true;
            }
            else if (lastStamp != null && _signalLostAt == null)
            {
                _signalLostAt = lastChange;
                RadioLog.Warning("neurojack.session", "signal paused");
            }
            double quiet = Mono() - lastChange;
            if (quiet > ReconnectSeconds)
            {
                RadioLog.Warning("neurojack.session", "no samples for " + quiet.ToString("0") + "s, reconnecting");
                return true;
            }
            bool rebase;
            lock (_lock)
            {
                rebase = _rebase;
                _rebase = false;
            }
            if (rebase)
            {
                _engine.Rebase();
                _heartBaseLogged = false;
                RadioLog.Info("neurojack.session", "baseline reset");
            }
            bool draw = Draw();
            Reading built = FromPackets(packets, info, fresh, draw);
            var traces = built.Traces;
            var strip = built.ContactStrip;
            built.BoardId = info.BoardId;
            built.BoardName = info.Name;
            if (!_heartBaseLogged && built.HrBase != null)
            {
                _heartBaseLogged = true;
                RadioLog.Info("neurojack.session", "heart baseline " + built.HrBase.Value.ToString("0") + " bpm");
            }
            lock (_lock)
            {
                if (_disconnect || _epoch != epoch || _wantId != info.BoardId)
                    return false;
                _frame = built;
                _traces = traces;
                _contactStrip = strip;
            }
            if (!WaitPoll(ref nextPoll))
                return false;
        }
        return false;
    }

    void ResumeBaseline(double now)
    {
        double? lostAt = _signalLostAt;
        _signalLostAt = null;
        if (lostAt == null)
            return;
        double gap = now - lostAt.Value;
        if (gap < BaselineGapSeconds)
        {
            RadioLog.Info("neurojack.session", "disconnected " + gap.ToString("0") + "s, keeping the baseline");
            return;
        }
        _engine.Reset();
        _engine.BandSeconds = _bandSeconds;
        _heartBaseLogged = false;
        RadioLog.Info("neurojack.session", "disconnected " + gap.ToString("0") + "s, starting warmup again");
    }

    bool Draw()
    {
        lock (_lock)
            return _draw;
    }

    Reading FromPackets(Dictionary<string, SampleRing> packets, BoardInfo info, bool fresh, bool draw)
    {
        double now = Mono();
        if (!fresh)
        {
            return _engine.Update(
                Array.Empty<double[]>(), Array.Empty<string>(), 0,
                Array.Empty<double[]>(), Array.Empty<string>(), 0,
                Array.Empty<double[]>(), Array.Empty<string>(), 0,
                null, null, false, draw, now);
        }
        double eegSeconds = _engine.EegSeconds(draw);
        double shown = draw ? FeatureEngine.TraceSeconds : 0;
        var (eeg, eegNames, eegSr) = PresetRows(packets, info, "eeg", eegSeconds);
        var (ppg, ppgNames, ppgSr) = PresetRows(packets, info, "ppg", Math.Max(4, shown));
        var (gyro, gyroNames, gyroSr) = PresetRows(packets, info, "gyro", Math.Max(FeatureEngine.MovementWindowSeconds, shown));
        bool synthetic = info.BoardId == (int)BoardIds.SYNTHETIC_BOARD;
        return _engine.Update(eeg, eegNames, eegSr, ppg, ppgNames, ppgSr, gyro, gyroNames, gyroSr, Battery(packets, info), Oxygen(packets, info), fresh, draw, now, !synthetic, synthetic);
    }

    static int KeepSamples(PresetInfo preset)
    {
        double seconds = 2;
        if (preset.Eeg.Count > 0)
            seconds = Math.Max(seconds, FeatureEngine.BandMaxSeconds);
        if (preset.Ppg.Count > 0)
            seconds = Math.Max(seconds, FeatureEngine.TraceSeconds);
        if (preset.Gyro.Count > 0)
            seconds = Math.Max(seconds, Math.Max(FeatureEngine.MovementWindowSeconds, FeatureEngine.TraceSeconds));
        if (BoardCatalog.OxygenPair(preset.Descr) != null)
            seconds = Math.Max(seconds, 8);
        int rate = preset.SamplingRate > 0 ? preset.SamplingRate : 1;
        return Math.Max(rate * 2, (int)Math.Ceiling(rate * seconds));
    }

    static (double[][] Rows, string[] Names, int Rate) PresetRows(Dictionary<string, SampleRing> packets, BoardInfo info, string key, double seconds)
    {
        foreach (var preset in info.Presets)
        {
            var indexes = key switch
            {
                "eeg" => preset.Eeg,
                "ppg" => preset.Ppg,
                "gyro" => preset.Gyro,
                _ => new List<int>(),
            };
            if (indexes.Count == 0)
                continue;
            packets.TryGetValue(preset.Kind, out var ring);
            var names = Labels(preset, key);
            if (ring == null || ring.Count == 0)
                return (EmptyRows(indexes.Count), names, preset.SamplingRate);
            int limit = preset.SamplingRate > 0 ? (int)Math.Ceiling(preset.SamplingRate * seconds) : ring.Count;
            var rows = new double[indexes.Count][];
            for (int i = 0; i < indexes.Count; i++)
                rows[i] = ring.Channel(indexes[i], limit);
            return (rows, names, preset.SamplingRate);
        }
        return (Array.Empty<double[]>(), Array.Empty<string>(), 0);
    }

    static string[] Labels(PresetInfo preset, string key)
    {
        if (key == "eeg")
        {
            var names = new List<string>(preset.EegNames);
            while (names.Count < preset.Eeg.Count)
                names.Add("EEG " + (names.Count + 1));
            return names.Take(preset.Eeg.Count).ToArray();
        }
        int count = key == "ppg" ? preset.Ppg.Count : preset.Gyro.Count;
        string prefix = key == "ppg" ? "PPG " : "Gyro ";
        return Enumerable.Range(1, count).Select(i => prefix + i).ToArray();
    }

    static double[][] EmptyRows(int count)
    {
        var rows = new double[count][];
        for (int i = 0; i < count; i++)
            rows[i] = Array.Empty<double>();
        return rows;
    }

    static double? Battery(Dictionary<string, SampleRing> packets, BoardInfo info)
    {
        foreach (var preset in info.Presets)
        {
            if (preset.Battery == null)
                continue;
            if (!packets.TryGetValue(preset.Kind, out var ring) || ring.Count == 0)
                continue;
            double value = ring.Latest(preset.Battery.Value);
            if (!double.IsNaN(value) && value >= 0 && value <= 100)
                return value;
        }
        return null;
    }

    static double? Oxygen(Dictionary<string, SampleRing> packets, BoardInfo info)
    {
        foreach (var preset in info.Presets)
        {
            var pair = BoardCatalog.OxygenPair(preset.Descr);
            if (pair == null)
                continue;
            if (!packets.TryGetValue(preset.Kind, out var ring) || ring.Count < 128)
                continue;
            int red = pair.Value.Red;
            int infrared = pair.Value.Infrared;
            int limit = Math.Max(128, preset.SamplingRate > 0 ? preset.SamplingRate * 8 : 128);
            var ir = ring.Channel(infrared, limit);
            var rd = ring.Channel(red, limit);
            if (ir.Length < 128 || rd.Length < 128)
                continue;
            try
            {
                double value = DataFilter.get_oxygen_level(ir, rd, preset.SamplingRate);
                if (value >= 70 && value <= 100)
                    return value;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    static bool AncillaryHasSamples(BoardShim board)
    {
        try
        {
            int have = board.get_board_data_count((int)BrainFlowPresets.ANCILLARY_PRESET);
            int count = Math.Min(256, Math.Max(have, 0));
            if (count < 16)
                return false;
            var data = board.get_current_board_data(count, (int)BrainFlowPresets.ANCILLARY_PRESET);
            return data != null && data.Length > 0 && data.GetLength(1) >= 16;
        }
        catch
        {
            return false;
        }
    }

    static void Release(BoardShim board, int boardId, bool signalGone)
    {
        // Muse stop_stream sends the halt only after start_stream. A cancelled
        // connect has the headset open and still needs that halt, or the band
        // stays busy for the next session. A dead signal cannot take the halt.
        if (!signalGone && boardId != (int)BoardIds.SYNTHETIC_BOARD)
        {
            try { board.config_board("h"); }
            catch (Exception ex)
            {
                RadioLog.Info("neurojack.session", "halt before release: " + ex.Message);
            }
        }
        if (!signalGone)
        {
            try { board.stop_stream(); }
            catch (Exception ex)
            {
                RadioLog.Info("neurojack.session", "stop before release: " + ex.Message);
            }
        }
        try { board.release_session(); }
        catch (Exception ex)
        {
            RadioLog.Error("neurojack.session", "release failed for board " + boardId, ex);
        }
    }

    static Reading ConnectingFrame(int boardId) => new()
    {
        State = "connecting",
        BoardId = boardId,
        BoardName = BoardCatalog.BoardName(boardId),
        Contact = 0,
        Reason = "opening the radio",
    };

    static Reading DisconnectedFrame() => new()
    {
        State = "disconnected",
        BoardName = "",
        Contact = 0,
        Reason = "helper has no radio open",
    };

    static Reading Clone(Reading held) => new()
    {
        State = held.State,
        BoardId = held.BoardId,
        BoardName = held.BoardName,
        Focus = held.Focus,
        Relax = held.Relax,
        Movement = held.Movement,
        HeartRate = held.HeartRate,
        HrRise = held.HrRise,
        HrBase = held.HrBase,
        Contact = held.Contact,
        Channels = held.Channels.Select(channel => new ChannelReading
        {
            Name = channel.Name,
            Kind = channel.Kind,
            Live = channel.Live,
            Value = channel.Value,
            Std = channel.Std,
        }).ToList(),
        Settling = held.Settling,
        Trusted = held.Trusted,
        Reason = held.Reason,
        Paused = held.Paused,
        Bands = held.Bands?.Select(band => new BandReading { Name = band.Name, Hz = band.Hz, Power = band.Power }).ToList(),
        Trend = new List<double>(held.Trend),
        Oxygen = held.Oxygen,
        Battery = held.Battery,
        ContactStrip = new List<double>(held.ContactStrip),
    };

    static JsonArray NumberArray(IEnumerable<double> values)
    {
        var array = new JsonArray();
        foreach (double value in values)
            array.Add(value);
        return array;
    }

    bool WaitPoll(ref long next)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now < next)
        {
            int ms = (int)((next - now) * 1000 / System.Diagnostics.Stopwatch.Frequency);
            if (ms > 0 && _stop.WaitOne(ms))
                return false;
            now = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        next += PollTicks;
        if (next <= now)
            next = now + PollTicks;
        return true;
    }

    static double Mono() => (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
}
