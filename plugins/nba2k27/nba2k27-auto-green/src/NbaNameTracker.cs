using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>The name image in use, shared by live play, capture setup and the reader that first finds the name.
/// Text recognition runs only until an image exists. After that, only the image is matched.</summary>
internal sealed class NbaNameTracking
{
    private const string Folder = "NameImages";
    private readonly object _gate = new();
    private sealed record Position(double X, double Y, long Ticks);
    private volatile Position? _bar;
    private volatile NbaNameStencil? _stencil;
    private volatile int _frameHeight, _unmatched;
    private (NbaPlayerLabel Label, string? Directory)? _selected;

    internal NbaNameStencil? Stencil => _stencil;
    internal int? FrameHeight => _frameHeight > 0 ? _frameHeight : null;

    /// <summary>True until there is an image, and again when it no longer matches or is too small for this resolution.</summary>
    internal bool NeedsImage => _stencil is not { } image || _frameHeight > image.FrameHeight * 1.2 || _unmatched >= 250;

    internal NbaPlayerLabel? Label { get { lock (_gate) return _selected?.Label; } }

    /// <summary>Loads the saved image for a name. Does nothing when that name is already in use.</summary>
    internal void Select(NbaPlayerLabel label, string? directory)
    {
        lock (_gate)
        {
            if (_selected == (label, directory)) return;
            _selected = (label, directory);
            _stencil = Load(PathFor(label, directory));
            _unmatched = 0;
        }
    }

    /// <summary>Uses a new image of the selected name and saves it. A failed save only means it is read again next time.</summary>
    internal void Replace(NbaPlayerLabel label, NbaNameStencil stencil)
    {
        lock (_gate)
        {
            if (_selected is not { } selected || selected.Label != label) return;
            _stencil = stencil;
            _unmatched = 0;
            if (PathFor(label, selected.Directory) is not { } path) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Nba2K27ShotProfileStore.WriteAtomically(path, stencil.ToBytes());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Counts pictures that show the player's bar but not the name. About ten seconds of them means the image is out of date.</summary>
    internal void Report(bool matched, int frameHeight)
    {
        _frameHeight = frameHeight;
        _unmatched = matched ? 0 : Math.Min(_unmatched + 1, 1000);
    }

    internal void SawBar((double X, double Y) bar, long ticks) => _bar = new(bar.X, bar.Y, ticks);
    internal (double X, double Y)? RecentBar(long now) =>
        _bar is { } bar && Math.Abs(now - bar.Ticks) < Stopwatch.Frequency * .5 ? (bar.X, bar.Y) : null;

    // Not .json, and in its own folder: neither counts toward the shot profile limit.
    // The name itself is not readable from the file name.
    private static string? PathFor(NbaPlayerLabel label, string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(label.Text)) return null;
        string key = (label.IsLastName ? "last\n" : "tag\n") + label.Text;
        return Path.Combine(directory, Folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".name");
    }

    private static NbaNameStencil? Load(string? path)
    {
        try { return path is not null && File.Exists(path) && new FileInfo(path).Length < 64 * 1024 ? NbaNameStencil.FromBytes(File.ReadAllBytes(path)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Finds the saved name image in each picture and names the stamina bar that belongs to it.</summary>
internal sealed class NbaNameTracker(NbaNameTracking shared)
{
    /// <summary>Another name can share letters with this one, so finding the name takes a better fit than following it.
    /// Text under a stamina bar is already likely to be the right name.</summary>
    internal const double Accept = .62, UnderBar = .55, Follow = .5;
    private const int SizesPerPicture = 6;
    private const double Smallest = .5, Largest = 1.75;
    private readonly NbaNeutralArea _area = new();
    private NbaNameStencil? _stencil;
    private NbaNameLevel[] _levels = [];
    private Task<NbaNameLevel[]>? _drawing;
    private int _height, _likely, _turn, _barTurn, _courtTurn;
    private (double X, double Y, int Level, long Ticks)? _last;
    // Where the bar sits relative to the name, learned while both are visible.
    private (double X, double Y)? _offset;

    internal NbaNameMatch? Match { get; private set; }

    /// <summary>While a shot is held, follow a name that is already known but do not search for a lost one.
    /// The shot meter needs that time.</summary>
    internal bool DuringShot { get; set; }

    private void Reset() { _last = null; _offset = null; Match = null; _barTurn = _courtTurn = 0; }

    /// <summary>The stamina bar under the user's player. Without a name image, or when the name is hidden,
    /// this is the only bar in the picture, as before.</summary>
    internal (double X, double Y)? Find(MeterPixels pixels, int width, int height, int stride, long ticks)
    {
        Prepare(height, wait: false);
        Match = null;
        var bars = NbaMeterDetector.FindIndicators(pixels, width, height, stride, _levels.Length == 0 ? 2 : 12);
        (double X, double Y)? only = bars.Count == 1 ? bars[0] : null;
        if (_levels.Length == 0)
        {
            shared.Report(matched: true, height);
            if (only is { } seen) shared.SawBar(seen, ticks);
            return only;
        }
        var match = Locate(pixels, width, height, stride, ticks, bars);
        if (match is not { } name)
        {
            if (only is { } seen) 
            {
                shared.SawBar(seen, ticks);
                if (!DuringShot) shared.Report(matched: false, height);
            }
            return only;
        }
        Match = name;
        shared.Report(matched: true, height);
        _likely = Array.IndexOf(_levels, name.Level);
        _barTurn = _courtTurn = 0;
        _last = (name.CenterX / width, name.CenterY / height, _likely, ticks);
        double size = name.Level.Height / (double)height;
        (double X, double Y)? bar = null;
        double nearest = double.PositiveInfinity;
        foreach (var candidate in bars)
        {
            double dx = (candidate.X - name.CenterX / width) * width / height, dy = candidate.Y - name.CenterY / height;
            if (dy is > -.015 or < -.12 || Math.Abs(dx) > .13) continue;
            double distance = _offset is { } known ? Math.Abs(dx - known.X * size) + Math.Abs(dy - known.Y * size * size) : Math.Abs(dx) - dy;
            if (distance < nearest) { nearest = distance; bar = candidate; }
        }
        if (bar is { } found && (_offset is null || nearest < .035))
        {
            double ox = (found.X - name.CenterX / width) * width / height / size, oy = (found.Y - name.CenterY / height) / (size * size);
            _offset = _offset is { } old ? (old.X + (ox - old.X) * .2, old.Y + (oy - old.Y) * .2) : (ox, oy);
            shared.SawBar(found, ticks);
            return found;
        }
        // A lone gold strip somewhere else is not the player's bar.
        if (_offset is not { } offset) return null;
        // The bar is covered, spent or lost in a gold floor. The name still says where it is.
        var estimate = (X: Math.Clamp(name.CenterX / width + offset.X * size * height / width, 0, 1),
            Y: Math.Clamp(name.CenterY / height + offset.Y * size * size, 0, 1));
        shared.SawBar(estimate, ticks);
        return estimate;
    }

    /// <summary>Looks for the name anywhere in one picture. For checks and capture setup, not for every live frame.</summary>
    internal NbaNameMatch? FindAnywhere(MeterPixels pixels, int width, int height, int stride)
    {
        Prepare(height, wait: true);
        _area.Read(pixels, width, height, stride, 0, 0, width, height);
        NbaNameMatch? best = null, other = null;
        foreach (var level in _levels) Consider(level.Search(_area, 0, 0, width, height, level.Height >= 24 ? 2 : 1), ref best, ref other);
        return Clear(best, other);
    }

    private NbaNameMatch? Locate(MeterPixels pixels, int width, int height, int stride, long ticks, List<(double X, double Y)> bars)
    {
        NbaNameMatch? best = null, other = null;
        if (_last is { } last && ticks >= last.Ticks && ticks - last.Ticks < Stopwatch.Frequency / 2)
        {
            // Look close by first. A fast cut or a camera change needs the wider area.
            double wait = (ticks - last.Ticks) / (double)Stopwatch.Frequency;
            int widest = last.Level + 3;
            ReadAround(pixels, width, height, stride, last.X * width, last.Y * height, (int)(height * .03), (int)(height * .03), widest);
            if (Near(last, .03, 2, ref best, ref other) is { } close) return close;
            int far = (int)(height * Math.Min(.07 + wait * .5, .14));
            ReadAround(pixels, width, height, stride, last.X * width, last.Y * height, far, far, widest);
            if (Near(last, Math.Min(.07 + wait * .5, .14), wait < .1 ? 1 : 3, ref best, ref other) is { } moved) return moved;
            best = other = null;
        }
        if (DuringShot) return null;
        // The name can be at any size after it was lost. Spread that search over several pictures
        // so that a live frame is never held up. The size seen last is tried first.
        _turn++;
        bool underBar = bars.Count > 0 && (_turn & 1) == 0;
        if (underBar)
        {
            // The name is drawn under the bar. Several gold shapes can look like a bar, but only one has the name.
            int count = Math.Min(bars.Count, 8);
            for (int left = SizesPerPicture; left > 0;)
            {
                int bar = _barTurn / _levels.Length % count, first = _barTurn % _levels.Length;
                int steps = Math.Min(left, _levels.Length - first);
                double x = bars[bar].X * width + height * .01, y = (bars[bar].Y + .065) * height;
                int across = (int)(height * .12), down = (int)(height * .06);
                ReadAround(pixels, width, height, stride, x, y, across, down, _levels.Length - 1);
                for (int i = 0; i < steps; i++) Look(ByLikelihood(first + i), x, y, across, down, ref best, ref other);
                _barTurn += steps; left -= steps;
            }
        }
        else
        {
            // Neither helped. Check one size in one part of the court.
            const int parts = 6;
            int top = height / 3, part = _courtTurn % parts, tall = (height - top + parts - 1) / parts;
            int size = ByLikelihood(_courtTurn / parts % _levels.Length);
            _courtTurn++;
            int from = top + part * tall, through = Math.Min(height, from + tall + _levels[size].Height);
            _area.Read(pixels, width, height, stride, 0, from, width, through);
            Consider(_levels[size].Search(_area, 0, from, width, from + tall, _levels[size].Height >= 24 ? 2 : 1), ref best, ref other);
        }
        if (Clear(best, other, underBar ? UnderBar : Accept) is not { } found) return null;
        // A neighboring size can fit better.
        int level = Array.IndexOf(_levels, found.Level), near = (int)(height * .008);
        ReadAround(pixels, width, height, stride, found.CenterX, found.CenterY, near, near, level + 3);
        for (int i = level - 3; i <= level + 3; i++) Look(i, found.CenterX, found.CenterY, near, near, ref best, ref other);
        return best;

        NbaNameMatch? Near((double X, double Y, int Level, long Ticks) last, double distance, int spread, ref NbaNameMatch? best, ref NbaNameMatch? other)
        {
            int reach = (int)(height * distance);
            // The size changes little between pictures, so a good fit close to the last size settles it.
            for (int away = 0; away <= spread; away++)
            {
                Look(last.Level - away, last.X * width, last.Y * height, reach, reach, ref best, ref other);
                if (away > 0) Look(last.Level + away, last.X * width, last.Y * height, reach, reach, ref best, ref other);
                if (away == 1 && best is { Score: >= .65 }) break;
            }
            return Clear(best, other, Follow);
        }
    }

    private int ByLikelihood(int turn)
    {
        // 0, 1, -1, 2, -2 ... around the size seen last, then whatever remains on the longer side.
        int step = (turn + 1) / 2 * ((turn & 1) == 1 ? 1 : -1), room = Math.Min(_likely, _levels.Length - 1 - _likely);
        if (Math.Abs(step) <= room) return _likely + step;
        return _likely < _levels.Length - 1 - _likely ? turn : _levels.Length - 1 - turn;
    }

    private void ReadAround(MeterPixels pixels, int width, int height, int stride, double x, double y, int across, int down, int largest)
    {
        var level = _levels[Math.Clamp(largest, 0, _levels.Length - 1)];
        int halfWidth = level.Width / 2 + 2, halfHeight = level.Height / 2 + 2;
        _area.Read(pixels, width, height, stride, (int)x - across - halfWidth, (int)y - down - halfHeight,
            (int)x + across + halfWidth, (int)y + down + halfHeight);
    }

    private void Look(int level, double x, double y, int across, int down, ref NbaNameMatch? best, ref NbaNameMatch? other)
    {
        if ((uint)level >= (uint)_levels.Length) return;
        var size = _levels[level];
        int left = (int)(x - size.Width * .5), top = (int)(y - size.Height * .5);
        Consider(size.Search(_area, left - across, top - down, left + across, top + down), ref best, ref other);
    }

    private static void Consider(NbaNameMatch? found, ref NbaNameMatch? best, ref NbaNameMatch? other)
    {
        if (found is not { } match) return;
        if (best is not { } leader) { best = match; return; }
        bool same = Math.Abs(match.CenterX - leader.CenterX) < leader.Level.Width * .5 && Math.Abs(match.CenterY - leader.CenterY) < leader.Level.Height;
        if (match.Score > leader.Score) { if (!same) other = leader; best = match; }
        else if (!same && (other is null || match.Score > other.Value.Score)) other = match;
    }

    private static NbaNameMatch? Clear(NbaNameMatch? best, NbaNameMatch? other, double least = Accept) =>
        best is { } match && match.Score >= least && (other is not { } rival || match.Score - rival.Score >= .15) ? match : null;

    // Drawing every size takes several milliseconds. Live play keeps using the bar until that is done.
    private void Prepare(int height, bool wait)
    {
        var stencil = shared.Stencil;
        if (!ReferenceEquals(stencil, _stencil) || height != _height)
        {
            _stencil = stencil; _height = height;
            _levels = [];
            Reset();
            _drawing = stencil is null ? null : Task.Run(() => Levels(stencil, height));
        }
        if (_drawing is not { } drawing || (!wait && !drawing.IsCompleted)) return;
        _drawing = null;
        _levels = drawing.GetAwaiter().GetResult();
        _likely = 0;
        for (int i = 1; i < _levels.Length; i++)
            if (Math.Abs(_levels[i].Scale * stencil!.FrameHeight / height - 1) < Math.Abs(_levels[_likely].Scale * stencil.FrameHeight / height - 1)) _likely = i;
    }

    // One saved image covers every distance and resolution. Longer names need finer steps
    // because an error in size adds up toward the ends of the name.
    internal static NbaNameLevel[] Levels(NbaNameStencil stencil, int height)
    {
        double step = 1 + Math.Clamp(.4 * stencil.Height / stencil.Width, .02, .07);
        var levels = new List<NbaNameLevel>();
        for (double size = Smallest; size <= Largest; size *= step)
            if (stencil.Level(size * height / stencil.FrameHeight) is { } level) levels.Add(level);
        return levels.ToArray();
    }
}
