using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

/// <summary>Street Kings draws two blue pointers on the floor, facing each other.
/// Match their projected floor positions, then refine the target with visible feet.</summary>
internal sealed class MatchupArrows
{
    private CourtPoint? _tracked, _candidate, _switch;
    private double _switchAt;
    private CourtPoint _velocity;
    private readonly AssignmentAppearance _appearance = new();
    private double _seen, _candidateTime;
    internal bool Coasting { get; private set; }

    internal void Reset()
    {
        _switch = _candidate = _tracked = null;
        _appearance.Reset();
        _velocity = default;
    }

    internal CourtPoint? Observe(double now, in VisionSceneInput scene, ReadOnlySpan<byte> frame, int stride,
        ProjectedCourt court, VisionPoint? foot, VisionPersonPose? own)
    {
        Coasting = false;
        int w = scene.SourceWidth, h = scene.SourceHeight;
        double dt = now - _seen;
        // A fresh visual observation renews the track regardless of arrow age.
        // Keep a known uniform longer for reacquisition than for blind steering.
        if (_tracked.HasValue && (dt < 0 || dt > (_appearance.Known ? 1.25 : .4))) Reset();
        var predicted = _tracked + _velocity * Math.Clamp(dt, 0, .2);
        CourtPoint? pair = null, single = null, follow = null;
        double bestPair = 0, nextPair = 0, bestSingle = 0, nearest = double.MaxValue, second = double.MaxValue;
        var player = foot is { } origin ? court.OnFloor(origin.X, origin.Y) : default;
        _pointers.Clear();
        var pointers = foot.HasValue ? Find(frame, w, h, stride, court) : _pointers;
        foreach (var arrow in pointers)
        {
            var ray = arrow.At - player;
            // A mark next to our own feet is the origin, never the opponent.
            if (ray.Length < 5 || arrow.Contrast < 26 || ray.Length > 55) continue;
            // A fragmented origin pointer at midcourt can project more than
            // five feet from the bar. Keep it as support, never as the target.
            if (arrow.Span < 1.05 || (ray.Length < 8 && arrow.Span < 1.55)) continue;
            var direction = ray.Unit();
            var end = arrow.At + direction * 3.5;
            if (Math.Abs(end.Across) > 27 || end.Out is < -7 or > 85) continue;
            double support = 0;
            foreach (var near in pointers)
            {
                var offset = near.At - player;
                if (offset.Length is < .8 or > 7 || offset.Length >= ray.Length * .7) continue;
                double alignment = offset.Unit().Dot(direction);
                if (alignment > .73) support = Math.Max(support, alignment);
            }

            // The detector can miss the opponent entirely in a wide shot. Use the
            // arrow's floor position until a nearby pair of feet is unambiguous.
            double closest = 4, runnerUp = double.MaxValue;
            CourtPoint? feet = null;
            foreach (var pose in scene.Sample.People)
            {
                if (ReferenceEquals(own, pose) || pose.Confidence < .35 || pose.Bounds.Height < .055) continue;
                var bounds = pose.Bounds;
                var at = court.OnFloor(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height);
                double distance = (at - end).Length;
                if (distance < closest) { runnerUp = closest; closest = distance; feet = at; }
                else runnerUp = Math.Min(runnerUp, distance);
            }
            if (feet.HasValue && runnerUp - closest > .85) end = feet.Value;
            double score = arrow.Contrast * (1 + support);
            if (predicted is { } old && (old - end).Length < 5) score *= 1.5;
            if (support == 0)
            {
                if (score >= (feet.HasValue ? 36 : 52) && score > bestSingle) { bestSingle = score; single = end; }
                continue;
            }
            if (score > bestPair) { nextPair = bestPair; bestPair = score; pair = end; }
            else nextPair = Math.Max(nextPair, score);
        }
        // A single marker may reacquire the same opponent, never select a different one.
        // When our pointer is covered by the stamina bar, require two opponent reads.
        var found = bestPair > nextPair * 1.2 ? pair : null;
        if (pair == null && single is { } one && _candidate is { } prior &&
            now - _candidateTime is > 0 and <= .3 && (one - prior).Length < 4 &&
            (predicted is not { } known || (one - known).Length < 3 + 16 * Math.Min(dt, .2)))
            found = one;
        _candidate = pair == null ? single : null;
        _candidateTime = now;
        if (found is { } next && predicted is { } held && (next - held).Length > 3 + 16 * Math.Min(dt, .2))
        {
            bool confirmed = _switch is { } pending && now - _switchAt is > 0 and <= .3 &&
                (next - pending).Length < 2 + 18 * (now - _switchAt);
            _switch = next;
            _switchAt = now;
            if (!confirmed) found = null;
            else { _appearance.Reset(); _velocity = default; }
        }
        else _switch = null;
        if (found is { } assigned)
        {
            if (predicted is { } last && (assigned - last).Length > 6 + 22 * Math.Min(dt, .2))
                _appearance.Reset();
            _appearance.Find(frame, stride, w, h, court, assigned, now, learn: true);
        }
        else if (predicted is { } expected)
        {
            var visible = _appearance.Find(frame, stride, w, h, court, expected, now, learn: false);
            foreach (var pose in scene.Sample.People)
            {
                if (pose.Confidence < .35 || ReferenceEquals(own, pose) || pose.Bounds.Height < .055) continue;
                var at = court.OnFloor(pose.Bounds.Left + pose.Bounds.Width / 2, pose.Bounds.Top + pose.Bounds.Height);
                if (foot.HasValue && (at - player).Length < 1) continue;
                double distance = (at - (visible ?? expected)).Length;
                if (distance < nearest) { second = nearest; nearest = distance; follow = at; }
                else second = Math.Min(second, distance);
            }

            // A visual match can separate crossing players. Without a learned
            // uniform, require a single unambiguous pose along the motion path.
            // At the rim, a shirt in the first row of the crowd can look like
            // a player crossing under the hoop. Require an actual pointer to
            // pull a held matchup back past the baseline or out of the paint.
            if (visible is { } visual && (visual.Out < -3 ||
                (_tracked is { Length: < 7 } && visual.Length > 8 && nearest > 2)))
                visible = null;
            if (visible.HasValue)
                found = nearest < 1.6 && second - nearest > .5 ? follow : visible;
            else if (!_appearance.Known && nearest < 2 + 18 * dt && second - nearest > .85)
                found = follow;
        }
        if (found is not { } point || Math.Abs(point.Across) > 26 || point.Out is < -6 or > 89)
        {
            Coasting = dt <= .4 && predicted is { Across: >= -26 and <= 26, Out: >= -6 and <= 89 };
            return Coasting ? predicted : null;
        }

        if (_tracked is { } previous && dt is > .01 and <= .4 && (point - previous).Length < 2 + 22 * dt)
        {
            var delta = point - previous;
            _velocity = _velocity * .6 + delta.Unit() * Math.Min(18, delta.Length / dt) * .4;
        }
        else _velocity = default;
        _tracked = point;
        _seen = now;
        return point;
    }

    private readonly record struct Pointer(CourtPoint At, int Contrast, double Span);
    private readonly List<Pointer> _pointers = [];
    private readonly Queue<int> _queue = new();
    private byte[] _blue = [];

    // Sample at roughly 720p. Join nearby pixels across gaps left by video
    // compression, then reject solid patches, jerseys and marks outside the court.
    private List<Pointer> Find(ReadOnlySpan<byte> frame, int w, int h, int stride, ProjectedCourt court)
    {
        int step = Math.Max(1, (int)Math.Round(h / 720.0));
        int left = w / 9, top = h / 6, cols = (w - 2 * left) / step, rows = (h * 85 / 100 - top) / step;
        int size = cols * rows;
        if (_blue.Length < size) _blue = new byte[size];
        for (int y = 0; y < rows; y++)
        {
            int pixel = (top + y * step) * stride + left * 4;
            for (int x = 0; x < cols; x++, pixel += 4 * step)
            {
                int b = frame[pixel], g = frame[pixel + 1], r = frame[pixel + 2];
                int contrast = b - Math.Max(r, g);
                _blue[y * cols + x] = b >= 33 && contrast >= 9 && g <= 120 && r <= 120 ? (byte)contrast : (byte)0;
            }
        }

        double scale = h / (720.0 * step);
        for (int seed = 0; seed < size; seed++)
        {
            if (_blue[seed] == 0) continue;
            int x0 = cols, x1 = 0, y0 = rows, y1 = 0, count = 0, peak = _blue[seed];
            _queue.Enqueue(seed);
            _blue[seed] = 0;
            while (_queue.TryDequeue(out int at))
            {
                int x = at % cols, y = at / cols;
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
                count++;
                for (int yy = Math.Max(0, y - 2); yy <= Math.Min(rows - 1, y + 2); yy++)
                for (int xx = Math.Max(0, x - 2); xx <= Math.Min(cols - 1, x + 2); xx++)
                {
                    int index = yy * cols + xx;
                    if (_blue[index] == 0) continue;
                    peak = Math.Max(peak, _blue[index]);
                    _blue[index] = 0;
                    _queue.Enqueue(index);
                }
            }
            int width = x1 - x0 + 1, height = y1 - y0 + 1;
            if (peak < 16 || width < 8 * scale || height < 4 * scale || width > 70 * scale || height > 42 * scale ||
                width < height * .72 || count < 12 * scale * scale || count > width * height * .68) continue;
            var floor = court.OnFloor((left + (x0 + x1) * .5 * step) / w, (top + (y0 + y1) * .5 * step) / h);
            if (Math.Abs(floor.Across) > 26 || floor.Out is < -6 or > 90) continue;
            var edge = court.OnFloor((left + (x1 + .5) * step) / w, (top + (y0 + y1) * .5 * step) / h);
            _pointers.Add(new(floor, peak, 2 * (edge.Across - floor.Across) / court.DistanceScale));
        }
        return _pointers;
    }
}
