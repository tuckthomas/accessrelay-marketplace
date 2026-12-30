using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// One run per observed game. A held screen cannot advance through multiple
// inputs, and a late OCR result cannot send an extra A during selection.
internal sealed class KingOfCourtRestart(Action<double>? onLoss = null)
{
    private KingScreen _last, _candidate;
    private double _candidateSince, _lastFrame, _started, _sentAt;
    private double _lastPlay = double.NegativeInfinity;
    private int? _clock;
    private bool _played;
    private int _retries;

    internal VisionAutopilotDecision? Observe(double now, ReadOnlySpan<byte> pixels, int width, int height,
        int stride, NbaFrameClock? clock)
    {
        var view = new KingOfCourtScreens(pixels, width, height, stride);
        if (clock is { Seconds: > 0 and < 24 } live && view.Scoreboard)
            return Update(now, KingScreen.None, live.Seconds);
        if (_last == KingScreen.None && (!_played || now - _lastPlay > 45)) return null;
        return Update(now, view.Read(_last));
    }

    internal VisionAutopilotDecision? Update(double now, KingScreen screen, int? liveClock = null)
    {
        if (now <= _lastFrame || now - _lastFrame > .35) _candidate = KingScreen.None;
        if (now < _lastFrame) Reset();
        _lastFrame = now;
        if (liveClock.HasValue)
        {
            if (_last != KingScreen.None || now - _lastPlay > 45) Reset();
            _played |= _clock.HasValue && _clock != liveClock;
            _clock = liveClock;
            _lastPlay = now;
            _candidate = KingScreen.None;
            return null;
        }

        if (_last == KingScreen.None)
        {
            if (!_played || now - _lastPlay > 45 || screen != KingScreen.Loss)
            {
                _candidate = KingScreen.None;
                return null;
            }
        }
        else if (_last == KingScreen.StartGame)
            return screen == KingScreen.StartGame && now - _sentAt > 10
                ? new("The lineup stayed open after Start. Check the game screen.", StopRequired: true)
                : new("Start pressed. Waiting for the next game.");
        else if (now - _started > 120)
            return new("King of Court restart timed out. Check the court menu.", StopRequired: true);

        var wait = new VisionAutopilotDecision("Waiting for the next King of Court screen.");
        if (_candidate != screen)
        {
            _candidate = screen;
            _candidateSince = now;
        }
        // The swap highlights can last less than two pose intervals. A change
        // to CONFIRM on the expected row with both vacancies verified is
        // independent acknowledgement of the preceding A or Down input.
        bool swap = (_last, screen) is (KingScreen.TopPlayer, KingScreen.MoveTop)
            or (KingScreen.MoveTop, KingScreen.MoveMiddle);
        if (screen == KingScreen.None || (!swap && now - _candidateSince < .035) || now - _sentAt < .18)
            return wait;
        if (screen == _last)
        {
            // Retry a missed tap only against the unchanged prompt. The game
            // can advance its recap pages on its own, so never repeat those.
            if (_last <= KingScreen.Earnings || now - _sentAt < 4 || now - _candidateSince < 1 || _retries >= 2) return wait;
            _retries++;
        }
        else
        {
            if (!Follows(_last, screen)) return wait;
            if (screen == KingScreen.Loss)
            {
                _started = now;
                onLoss?.Invoke(now);
            }
            _retries = 0;
        }
        _last = screen;
        _sentAt = now;
        var (button, action) = screen switch
        {
            KingScreen.Loss or KingScreen.Experience or KingScreen.Earnings => (ControlId.A, "Continuing the loss recap."),
            KingScreen.CourtBoard => (ControlId.A, "Opening the court menu."),
            KingScreen.Grid => (ControlId.DPadUp, "Moving to the champion row."),
            KingScreen.Champion => (ControlId.DPadLeft, "Moving to King of Court."),
            KingScreen.King => (ControlId.A, "Selecting King of Court."),
            KingScreen.TopPlayer => (ControlId.A, "Rearranging the matchup."),
            KingScreen.MoveTop => (ControlId.DPadDown, "Moving your player to the middle."),
            KingScreen.MoveMiddle => (ControlId.A, "Confirming your matchup."),
            KingScreen.MiddlePlayer => (ControlId.DPadUp, "Moving to the first slot."),
            KingScreen.EmptyTop or KingScreen.EmptyBottom => (ControlId.A, "Opening teammate selection."),
            KingScreen.FirstPicker => (ControlId.DPadRight, "Moving to Buckets."),
            KingScreen.Buckets => (ControlId.A, "Selecting Buckets."),
            KingScreen.TopFilled or KingScreen.MiddleFilled => (ControlId.DPadDown, "Moving to the last slot."),
            KingScreen.SecondPicker or KingScreen.SecondPlayer => (ControlId.DPadRight, "Moving to Walls."),
            KingScreen.Walls => (ControlId.A, "Selecting Walls."),
            KingScreen.StartGame => (ControlId.Menu, "Starting King of Court."),
            _ => throw new InvalidOperationException("Unknown King of Court prompt.")
        };
        return new(action, Active: true, TapButton: button, TapDurationMs: 90);
    }

    private static bool Follows(KingScreen prior, KingScreen next) => next switch
    {
        // Recap animations can skip pages. The board may remember the last
        // selected tile. The lineup, however, must be verified in order.
        KingScreen.Earnings => prior is KingScreen.Loss or KingScreen.Experience,
        KingScreen.CourtBoard => prior is KingScreen.Loss or KingScreen.Experience or KingScreen.Earnings,
        KingScreen.Champion => prior is KingScreen.CourtBoard or KingScreen.Grid,
        KingScreen.King => prior is KingScreen.CourtBoard or KingScreen.Grid or KingScreen.Champion,
        _ => (int)next == (int)prior + 1
    };

    private void Reset()
    {
        _clock = null;
        _last = _candidate = KingScreen.None;
        _lastPlay = _sentAt = double.NegativeInfinity;
        _played = false;
    }
}
