namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed partial class NbaMeterDetector
{
    private NbaMeterGeometry _shape;
    private int _captureWidth, _captureHeight;
    private NbaMeterRails? _savedRails;
    internal NbaMeterRails? Rails => _shape.Span > 0 ? _shape.Rails : null;
    internal bool RailsChanged => _savedRails != Rails && Rails.HasValue;

    // Older caches mixed cap-derived lengths with physical sweeps. Keep the
    // sweeps, but use the artwork dimensions even on the first frame.
    internal void RestoreRails(NbaMeterRails? rails) => _savedRails = rails;

    private bool SelectGeometry(int width, int height)
    {
        if (_captureWidth == width && _captureHeight == height) return _shape.Span > 0;
        if (_captureHeight != 0) Reset();
        _captureWidth = width;
        _captureHeight = height;
        _shape = NbaMeterGeometry.Curve(settings, width, height) ?? default;
        return _shape.Span > 0;
    }
}
