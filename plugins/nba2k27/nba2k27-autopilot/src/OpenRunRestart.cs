using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

// Starts the next Open Run after a finished one: Continue on both recap pages, Open Court
// Menu at the blackboard, then Start. Each press needs its own screen in the current picture.
internal sealed class OpenRunRestart(Action<double>? onRecap = null)
{
    private const double Settle = .25, Repeat = 4;
    private OpenRunScreen _last, _candidate;
    private double _candidateSince, _lastFrame, _started, _sentAt;
    private double _lastPlay = double.NegativeInfinity;
    private int? _clock;
    private bool _played;
    private int _retries;

    internal VisionAutopilotDecision? Observe(double now, ReadOnlySpan<byte> pixels, int width, int height,
        int stride, NbaFrameClock? openRun, bool streetKings)
    {
        if (streetKings) Reset();
        if (openRun is { Seconds: > 0 and < 24 } live) return Update(now, OpenRunScreen.None, live.Seconds);
        if (_last == OpenRunScreen.None && (!_played || now - _lastPlay > 45)) return null;
        return Update(now, new KingOfCourtScreens(pixels, width, height, stride).ReadOpenRun());
    }

    internal VisionAutopilotDecision? Update(double now, OpenRunScreen screen, int? liveClock = null)
    {
        if (now <= _lastFrame || now - _lastFrame > .35) _candidate = OpenRunScreen.None;
        if (now < _lastFrame) Reset();
        _lastFrame = now;
        if (liveClock.HasValue)
        {
            if (_last != OpenRunScreen.None || now - _lastPlay > 45) Reset();
            _played |= _clock.HasValue && _clock != liveClock;
            _clock = liveClock;
            _lastPlay = now;
            _candidate = OpenRunScreen.None;
            return null;
        }

        bool recap = screen is OpenRunScreen.FirstPage or OpenRunScreen.SecondPage;
        if (_last == OpenRunScreen.None && (!recap || !_played || now - _lastPlay > 45))
        {
            _candidate = OpenRunScreen.None;
            return null;
        }
        if (_last == OpenRunScreen.Matchup && screen != OpenRunScreen.Matchup)
            return new("Start pressed. Waiting for the next Open Run.");
        if (_last != OpenRunScreen.None && now - _started > 120)
            return new("The next Open Run did not start. Check the game screen.", StopRequired: true);

        var wait = new VisionAutopilotDecision("Waiting for the next Open Run screen.");
        if (_candidate != screen)
        {
            _candidate = screen;
            _candidateSince = now;
        }
        if (screen == OpenRunScreen.None || now - _candidateSince < Settle) return wait;
        if (screen == _last)
        {
            // The recap moves on by itself. In the menus a press can get lost, so
            // repeat it on an unchanged screen, as the King of Court restart does.
            if (recap || now - _sentAt < Repeat) return wait;
            if (_retries >= 2)
                return screen == OpenRunScreen.Matchup
                    ? new("The matchup stayed open after Start. Check the game screen.", StopRequired: true) : wait;
            _retries++;
        }
        else
        {
            bool follows = screen switch
            {
                OpenRunScreen.FirstPage => _last == OpenRunScreen.None,
                OpenRunScreen.SecondPage => _last is OpenRunScreen.None or OpenRunScreen.FirstPage,
                OpenRunScreen.Board => _last is OpenRunScreen.FirstPage or OpenRunScreen.SecondPage,
                _ => _last == OpenRunScreen.Board
            };
            if (!follows) return wait;
            if (_last == OpenRunScreen.None)
            {
                _started = now;
                // Either recap page can be the first one observed. Menu retries are the same game.
                onRecap?.Invoke(now);
            }
            _retries = 0;
        }
        _last = screen;
        _sentAt = now;
        return screen switch
        {
            OpenRunScreen.Board => Tap(ControlId.A, "Opening the court menu."),
            OpenRunScreen.Matchup => Tap(ControlId.Menu, "Starting the next Open Run."),
            _ => Tap(ControlId.A, "Continuing the recap.")
        };
    }

    private static VisionAutopilotDecision Tap(ControlId button, string action) =>
        new(action, Active: true, TapButton: button, TapDurationMs: 90);

    private void Reset()
    {
        _clock = null;
        _last = _candidate = OpenRunScreen.None;
        _lastPlay = _sentAt = double.NegativeInfinity;
        _played = false;
    }
}
