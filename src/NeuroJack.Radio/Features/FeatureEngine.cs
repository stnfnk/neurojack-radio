using System.Text.Json.Nodes;
using brainflow;

namespace NeuroJack.Radio;

sealed class ChannelReading
{
    public string Name = "";
    public string Kind = "";
    public bool Live;
    public double? Value;
    public double? Std;
}

sealed class BandReading
{
    public string Name = "";
    public string Hz = "";
    public double Power;
}

sealed class Reading
{
    public string State = "disconnected";
    public int? BoardId;
    public string BoardName = "";
    public double? Focus;
    public double? Relax;
    public double? Movement;
    public double? HeartRate;
    public double? HrRise;
    public double? HrBase;
    public double Contact;
    public List<ChannelReading> Channels = new();
    public bool Settling;
    public bool Trusted;
    public string Reason = "";
    public bool? Paused;
    public List<BandReading>? Bands;
    public List<double> Trend = new();
    public double? Oxygen;
    public double? Battery;
    public Dictionary<string, double[]> Traces = new();
    public List<double> ContactStrip = new();
}

sealed class FeatureEngine
{
    const double PowerSeconds = 10.0;
    public const double BandMaxSeconds = 20.0;
    const double BaselineDelaySeconds = 10.0;
    const double SettleSeconds = 20.0;
    const double FocusStep = 0.10;
    const double FocusRatioShare = 0.04;
    const double RelaxStep = 0.04;
    const double ScoreSmoothSeconds = 3.0;
    const double RelaxSmoothSeconds = 20.0;
    const double ScoreEaseSeconds = 1.5;
    const double HrWindowSeconds = 4.0;
    const double HrShowSeconds = 2.0;
    const double HrEaseSeconds = 1.0;
    const double HrOpenSeconds = 20.0;
    const double HrStep = 4.0;
    const double HrRestQuiet = 0.5;
    const double HrRestEaseSeconds = 120.0;
    const double BatteryAverageSeconds = 15.0;
    const double RiseEaseSeconds = 1.0;
    const double HrMotionHold = 4.0;
    const double HrGyroStd = 30.0;
    const double HrPickSeconds = 2.0;
    const double RiseQuietBpm = 2.0;
    const double HrMin = 35.0;
    const double HrMax = 200.0;
    const double PulseRepeat = 0.4;
    const double PulseThrobMax = 0.35;
    public const double TraceSeconds = 8.0;
    const double EegDrawHz = 64.0;
    public const int PollHz = 12;
    public const double TrendHz = 4.0;
    const double TrendKeepSeconds = 180.0;
    public const int HistoryHz = 4;
    const int ContactCheckHz = 2;
    const int HistoryStride = PollHz / HistoryHz;
    const int ContactStride = PollHz / ContactCheckHz;
    public const double HistoryKeepSeconds = 600.0;
    const double GyroMotionStd = 80.0;
    const double MovementQuiet = 1.0;
    const double MovementCurve = 2.05;
    const double MovementEaseSeconds = 0.45;
    public const double MovementWindowSeconds = 4.0;
    const double EegMadMin = 0.8;
    const double EegMadMax = 200.0;
    const double EegStdMax = 280.0;
    const double EegRail = 800.0;
    const double EegRailShare = 0.40;
    const double EegHumRatio = 3.0;

    public static readonly (string Name, string Hz)[] Bands =
    {
        ("Delta", "2–4"),
        ("Theta", "4–8"),
        ("Alpha", "8–13"),
        ("Beta", "13–30"),
        ("Gamma", "30–45"),
    };

    readonly List<double> _focusSeed = new();
    readonly List<double> _relaxSeed = new();
    double? _focusOrdinary;
    double? _relaxOrdinary;
    double _focusSpread;
    double _relaxSpread;
    readonly List<double> _contactStrip = new();
    int _stripSlot = -1;
    double _trustedSeconds;
    double? _lastFocus;
    double? _lastRelax;
    double? _lastHr;
    double[]? _lastBands;
    bool[] _eegLive = Array.Empty<bool>();
    double _powerAt;
    double? _heldPulse;
    double? _focusLevel;
    double? _relaxLevel;
    double? _relaxSlow;
    double? _focusShown;
    double? _relaxShown;
    double? _movementShown;
    int _scoreSlot = -1;
    double? _hrLevel;
    double? _riseLevel;
    bool _hrReady;
    readonly List<(double At, double Value)> _hrSeed = new();
    readonly List<double> _hrOpen = new();
    double _hrOpenSeconds;
    int _hrOpenSlot = -1;
    double _hrSpread;
    double _hrMotionUntil;
    double? _hrBase;
    string? _hrChannel;
    double _hrPickAt;
    readonly List<(double At, double Value)> _batteryTrail = new();
    public double BandSeconds = 10.0;
    double[]? _displayBands;
    readonly List<double> _trendTrace = new();
    readonly List<(double Mono, double Unix, double[] Powers)> _bandTrail = new();
    readonly List<(double Mono, double Unix, string[] Names, double[] Values, double[] Stds)> _gyroTrail = new();
    readonly List<(double Mono, double Unix, double Contact)> _contactTrail = new();
    readonly List<(double Mono, double Unix, double? Movement)> _movementTrail = new();
    readonly List<(double Mono, double Unix, double? Focus)> _focusTrail = new();
    readonly List<(double Mono, double Unix, double? Relax)> _relaxTrail = new();
    readonly List<(double Mono, double Unix, double? Rate, double? Rise)> _heartTrail = new();
    readonly object _trailLock = new();
    double _trendAt;
    int _poll;
    bool _slowDue;
    double? _lastTick;
    Reading? _lastBuilt;
    int _trendCap = (int)(TrendKeepSeconds * TrendHz);
    int _historyCap = (int)(HistoryKeepSeconds * HistoryHz) + 4;

    public double EegSeconds(bool draw)
    {
        double seconds = 2;
        if (draw)
            seconds = Math.Max(seconds, TraceSeconds);
        int upcoming = _poll + 1;
        if (upcoming % ContactStride == 1)
            seconds = Math.Max(seconds, 4);
        if (_powerAt == 0 || upcoming % HistoryStride == 1)
            seconds = Math.Max(seconds, Math.Max(PowerSeconds, Math.Max(2, Math.Min(BandMaxSeconds, BandSeconds))));
        return seconds;
    }

    public void InvalidateBandPowers() => _powerAt = 0;

    public void Reset()
    {
        _focusSeed.Clear();
        _relaxSeed.Clear();
        _focusOrdinary = null;
        _relaxOrdinary = null;
        _focusSpread = 0;
        _relaxSpread = 0;
        _contactStrip.Clear();
        _stripSlot = -1;
        _trustedSeconds = 0;
        _lastFocus = null;
        _lastRelax = null;
        _lastHr = null;
        _lastBands = null;
        _eegLive = Array.Empty<bool>();
        _powerAt = 0;
        _heldPulse = null;
        _focusLevel = null;
        _relaxLevel = null;
        _relaxSlow = null;
        _focusShown = null;
        _relaxShown = null;
        _movementShown = null;
        _scoreSlot = -1;
        _hrLevel = null;
        _riseLevel = null;
        _hrReady = false;
        _hrSeed.Clear();
        _hrOpen.Clear();
        _hrOpenSeconds = 0;
        _hrOpenSlot = -1;
        _hrSpread = 0;
        _hrMotionUntil = 0;
        _hrBase = null;
        _hrChannel = null;
        _hrPickAt = 0;
        _batteryTrail.Clear();
        _displayBands = null;
        _trendTrace.Clear();
        lock (_trailLock)
        {
            _bandTrail.Clear();
            _gyroTrail.Clear();
            _contactTrail.Clear();
            _movementTrail.Clear();
            _focusTrail.Clear();
            _relaxTrail.Clear();
            _heartTrail.Clear();
        }
        _trendAt = 0;
        _poll = 0;
        _slowDue = false;
        _lastTick = null;
        _lastBuilt = null;
    }

    public void Rebase()
    {
        _focusSeed.Clear();
        _relaxSeed.Clear();
        _focusOrdinary = null;
        _relaxOrdinary = null;
        _focusSpread = 0;
        _relaxSpread = 0;
        _trustedSeconds = 0;
        _lastFocus = null;
        _lastRelax = null;
        _focusLevel = null;
        _relaxLevel = null;
        _relaxSlow = null;
        _focusShown = null;
        _relaxShown = null;
        _scoreSlot = -1;
        _hrSeed.Clear();
        _hrOpen.Clear();
        _hrOpenSeconds = 0;
        _hrOpenSlot = -1;
        _hrSpread = 0;
        _trendTrace.Clear();
        _trendAt = 0;
        _hrBase = null;
        _hrPickAt = 0;
        _riseLevel = 0;
        if (_hrLevel != null)
        {
            _lastHr = _hrLevel;
            _hrReady = true;
        }
        _lastBuilt = null;
    }

    public Reading Update(
        double[][] eeg, string[] eegNames, int eegSr,
        double[][] ppg, string[] ppgNames, int ppgSr,
        double[][] gyro, string[] gyroNames, int gyroSr,
        double? battery, double? oxygen, bool fresh, bool draw, double now, bool checkJaw = true, bool synthetic = false)
    {
        double dt = _lastTick == null ? 0 : Math.Max(0, Math.Min(1, now - _lastTick.Value));
        _lastTick = now;
        _poll++;
        if (!fresh && _lastBuilt != null)
            return Paused(now);
        _slowDue = _poll % HistoryStride == 1;

        var channels = new List<ChannelReading>();
        var eegLive = new List<bool>();
        bool contactDue = _poll % ContactStride == 1 || _eegLive.Length != eegNames.Length;
        if (contactDue)
            _eegLive = new bool[eegNames.Length];
        for (int i = 0; i < eegNames.Length; i++)
        {
            double[] row = Row(eeg, i);
            bool live;
            if (contactDue)
            {
                double[] recent = eegSr > 0 ? TakeLast(row, Math.Max(8, eegSr * 4)) : row;
                live = EegOnSkin(recent, eegSr);
                _eegLive[i] = live;
            }
            else
            {
                live = _eegLive[i];
            }
            eegLive.Add(live);
            channels.Add(new ChannelReading { Name = eegNames[i], Kind = "eeg", Live = live });
        }

        var ppgRows = new List<(string Name, double[] Row)>();
        for (int i = 0; i < ppgNames.Length; i++)
        {
            double[] row = Row(ppg, i);
            double[] recent = ppgSr > 0 ? TakeLast(row, Math.Max(8, ppgSr * 2)) : row;
            bool live = Live(recent, 1.0);
            if (live)
                ppgRows.Add((ppgNames[i], row));
            channels.Add(new ChannelReading { Name = ppgNames[i], Kind = "ppg", Live = live });
        }

        bool gyroHot = false;
        bool hrMoving = false;
        bool haveGyro = false;
        double peakShake = 0;
        var gyroNow = new List<string>();
        var gyroValues = new List<double>();
        var gyroStds = new List<double>();
        for (int i = 0; i < gyroNames.Length; i++)
        {
            double[] row = Row(gyro, i);
            double[] recent = gyroSr > 0 ? TakeLast(row, Math.Max(8, gyroSr * 2)) : row;
            bool live = Live(recent, 0.05);
            double[] one = gyroSr > 0 ? TakeLast(row, Math.Max(8, gyroSr)) : row;
            double shake = one.Length > 0 ? Std(one) : 0;
            double[] span = gyroSr > 0 ? TakeLast(row, Math.Max(8, (int)Math.Round(gyroSr * MovementWindowSeconds))) : row;
            double sustained = span.Length > 0 ? Std(span) : 0;
            if (one.Length > 0 || span.Length > 0)
            {
                haveGyro = true;
                double motion = Math.Max(shake, sustained);
                if (motion > peakShake)
                    peakShake = motion;
            }
            double latest = row.Length > 0 ? row[^1] : 0;
            if (shake >= GyroMotionStd)
                gyroHot = true;
            if (shake >= HrGyroStd)
                hrMoving = true;
            gyroNow.Add(gyroNames[i]);
            gyroValues.Add(latest);
            gyroStds.Add(shake);
            channels.Add(new ChannelReading
            {
                Name = gyroNames[i],
                Kind = "gyro",
                Live = live,
                Value = Math.Round(latest, 4),
                Std = Math.Round(shake, 3),
            });
        }

        bool jaw = checkJaw && Jaw(eeg, eegSr, eegLive);
        if (hrMoving)
            _hrMotionUntil = now + HrMotionHold;
        double contact = 0;
        if (eegLive.Count > 0)
            contact = eegLive.Count(live => live) / (double)eegLive.Count;
        int slot = (int)now % 60;
        if (slot != _stripSlot)
        {
            _contactStrip.Add(Math.Round(contact, 3));
            if (_contactStrip.Count > 60)
                _contactStrip.RemoveAt(0);
            _stripSlot = slot;
        }

        bool trusted = eegLive.Count > 0 && contact >= 0.5 && !gyroHot && !jaw;
        if (trusted)
            _trustedSeconds += dt;

        double[]? powers = _lastBands;
        if (_powerAt == 0 || _slowDue)
        {
            double[]? next = BandPowers(eeg, eegSr, eegLive, PowerSeconds);
            if (next != null)
            {
                _lastBands = next;
                powers = next;
                if (contact <= 0)
                    _displayBands = null;
                else if (SameSpan(PowerSeconds, BandSeconds))
                    _displayBands = next;
                else
                {
                    double[]? displayed = BandPowers(eeg, eegSr, eegLive, BandSeconds);
                    if (displayed != null)
                        _displayBands = displayed;
                }
                _powerAt = now;
            }
        }
        else if (contact <= 0)
        {
            _displayBands = null;
        }
        double? movement = Round(MovementLevel(haveGyro, peakShake, dt));
        var (focus, relax) = Scores(powers, trusted, now, dt);
        bool ppgWorn = eegNames.Length == 0 || contact > 0;
        var (heart, rise) = Heart(ppgRows, ppgSr, eeg, eegSr, dt, now < _hrMotionUntil, ppgWorn, now, synthetic);
        if (rise != null && _slowDue)
        {
            _trendTrace.Add(Math.Round(rise.Value, 2));
            if (_trendTrace.Count > _trendCap)
                _trendTrace.RemoveAt(0);
            _trendAt = now;
        }

        bool settling = _trustedSeconds < BaselineDelaySeconds + SettleSeconds;
        double? shownFocus = settling ? null : focus;
        double? shownRelax = settling ? null : relax;
        NoteHistory(
            now, gyroNow, gyroValues, gyroStds, contact, movement,
            contact > 0 ? powers : null,
            Round(shownFocus), Round(shownRelax), Round(heart, 1), Round(rise, 1));
        string gate = "";
        if (contact < 0.5)
            gate = "contact";
        else if (gyroHot)
            gate = "motion";
        else if (jaw)
            gate = "jaw";
        string reason;
        if (settling)
            reason = gate.Length == 0 ? "warming up" : "warming up · " + gate;
        else
            reason = gate;

        var frame = new Reading
        {
            State = settling ? "warming" : "running",
            Focus = Round(shownFocus),
            Relax = Round(shownRelax),
            Movement = movement,
            HeartRate = Round(heart, 1),
            HrRise = Round(rise, 1),
            HrBase = _hrBase == null ? null : Math.Round(_hrBase.Value, 1),
            Contact = Math.Round(contact, 3),
            Channels = channels,
            Settling = settling,
            Trusted = trusted,
            Reason = reason,
            Paused = false,
            Trend = new List<double>(_trendTrace),
            Traces = draw ? RenderTraces(eeg, eegNames, eegSr, ppg, ppgNames, ppgSr, gyro, gyroNames, gyroSr) : new Dictionary<string, double[]>(),
            ContactStrip = new List<double>(_contactStrip),
        };
        if (_displayBands != null)
        {
            frame.Bands = new List<BandReading>();
            for (int i = 0; i < Bands.Length && i < _displayBands.Length; i++)
            {
                double power = Math.Max(0, Math.Min(1, _displayBands[i]));
                frame.Bands.Add(new BandReading
                {
                    Name = Bands[i].Name,
                    Hz = Bands[i].Hz,
                    Power = Math.Round(power, 3),
                });
            }
        }
        if (oxygen != null && oxygen >= 70 && oxygen <= 100)
            frame.Oxygen = Math.Round(oxygen.Value, 1);
        double? batteryAvg = BatteryAverage(battery, now);
        if (batteryAvg != null)
            frame.Battery = Math.Round(batteryAvg.Value, 0);
        _lastBuilt = frame;
        return frame;
    }

    public JsonObject BandHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, double[] Powers)> rows;
        lock (_trailLock)
            rows = WindowMono(_bandTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackBands(rows);
    }

    public JsonObject GyroHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, string[] Names, double[] Values, double[] Stds)> rows;
        lock (_trailLock)
            rows = WindowMono(_gyroTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackGyro(rows);
    }

    public JsonObject ContactHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, double Contact)> rows;
        lock (_trailLock)
            rows = WindowMono(_contactTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackContact(rows);
    }

    public JsonObject MovementHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, double? Movement)> rows;
        lock (_trailLock)
            rows = WindowMono(_movementTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackMovement(rows);
    }

    public JsonObject FocusHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, double? Focus)> rows;
        lock (_trailLock)
            rows = WindowMono(_focusTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackFocus(rows);
    }

    public JsonObject RelaxHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, double? Relax)> rows;
        lock (_trailLock)
            rows = WindowMono(_relaxTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackRelax(rows);
    }

    public JsonObject HeartHistory(double seconds, double? at)
    {
        List<(double Mono, double Unix, double? Rate, double? Rise)> rows;
        lock (_trailLock)
            rows = WindowMono(_heartTrail, seconds, at, item => item.Mono, item => item.Unix);
        return PackHeart(rows);
    }

    Reading Paused(double now)
    {
        int slot = (int)now % 60;
        if (slot != _stripSlot)
        {
            _contactStrip.Add(0);
            if (_contactStrip.Count > 60)
                _contactStrip.RemoveAt(0);
            _stripSlot = slot;
        }
        var held = _lastBuilt ?? new Reading();
        var frame = Copy(held);
        foreach (var channel in frame.Channels)
            channel.Live = false;
        frame.Paused = true;
        frame.Trusted = false;
        frame.Reason = "signal paused";
        frame.Contact = 0;
        frame.ContactStrip = new List<double>(_contactStrip);
        return frame;
    }

    static Reading Copy(Reading held)
    {
        return new Reading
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
            Traces = held.Traces.ToDictionary(pair => pair.Key, pair => (double[])pair.Value.Clone()),
            ContactStrip = new List<double>(held.ContactStrip),
        };
    }

    bool Jaw(double[][] eeg, int samplingRate, List<bool> liveFlags)
    {
        if (eeg.Length == 0 || samplingRate < 64)
            return false;
        for (int index = 0; index < eeg.Length; index++)
        {
            if (index < liveFlags.Count && !liveFlags[index])
                continue;
            if (JawBurst(Row(eeg, index), samplingRate))
                return true;
        }
        return false;
    }

    static bool JawBurst(double[] row, int samplingRate)
    {
        double[] window = TakeLast(row, samplingRate * 2);
        double[]? filtered = Bandpass(window, samplingRate, 20, 45);
        if (filtered == null)
            return false;
        double high = Std(filtered);
        double broad = Std(Centered(window));
        if (broad < 1e-6)
            return false;
        return high >= 40 && high / broad >= 0.65;
    }

    static bool SameSpan(double left, double right)
    {
        double low = Math.Max(2, Math.Min(BandMaxSeconds, left));
        double high = Math.Max(2, Math.Min(BandMaxSeconds, right));
        return Math.Abs(low - high) < 0.01;
    }

    double[]? BandPowers(
        double[][] eeg, int samplingRate, List<bool> liveFlags, double seconds)
    {
        if (eeg.Length == 0 || samplingRate <= 0)
            return null;
        seconds = Math.Max(2, Math.Min(BandMaxSeconds, seconds));
        int requested = Math.Max(1, (int)Math.Round(samplingRate * seconds));
        int available = eeg[0].Length;
        if (available < samplingRate)
            return null;
        int length = Math.Min(available, requested);
        int minimum = DataHandlerExtras.MinimumSamples(samplingRate, true);
        if (minimum < 0)
            minimum = length;
        bool applyFilter = length >= minimum;
        if (!applyFilter)
        {
            int plain = DataHandlerExtras.MinimumSamples(samplingRate, false);
            if (plain > 0 && length < plain)
                return null;
        }
        var indexes = new List<int>();
        for (int i = 0; i < liveFlags.Count && i < eeg.Length; i++)
        {
            if (liveFlags[i])
                indexes.Add(i);
        }
        if (indexes.Count == 0)
        {
            for (int i = 0; i < eeg.Length; i++)
                indexes.Add(i);
        }
        var data = new double[indexes.Count, length];
        for (int r = 0; r < indexes.Count; r++)
        {
            double[] row = eeg[indexes[r]];
            int start = Math.Max(0, row.Length - length);
            for (int c = 0; c < length; c++)
                data[r, c] = c + start < row.Length ? row[start + c] : 0;
        }
        var rows = Enumerable.Range(0, data.GetLength(0)).ToArray();
        try
        {
            var result = DataFilter.get_avg_band_powers(data, rows, samplingRate, applyFilter);
            var powers = result.Item1.Take(5).ToArray();
            if (powers.Length < 5)
                return null;
            return powers;
        }
        catch
        {
            return null;
        }
    }

    (double? Focus, double? Relax) Scores(double[]? powers, bool trusted, double now, double dt)
    {
        if (!trusted || powers == null || powers.Length < 5)
            return (_lastFocus, _lastRelax);
        double delta = powers[0];
        double theta = powers[1];
        double alpha = powers[2];
        double beta = powers[3];
        double gamma = powers[4];
        double slow = delta + theta + alpha;
        double fast = beta + gamma;
        double all = slow + fast;
        if (slow <= 1e-9 || all <= 1e-9)
            return (_lastFocus, _lastRelax);
        double focusRatio = fast / slow;
        double relaxRatio = alpha / all;
        _focusLevel = Ease(_focusLevel, focusRatio, dt, ScoreSmoothSeconds);
        _relaxLevel = Ease(_relaxLevel, relaxRatio, dt, ScoreSmoothSeconds);
        int scoreSlot = (int)now;
        bool collecting = _trustedSeconds >= BaselineDelaySeconds;
        if (collecting && scoreSlot != _scoreSlot)
        {
            if (_focusOrdinary == null)
                _focusSeed.Add(_focusLevel.Value);
            if (_relaxOrdinary == null)
                _relaxSeed.Add(_relaxLevel.Value);
            _scoreSlot = scoreSlot;
        }
        double baselineDone = BaselineDelaySeconds + SettleSeconds;
        if (_focusOrdinary == null && _trustedSeconds >= baselineDone && _focusSeed.Count >= 8)
        {
            (_focusOrdinary, _focusSpread) = SeedOrdinary(_focusSeed);
            _focusSeed.Clear();
        }
        if (_relaxOrdinary == null && _trustedSeconds >= baselineDone && _relaxSeed.Count >= 8)
        {
            (_relaxOrdinary, _relaxSpread) = SeedOrdinary(_relaxSeed);
            _relaxSeed.Clear();
        }
        if (_relaxOrdinary != null)
        {
            if (_relaxSlow == null)
                _relaxSlow = _relaxLevel;
            else
                _relaxSlow = Ease(_relaxSlow, relaxRatio, dt, RelaxSmoothSeconds);
        }
        double relaxNow = _relaxSlow ?? _relaxLevel.Value;
        double? focus = Place(_focusOrdinary, _focusSpread, _focusLevel.Value, FocusStep, FocusRatioShare);
        double? relax = Place(_relaxOrdinary, _relaxSpread, relaxNow, RelaxStep);
        if (focus != null)
        {
            _focusShown = Ease(_focusShown, focus.Value, dt, ScoreEaseSeconds);
            _lastFocus = _focusShown;
        }
        if (relax != null)
        {
            _relaxShown = Ease(_relaxShown, relax.Value, dt, ScoreEaseSeconds);
            _lastRelax = _relaxShown;
        }
        if (_trustedSeconds < BaselineDelaySeconds + SettleSeconds)
            return (null, null);
        return (_lastFocus, _lastRelax);
    }

    double? MovementLevel(bool haveGyro, double peakShake, double dt)
    {
        if (!haveGyro)
        {
            _movementShown = null;
            return null;
        }
        double raw = 0;
        if (peakShake > MovementQuiet)
            raw = Math.Log(peakShake / MovementQuiet) / Math.Log(GyroMotionStd / MovementQuiet);
        raw = Math.Pow(Math.Max(0, Math.Min(1, raw)), MovementCurve);
        _movementShown = Ease(_movementShown, raw, dt, MovementEaseSeconds);
        return _movementShown;
    }

    (double? Heart, double? Rise) Heart(
        List<(string Name, double[] Row)> rows, int samplingRate,
        double[][] eeg, int eegSr,
        double dt, bool holding, bool worn, double now, bool synthetic)
    {
        if (holding)
            return ReportHeart();
        if (!synthetic && (!worn || samplingRate <= 0 || rows.Count == 0))
            return ReportHeart();
        double? rate = null;
        if (worn && samplingRate > 0 && rows.Count > 0)
            rate = Pulse(rows, samplingRate, now);
        // Synthetic PPG is noise around a level. The EEG tone is halved until it
        // is inside 66–112, then a slow swell moves it through that window.
        if (rate == null && synthetic)
        {
            double? folded = FoldedTone(eeg, eegSr);
            if (folded != null)
                rate = SyntheticWindow(now);
        }
        if (rate == null)
            return ReportHeart();
        _hrSeed.Add((now, rate.Value));
        while (_hrSeed.Count > 0 && now - _hrSeed[0].At > HrWindowSeconds)
            _hrSeed.RemoveAt(0);
        if (now - _hrSeed[0].At < HrShowSeconds)
            return ReportHeart();
        double median = Median(_hrSeed.Select(item => item.Value).ToArray());
        if (!_hrReady)
        {
            _hrLevel = median;
            _riseLevel = 0;
            _hrReady = true;
            _lastHr = _hrLevel;
            return (_lastHr, 0);
        }
        _hrLevel = Ease(_hrLevel, median, dt, HrEaseSeconds);
        NoteHeartBase(dt);
        double rawRise = 0;
        if (_hrBase != null)
            rawRise = _hrLevel.Value - _hrBase.Value;
        if (Math.Abs(rawRise) < RiseQuietBpm)
            rawRise = 0;
        _riseLevel = Ease(_riseLevel, rawRise, dt, RiseEaseSeconds);
        _lastHr = _hrLevel;
        return ReportHeart();
    }

    static double? FoldedTone(double[][] eeg, int samplingRate)
    {
        if (eeg.Length == 0 || samplingRate <= 0)
            return null;
        foreach (double[] row in eeg)
        {
            double? bpm = ToneBpm(row, samplingRate);
            if (bpm == null)
                continue;
            while (bpm > 112)
                bpm /= 2;
            if (bpm >= 66)
                return bpm;
        }
        return null;
    }

    // The folded tone is steady, so two slow waves carry the shown rate through
    // 66–112. The larger wave takes about seven minutes, the smaller about twelve.
    static double SyntheticWindow(double now)
    {
        const double low = 66;
        const double high = 112;
        double mid = (low + high) / 2.0;
        double sway = 16 * Math.Sin(now / 70.0) + 6 * Math.Sin(now / 110.0 + 0.8);
        double rate = mid + sway;
        if (rate < low)
            rate = low;
        if (rate > high)
            rate = high;
        return rate;
    }

    static double? ToneBpm(double[] row, int samplingRate)
    {
        double[] window = TakeLast(row, samplingRate * 4);
        if (window.Length < samplingRate)
            return null;
        double mean = 0;
        for (int i = 0; i < window.Length; i++)
            mean += window[i];
        mean /= window.Length;
        var centered = new double[window.Length];
        for (int i = 0; i < window.Length; i++)
            centered[i] = window[i] - mean;
        int maxLag = Math.Min(samplingRate / 2, centered.Length / 2 - 1);
        if (maxLag < 4)
            return null;
        // A sine stays correlated at a lag of one sample. Walk down off that
        // peak, then up to the next one. That lag is the tone's period.
        int lag = 2;
        double prev = RepeatAt(centered, lag);
        while (lag < maxLag)
        {
            double next = RepeatAt(centered, lag + 1);
            if (next >= prev)
                break;
            prev = next;
            lag++;
        }
        while (lag < maxLag)
        {
            double next = RepeatAt(centered, lag + 1);
            if (next <= prev)
                break;
            prev = next;
            lag++;
        }
        if (lag < 4 || prev < 0.6)
            return null;
        int best = lag;
        double left = RepeatAt(centered, best - 1);
        double mid = prev;
        double right = best < maxLag ? RepeatAt(centered, best + 1) : prev;
        double denom = left - 2 * mid + right;
        double shift = Math.Abs(denom) < 1e-9 ? 0 : 0.5 * (left - right) / denom;
        if (shift > 0.5)
            shift = 0.5;
        if (shift < -0.5)
            shift = -0.5;
        double period = best + shift;
        if (period < 2)
            return null;
        return 60.0 * samplingRate / period;
    }

    double? Pulse(List<(string Name, double[] Row)> rows, int samplingRate, double now)
    {
        bool pickDue = now - _hrPickAt >= HrPickSeconds || rows.All(row => row.Name != _hrChannel);
        bool measureDue = _slowDue;
        if (!pickDue && !measureDue)
            return _heldPulse;
        if (!pickDue)
        {
            foreach (var (name, row) in rows)
            {
                if (name == _hrChannel)
                {
                    _heldPulse = Bpm(row, samplingRate).Rate;
                    return _heldPulse;
                }
            }
        }
        string? bestName = null;
        double? bestRate = null;
        double bestScore = -1;
        double? currentRate = null;
        double currentScore = -1;
        foreach (var (name, row) in rows)
        {
            var (rate, score) = Bpm(row, samplingRate);
            if (rate == null || score == null)
                continue;
            if (name == _hrChannel)
            {
                currentRate = rate;
                currentScore = score.Value;
            }
            if (score > bestScore)
            {
                bestScore = score.Value;
                bestName = name;
                bestRate = rate;
            }
        }
        _hrPickAt = now;
        if (bestName == null)
        {
            _heldPulse = null;
            return null;
        }
        if (currentRate != null && currentScore >= bestScore * 0.75)
            _heldPulse = currentRate;
        else
        {
            _hrChannel = bestName;
            _heldPulse = bestRate;
        }
        return _heldPulse;
    }

    static (double? Rate, double? Score) Bpm(double[] row, int samplingRate)
    {
        double[] window = TakeLast(row, samplingRate * 4);
        double[]? filtered = Bandpass(window, samplingRate, 0.8, 3.2);
        if (filtered == null)
            return (null, null);
        double spread = Std(filtered);
        if (spread < 1e-6)
            return (null, null);
        double threshold = 0.35 * spread;
        int minGap = Math.Max(1, (int)(samplingRate * 60.0 / HrMax));
        var peaks = new List<int>();
        for (int index = 1; index < filtered.Length - 1; index++)
        {
            double sample = filtered[index];
            if (sample <= filtered[index - 1] || sample < filtered[index + 1])
                continue;
            if (sample < threshold)
                continue;
            if (peaks.Count > 0 && index - peaks[^1] < minGap)
            {
                if (sample > filtered[peaks[^1]])
                    peaks[^1] = index;
                continue;
            }
            peaks.Add(index);
        }
        if (peaks.Count < 4)
            return (null, null);
        var rates = new List<double>();
        for (int i = 1; i < peaks.Count; i++)
        {
            double interval = (peaks[i] - peaks[i - 1]) / (double)samplingRate;
            if (interval <= 0)
                continue;
            double beat = 60.0 / interval;
            if (beat >= HrMin && beat <= HrMax)
                rates.Add(beat);
        }
        if (rates.Count < 3)
            return (null, null);
        double median = Median(rates.ToArray());
        double mad = Median(rates.Select(value => Math.Abs(value - median)).ToArray());
        if (mad > 12 || !OpticalPulse(window, filtered, median, samplingRate))
            return (null, null);
        return (median, spread / (1.0 + mad));
    }

    static bool OpticalPulse(double[] raw, double[] filtered, double bpm, int samplingRate)
    {
        double throb = Std(filtered);
        if (throb < 1e-6 || bpm <= 0)
            return false;
        double level = Math.Abs(Median(raw));
        if (level > throb && throb / level > PulseThrobMax)
            return false;
        int lag = (int)Math.Round(samplingRate * 60.0 / bpm);
        return RepeatAt(filtered, lag) >= PulseRepeat;
    }

    static double RepeatAt(double[] row, int lag)
    {
        if (lag < 2 || row.Length < lag * 2)
            return 0;
        double mean = 0;
        for (int i = 0; i < row.Length; i++)
            mean += row[i];
        mean /= row.Length;
        double var = 0;
        for (int i = 0; i < row.Length; i++)
        {
            double d = row[i] - mean;
            var += d * d;
        }
        if (var < 1e-12)
            return 0;
        double cov = 0;
        int n = row.Length - lag;
        for (int i = 0; i < n; i++)
            cov += (row[i] - mean) * (row[i + lag] - mean);
        return (cov / n) / (var / row.Length);
    }

    void NoteHeartBase(double dt)
    {
        if (_hrLevel == null)
            return;
        if (_hrBase == null)
        {
            _hrOpenSeconds += dt;
            int slot = (int)_hrOpenSeconds;
            if (slot != _hrOpenSlot)
            {
                _hrOpen.Add(_hrLevel.Value);
                _hrOpenSlot = slot;
            }
            if (_hrOpenSeconds >= HrOpenSeconds && _hrOpen.Count >= 8)
            {
                (_hrBase, _hrSpread) = SeedOrdinary(_hrOpen);
                _hrOpen.Clear();
            }
            return;
        }
        double scale = Math.Max(_hrSpread, HrStep);
        if (_hrLevel.Value <= _hrBase.Value - HrRestQuiet * scale)
            _hrBase = Ease(_hrBase, _hrLevel.Value, dt, HrRestEaseSeconds);
    }

    double? BatteryAverage(double? value, double now)
    {
        if (value != null && value >= 0 && value <= 100)
            _batteryTrail.Add((now, value.Value));
        while (_batteryTrail.Count > 0 && now - _batteryTrail[0].At > BatteryAverageSeconds)
            _batteryTrail.RemoveAt(0);
        if (_batteryTrail.Count == 0)
            return null;
        return _batteryTrail.Average(item => item.Value);
    }

    void NoteHistory(
        double now, List<string> names, List<double> values, List<double> stds,
        double contact, double? movement, double[]? powers,
        double? focus, double? relax, double? heart, double? rise)
    {
        if (!_slowDue)
            return;
        double unix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        lock (_trailLock)
        {
            AddCapped(_contactTrail, (now, unix, Math.Round(contact, 3)), _historyCap);
            AddCapped(_movementTrail, (now, unix, movement), _historyCap);
            AddCapped(_focusTrail, (now, unix, focus), _historyCap);
            AddCapped(_relaxTrail, (now, unix, relax), _historyCap);
            AddCapped(_heartTrail, (now, unix, heart, rise), _historyCap);
            if (powers != null)
                AddCapped(_bandTrail, (now, unix, powers.Select(value => Math.Round(value, 4)).ToArray()), _historyCap);
            if (names.Count > 0)
            {
                AddCapped(_gyroTrail, (
                    now,
                    unix,
                    names.ToArray(),
                    values.Select(value => Math.Round(value, 4)).ToArray(),
                    stds.Select(value => Math.Round(value, 3)).ToArray()), _historyCap);
            }
        }
    }

    (double? Heart, double? Rise) ReportHeart()
    {
        if (!_hrReady || _lastHr == null)
            return (null, null);
        return (_lastHr, _riseLevel);
    }

    static List<T> WindowMono<T>(List<T> source, double seconds, double? at, Func<T, double> mono, Func<T, double> unix)
    {
        var rows = source.ToList();
        if (rows.Count == 0)
            return rows;
        if (at == null)
        {
            double start = mono(rows[^1]) - seconds;
            return rows.Where(item => mono(item) >= start).ToList();
        }
        double half = seconds / 2.0;
        return rows.Where(item => Math.Abs(unix(item) - at.Value) <= half).ToList();
    }

    static JsonObject PackBands(List<(double Mono, double Unix, double[] Powers)> rows)
    {
        var columns = new List<double>[Bands.Length];
        for (int i = 0; i < columns.Length; i++)
            columns[i] = new List<double>();
        foreach (var row in rows)
        {
            for (int i = 0; i < row.Powers.Length && i < columns.Length; i++)
                columns[i].Add(row.Powers[i]);
        }
        var bands = new JsonArray();
        for (int i = 0; i < Bands.Length; i++)
        {
            bands.Add(new JsonObject
            {
                ["name"] = Bands[i].Name,
                ["hz"] = Bands[i].Hz,
                ["power"] = NumberArray(columns[i]),
            });
        }
        return HistoryJson(rows.Select(row => row.Unix), "bands", bands);
    }

    static JsonObject PackGyro(List<(double Mono, double Unix, string[] Names, double[] Values, double[] Stds)> rows)
    {
        string[] names = rows.Count > 0 ? rows[^1].Names : Array.Empty<string>();
        var kept = rows.Where(row => row.Names.SequenceEqual(names)).ToList();
        var values = names.Select(_ => new List<double>()).ToArray();
        var stds = names.Select(_ => new List<double>()).ToArray();
        foreach (var row in kept)
        {
            for (int i = 0; i < row.Values.Length && i < values.Length; i++)
                values[i].Add(row.Values[i]);
            for (int i = 0; i < row.Stds.Length && i < stds.Length; i++)
                stds[i].Add(row.Stds[i]);
        }
        var gyro = new JsonArray();
        for (int i = 0; i < names.Length; i++)
        {
            gyro.Add(new JsonObject
            {
                ["name"] = names[i],
                ["value"] = NumberArray(values[i]),
                ["std"] = NumberArray(stds[i]),
            });
        }
        return HistoryJson(kept.Select(row => row.Unix), "gyro", gyro);
    }

    static JsonObject PackContact(List<(double Mono, double Unix, double Contact)> rows)
    {
        return HistoryJson(rows.Select(row => row.Unix), "contact", NumberArray(rows.Select(row => row.Contact)));
    }

    static JsonObject PackMovement(List<(double Mono, double Unix, double? Movement)> rows)
    {
        return HistoryJson(rows.Select(row => row.Unix), "movement", NullableNumberArray(rows.Select(row => row.Movement)));
    }

    static JsonObject PackFocus(List<(double Mono, double Unix, double? Focus)> rows)
    {
        return HistoryJson(rows.Select(row => row.Unix), "focus", NullableNumberArray(rows.Select(row => row.Focus)));
    }

    static JsonObject PackRelax(List<(double Mono, double Unix, double? Relax)> rows)
    {
        return HistoryJson(rows.Select(row => row.Unix), "relax", NullableNumberArray(rows.Select(row => row.Relax)));
    }

    static JsonObject PackHeart(List<(double Mono, double Unix, double? Rate, double? Rise)> rows)
    {
        var body = HistoryJson(rows.Select(row => row.Unix), "heart_rate", NullableNumberArray(rows.Select(row => row.Rate)));
        body["hr_rise"] = NullableNumberArray(rows.Select(row => row.Rise));
        return body;
    }

    static JsonObject HistoryJson(IEnumerable<double> unix, string key, JsonNode series)
    {
        return new JsonObject
        {
            ["step"] = Math.Round((double)HistoryStride / PollHz, 3),
            ["t"] = NumberArray(unix.Select(value => Math.Round(value, 3))),
            [key] = series,
        };
    }

    static JsonArray NumberArray(IEnumerable<double> values)
    {
        var array = new JsonArray();
        foreach (double value in values)
            array.Add(value);
        return array;
    }

    static JsonArray NullableNumberArray(IEnumerable<double?> values)
    {
        var array = new JsonArray();
        foreach (double? value in values)
            array.Add(value == null ? null : JsonValue.Create(value.Value));
        return array;
    }

    static Dictionary<string, double[]> RenderTraces(
        double[][] eeg, string[] eegNames, int eegSr,
        double[][] ppg, string[] ppgNames, int ppgSr,
        double[][] gyro, string[] gyroNames, int gyroSr)
    {
        var traces = new Dictionary<string, double[]>();
        for (int i = 0; i < eegNames.Length; i++)
        {
            double[] row = Row(eeg, i);
            double[]? drawn = eegSr > 0 ? Bandpass(row, eegSr, 1, 45, false) : null;
            traces[eegNames[i]] = Downsample(drawn ?? row, eegSr, EegDrawHz);
        }
        for (int i = 0; i < ppgNames.Length; i++)
            traces[ppgNames[i]] = Downsample(Row(ppg, i), ppgSr, Math.Min(64, ppgSr > 0 ? ppgSr : 64));
        for (int i = 0; i < gyroNames.Length; i++)
            traces[gyroNames[i]] = Downsample(Row(gyro, i), gyroSr, Math.Min(52, gyroSr > 0 ? gyroSr : 52));
        return traces;
    }

    static double[] Downsample(double[] row, int samplingRate, double drawHz)
    {
        if (row.Length == 0 || samplingRate <= 0)
            return Array.Empty<double>();
        double[] keep = TakeLast(row, (int)(TraceSeconds * samplingRate));
        int step = Math.Max(1, (int)Math.Round(samplingRate / drawHz));
        var picked = new List<double>();
        for (int i = 0; i < keep.Length; i += step)
            picked.Add(Math.Round(keep[i], 4));
        return picked.ToArray();
    }

    static bool EegOnSkin(double[] row, int samplingRate)
    {
        if (row.Length < 32 || samplingRate < 32)
            return false;
        double[] window = TakeLast(row, samplingRate * 4);
        if (window.Length < samplingRate)
            return false;
        if (DataHandlerExtras.FlatPercent(window, 1) >= 80)
            return false;
        double median = Median(window);
        var centered = window.Select(value => value - median).ToArray();
        double mad = Median(centered.Select(Math.Abs).ToArray());
        if (mad < EegMadMin || mad > EegMadMax)
            return false;
        if (Std(centered) > EegStdMax)
            return false;
        int rails = window.Count(value => Math.Abs(value) > EegRail);
        if (rails / (double)window.Length > EegRailShare)
            return false;
        double[]? broad = Bandpass(window, samplingRate, 1, 40);
        double[]? hum = Mains(window, samplingRate);
        if (broad != null && hum != null)
        {
            double broadStd = Std(broad);
            if (broadStd >= 1 && Std(hum) > EegHumRatio * broadStd)
                return false;
        }
        return true;
    }

    static double[]? Mains(double[] row, int samplingRate)
    {
        double[]? best = null;
        double bestStd = -1;
        foreach (var (low, high) in new[] { (47.0, 53.0), (57.0, 63.0) })
        {
            if (high >= samplingRate / 2.0)
                continue;
            double[]? band = Bandpass(row, samplingRate, low, high);
            if (band == null)
                continue;
            double spread = Std(band);
            if (spread > bestStd)
            {
                best = band;
                bestStd = spread;
            }
        }
        return best;
    }

    static bool Live(double[] row, double tolerance)
    {
        if (row.Length < 16)
            return false;
        if (DataHandlerExtras.FlatPercent(row, tolerance) >= 85)
            return false;
        return Std(row) > 1e-6;
    }

    static double[]? Bandpass(double[] row, int samplingRate, double low, double high, bool removeMean = true)
    {
        if (samplingRate <= 0 || row.Length < samplingRate || high >= samplingRate / 2.0)
            return null;
        var copy = (double[])row.Clone();
        if (removeMean)
        {
            double mean = copy.Average();
            for (int i = 0; i < copy.Length; i++)
                copy[i] -= mean;
        }
        try
        {
            return DataFilter.perform_bandpass(copy, samplingRate, low, high, 2, (int)FilterTypes.BUTTERWORTH, 0);
        }
        catch
        {
            return null;
        }
    }

    static double Ease(double? previous, double value, double dt, double seconds)
    {
        if (previous == null)
            return value;
        if (dt <= 0 || seconds <= 0)
            return previous.Value;
        double weight = 1 - Math.Exp(-dt / seconds);
        return previous.Value + weight * (value - previous.Value);
    }

    static (double Ordinary, double Spread) SeedOrdinary(List<double> seed)
    {
        double center = Median(seed.ToArray());
        double mad = Median(seed.Select(value => Math.Abs(value - center)).ToArray());
        return (center, mad);
    }

    static double? Place(double? ordinary, double spread, double level, double step, double ratioShare = 0)
    {
        if (ordinary == null)
            return null;
        double scale = Math.Max(spread, step);
        if (ratioShare > 0)
            scale = Math.Max(scale, ratioShare * Math.Abs(ordinary.Value));
        double z = (level - ordinary.Value) / scale;
        z = Math.Max(-4, Math.Min(4, z));
        return 1.0 / (1.0 + Math.Exp(-1.1 * z));
    }

    static double[] Centered(double[] row)
    {
        if (row.Length == 0)
            return row;
        double mean = row.Average();
        return row.Select(value => value - mean).ToArray();
    }

    static double[] Row(double[][] data, int index)
    {
        if (index < 0 || index >= data.Length || data[index] == null)
            return Array.Empty<double>();
        return data[index];
    }

    static double[] TakeLast(double[] row, int count)
    {
        if (count <= 0 || row.Length == 0)
            return Array.Empty<double>();
        if (row.Length <= count)
            return row;
        var slice = new double[count];
        Array.Copy(row, row.Length - count, slice, 0, count);
        return slice;
    }

    static void AddCapped<T>(List<T> list, T item, int cap)
    {
        list.Add(item);
        if (list.Count > cap)
            list.RemoveAt(0);
    }

    static double Median(double[] values)
    {
        if (values.Length == 0)
            return 0;
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        int mid = sorted.Length / 2;
        if (sorted.Length % 2 == 1)
            return sorted[mid];
        return 0.5 * (sorted[mid - 1] + sorted[mid]);
    }

    static double Std(double[] values)
    {
        if (values.Length == 0)
            return 0;
        double mean = values.Average();
        double acc = 0;
        foreach (double value in values)
        {
            double delta = value - mean;
            acc += delta * delta;
        }
        return Math.Sqrt(acc / values.Length);
    }

    static double? Round(double? value, int places = 3)
    {
        if (value == null)
            return null;
        return Math.Round(value.Value, places);
    }

    static double Mono() => (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
}
