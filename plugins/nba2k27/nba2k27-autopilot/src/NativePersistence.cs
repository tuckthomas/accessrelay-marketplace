using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

namespace AccessRelay.Nba2k27Autopilot;

// The native companion owns every live observation. Only this background
// consumer touches the user profile, performance file or history channel.
internal sealed partial class NbaLiveAutopilotSession : INativePolicySession
{
    internal Action<Action>? PersistNative { get; init; }
    private ulong _nativeOwner;
    private long _nativeCapture, _nativeHud;
    private bool _unsaved;

    public JsonElement ExportNativeSettings()
    {
        var s = _state;
        var layers = Overlay?.Current ?? new CourtLayers();
        return JsonSerializer.SerializeToElement(new
        {
            s.GameMode, s.ShotSelection, s.Creation, s.MidRangeDone, s.ThreePointDone, s.MidRangeTarget,
            s.ThreePointTarget, s.AutoRematch, s.AutoStartKingOfCourt, s.AutoStartOpenRun, s.DontPass,
            s.CallForPassIntervalSeconds, layers.ShowPaint, layers.ShowThreePoint, layers.ShowMidRange,
            movementSettings = s.MovementSettings.ValueKind == JsonValueKind.Object ? s.MovementSettings :
                JsonSerializer.SerializeToElement(new { rebound = s.Rebound, attemptSteals = s.AttemptSteals,
                    defenseMode = s.DefenseMode == NbaAutopilotDefenseMode.BallHandler ? "ballHandler" : "sagZone" }),
            movePerformance = _planner.Creation.Performance.Scores
        }, JsonSerializerOptions.Web);
    }

    public void AcceptPolicyEvent(ulong owner, long captureTicks, ReadOnlySpan<byte> record)
    {
        if (owner == 0 || owner < _nativeOwner || captureTicks <= _nativeCapture ||
            record.Length is < 24 or > 1024 || !record[..4].SequenceEqual("AP01"u8))
            throw new InvalidDataException("Invalid or stale offline history event.");
        using var input = new BinaryReader(new MemoryStream(record[4..].ToArray(), writable: false));
        int Number(int low, int high)
        {
            var n = input.ReadInt32();
            return n >= low && n <= high ? n : throw new InvalidDataException("History field out of range.");
        }
        bool Bit() => Number(0, 1) != 0;
        long Tick()
        {
            var value = input.ReadInt64();
            return value > 0 && value <= captureTicks ? value : throw new InvalidDataException("Invalid history timestamp.");
        }
        double Real(double lo, double hi)
        {
            var n = input.ReadDouble();
            return n >= lo && n <= hi ? n : throw new InvalidDataException("Invalid history measurement.");
        }
        double? Distance()
        {
            var ft = Real(-1, 110);
            return ft < 0 ? null : ft;
        }
        CourtPoint? Position() => Bit() ? new CourtPoint(Real(-30, 30), Real(-11, 94)) : null;
        int flags = Number(1, 31);
        int middle = Number(_state.MidRangeDone, 100000), three = Number(_state.ThreePointDone, 100000);
        if (Number(1, 10000) != _state.MidRangeTarget || Number(1, 10000) != _state.ThreePointTarget)
            throw new InvalidDataException("Goal settings changed during capture.");
        string? recap = (flags & 2) == 0 ? null : Bit() ? "kingOfCourtLoss" : "openRunRecap";
        bool? resumed = (flags & 4) != 0 ? Bit() : null;
        long previous = 0, start = 0;
        if ((flags & 8) != 0)
        {
            previous = Tick();
            start = Tick();
            if (previous >= start) throw new InvalidDataException("Invalid scoreboard transition.");
        }
        Action? landing = null;
        if ((flags & 16) != 0)
        {
            string goal = Bit() ? NbaThreePointGoal.Kind : NbaMidRangeGoal.Kind;
            int hand = Number(-1, 1);
            bool open = Bit();
            double gain = Real(-20, 20);
            int length = Number(1, 32);
            string move = Encoding.ASCII.GetString(input.ReadBytes(length));
            if (move.Length != length || hand == 0 || !Singles.Contains(move, StringComparer.Ordinal))
                throw new InvalidDataException("Unknown action outcome.");
            landing = () =>
            {
                var performance = _planner.Creation.Performance;
                performance.Record(goal, move, hand, open, gain);
                performance.Snapshot()?.Invoke();
            };
        }
        double time = captureTicks / (double)Stopwatch.Frequency;
        int midDelta = middle - _state.MidRangeDone, threeDelta = three - _state.ThreePointDone;
        Action? observe = null;
        if ((flags & 1) != 0)
        {
            long ticks = Tick();
            if (ticks <= _nativeHud) throw new InvalidDataException("Duplicate scoreboard sample.");
            int mask = Number(0, 127), side = Number(-1, 1), clock = Number(-1, 24);
            int pts = Number(-1, 9999), confirmed = Number(-1, 9999), vc = Number(-1, 99999);
            var hud = new NbaAutopilotHudRead((mask & 1) != 0, (mask & 2) != 0,
                side < 0 ? null : side == 1, clock < 0 ? null : clock,
                pts < 0 ? null : pts.ToString(CultureInfo.InvariantCulture), (mask & 4) != 0,
                (mask & 8) != 0 ? "banner" : null, Distance(), RematchPromptVisible: (mask & 16) != 0,
                TurnoverNotice: (mask & 32) != 0, PostShot: (mask & 64) != 0, EarnedVc: vc < 0 ? null : vc);
            double requested = Real(-1, time);
            var release = Position();
            double[] offsets = new double[NbaCourtLines.Count];
            for (int i = 0; i < offsets.Length; ++i) offsets[i] = Real(-3, 3);
            var lines = new NbaCourtLines(offsets, 0, 0);
            var makes = new NbaAutopilotMake[Number(0, 16)];
            for (int i = 0; i < makes.Length; ++i)
            {
                double when = Real(0, time);
                int points = Number(1, 3);
                double? distance = Distance();
                bool post = Bit();
                makes[i] = new(when, points, distance, Position(), post) { Lines = lines };
            }
            observe = () =>
            {
                _nativeHud = ticks;
                Observations?.Observe(ticks, hud, makes, requested < 0 ? double.NegativeInfinity : requested,
                    release, lines, midDelta, threeDelta, confirmed < 0 ? null : confirmed);
            };
        }
        if (input.BaseStream.Position != input.BaseStream.Length)
            throw new InvalidDataException("Unexpected data after offline history event.");
        void Apply()
        {
            if (midDelta != 0 || threeDelta != 0)
            {
                _state = _state with { MidRangeDone = middle, ThreePointDone = three };
                _unsaved = true;
            }
            _nativeOwner = owner;
            _nativeCapture = captureTicks;
            if (recap is not null) Observations?.OnRecap(time, recap);
            if (resumed is { } street) Observations?.OnLiveClock(captureTicks, street);
            if (start > 0) Observations?.OnStreetReset(previous, start);
            landing?.Invoke();
            observe?.Invoke();
            // Each record arrives once, so a refused save must not discard what
            // it describes. The latest count is tried again with the next record.
            if (!_unsaved) return;
            try
            {
                _persist(_state);
                _unsaved = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Autopilot could not save its goal count and will try again. {0}", e.GetType().Name);
            }
        }
        if (PersistNative is { } save) save(Apply);
        else Apply();
    }
}
