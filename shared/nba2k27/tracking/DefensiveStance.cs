namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Feather LT on changes in spacing instead of a repeating trigger timer.</summary>
internal sealed class DefensiveStance
{
    private bool _held;
    private double _nextEngage = double.NegativeInfinity;

    internal void Reset()
    {
        _held = false;
        _nextEngage = double.NegativeInfinity;
    }

    internal bool Update(double seconds, double gap, double stick, bool sprint)
    {
        // Enter at close range and allow small corrections without toggling LT.
        if (_held && (sprint || stick >= .8 || gap > 7))
        {
            _held = false;
            _nextEngage = seconds + .5;
        }
        if (!_held && !sprint && stick <= .45 && gap <= 5.5 && seconds >= _nextEngage)
            _held = true;
        return _held;
    }
}
