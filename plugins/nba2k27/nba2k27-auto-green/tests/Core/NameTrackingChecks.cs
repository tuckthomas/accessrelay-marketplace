using System.Diagnostics;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

// Invented block letters stand in for a name. No real name or game picture is stored here.
internal static class NameTrackingChecks
{
    private const int Width = 1920, Height = 1080;
    private static readonly byte[] Wood = [120, 170, 215], White = [190, 194, 196], Night = [40, 34, 30];
    private const string Name = "HTELIH", Other = "LIEETT";
    private const double Size = 26;

    internal static void Run()
    {
        ImageChecks();
        TrackingChecks();
        ReaderChecks();
        CaptureChecks();
        Console.WriteLine("SUCCESS: name image cutting, resizing, tracking, saving and first reading. Synthetic lettering, not gameplay acceptance.");
    }

    private static void ImageChecks()
    {
        foreach (var floor in new[] { Wood, White, Night })
        {
            var image = CutFrom(floor) ?? throw new Exception("White letters with a dark outline did not produce a name image.");
            Check(image.Width is > 100 and < 160 && image.Height is > 24 and < 40, $"The name image was cut to {image.Width}x{image.Height}.");
            var loaded = NbaNameStencil.FromBytes(image.ToBytes());
            Check(loaded is not null && loaded.Marks.SequenceEqual(image.Marks) && loaded.FrameHeight == image.FrameHeight, "A saved name image changed when it was loaded.");
        }
        var picture = new Picture(Width, Height, White);
        Check(Cut(picture, 800, 600, 940, 626) is null, "A plain white floor produced a name image.");
        picture.Text(Name, 800, 600, Size, letters: [30, 30, 30], outline: null);
        Check(Cut(picture, 800, 600, 940, 626) is null, "Dark scoreboard lettering produced a name image.");
        Check(NbaNameStencil.FromBytes([1, 2, 3]) is null && NbaNameStencil.FromBytes(new byte[4000]) is null, "A damaged name image was accepted.");
    }

    private static void TrackingChecks()
    {
        var image = CutFrom(Wood)!;
        // One saved image must work at a distance, up close, on any floor and at any common resolution.
        foreach (var (width, height) in new[] { (1920, 1080), (1280, 720), (2560, 1440) })
        foreach (double distance in new[] { .8, 1, 1.25 })
        foreach (var floor in new[] { Wood, White, Night })
        {
            double scale = height / 1080d;
            var picture = new Picture(width, height, floor);
            picture.Text(Name, 700 * scale, 700 * scale, Size * distance * scale);
            picture.Text(Other, 300 * scale, 500 * scale, Size * distance * scale);
            var found = Tracker(image).FindAnywhere(picture.Pixels, width, height, width * 4);
            var (cx, cy) = Picture.Center(Name, 700 * scale, 700 * scale, Size * distance * scale);
            Check(found is { } match && Math.Abs(match.CenterX - cx) < 4 && Math.Abs(match.CenterY - cy) < 4,
                $"The name was not found at {height}p and {distance:P0} size. {found?.Score:F2} at {found?.CenterX:F0},{found?.CenterY:F0}, expected {cx:F0},{cy:F0}.");
            var absent = new Picture(width, height, floor);
            absent.Text(Other, 700 * scale, 700 * scale, Size * distance * scale);
            var wrong = Tracker(image).FindAnywhere(absent.Pixels, width, height, width * 4);
            Check(wrong is null, $"Another player's name was accepted at {height}p and {distance:P0} size with {wrong?.Score:F2}.");
        }

        // Two gold bars hide the player from the old search. The name says which bar is theirs.
        long at = Stopwatch.Frequency;
        var tracker = Tracker(image);
        var scene = new Picture(Width, Height, Wood);
        scene.Bar(700, 640); scene.Bar(1300, 800); scene.Text(Name, 700, 690, Size);
        Check(NbaMeterDetector.FindIndicator(scene.Pixels, Width, Height, Width * 4) is null, "The two-bar picture does not test the name.");
        var mark = Follow(tracker, scene, ref at);
        Check(mark is { } own && Math.Abs(own.X * Width - 760) < 12 && Math.Abs(own.Y * Height - 640) < 8, $"The name did not select the player's bar. {mark}");

        // The bar disappears while the player moves. The name carries the position.
        var moved = new Picture(Width, Height, Wood);
        moved.Bar(1300, 800); moved.Text(Name, 730, 680, Size);
        at += Stopwatch.Frequency / 25;
        mark = tracker.Find(moved.Pixels, Width, Height, Width * 4, at);
        Check(mark is { } estimate && Math.Abs(estimate.X * Width - 790) < 14 && Math.Abs(estimate.Y * Height - 630) < 10, $"A hidden bar lost the player. {mark}");

        // GPU color flags and raw pixels must give the same answer without reading pixels back.
        var frame = new ClassifiedMeterFrame(moved.Pixels, Width, Height, new NbaMeterSettings());
        at += Stopwatch.Frequency / 25;
        var classified = tracker.Find(new MeterPixels(frame, Width, Height), Width, Height, Width * 4, at);
        Check(classified is { } same && Math.Abs(same.X - mark!.Value.X) < .002 && Math.Abs(same.Y - mark.Value.Y) < .002 && frame.Reads == 0, "The GPU picture gave a different name position or read pixels back.");

        // A lost name is not searched for during a shot, and a lone bar still works as before.
        var plain = new Picture(Width, Height, Wood);
        plain.Bar(900, 700);
        tracker.DuringShot = true;
        at += Stopwatch.Frequency * 2;
        mark = tracker.Find(plain.Pixels, Width, Height, Width * 4, at);
        Check(tracker.Match is null && mark == NbaMeterDetector.FindIndicator(plain.Pixels, Width, Height, Width * 4), "A lone bar without a visible name was not used.");
        var untouched = new NbaNameTracker(new());
        Check(untouched.Find(plain.Pixels, Width, Height, Width * 4, at) == mark && untouched.Find(scene.Pixels, Width, Height, Width * 4, at) is null, "The bar search changed for a player without a name image.");
    }

    private static void ReaderChecks()
    {
        var directory = Directory.CreateTempSubdirectory("accessrelay-name-");
        try
        {
            var label = new NbaPlayerLabel(Name, IsLastName: true);
            var names = new NbaNameTracking();
            long now = Stopwatch.Frequency * 100;
            string mode = "mycareer";
            var monitor = new Nba2K27GameModeDetector(() => mode, names, () => label, directory.FullName, () => now);
            var scoreboard = new Nba2K27GameModeDetector(() => mode).SearchRegion;
            var scene = new Picture(Width, Height, Wood);
            scene.Bar(700, 640); scene.Text(Name, 700, 690, Size);
            var tracker = new NbaNameTracker(names);

            Check(monitor.SearchRegion == scoreboard, "The mode was not checked first.");
            Check(Observe(scoreboard, "TIME 4:20") is null && monitor.CheckInterval < TimeSpan.FromSeconds(5), "The first reading of the name was not scheduled soon.");
            var parts = Enumerable.Range(0, 4).Select(_ => monitor.SearchRegion).ToArray();
            for (double x = 0; x < .87; x += .01)
                Check(parts.Any(p => p.Left <= x && p.Left + p.Width >= Math.Min(1, x + .13)), "A name could fall between two parts of the court while the bar is unknown.");
            tracker.Find(scene.Pixels, Width, Height, Width * 4, now);
            var area = monitor.SearchRegion;
            Check(area != scoreboard && area.Left < 700d / Width && area.Left + area.Width > 850d / Width && area.Top < 690d / Height && area.Top + area.Height > 720d / Height,
                $"The area under the bar does not hold the name. {area}");
            Observe(area, Other);
            Check(names.NeedsImage, "Another name was saved.");
            Observe(area = Next(), Name);
            Check(names.NeedsImage, "One reading was enough to save a name image.");
            Observe(area = Next(), Name);
            Check(!names.NeedsImage && names.Stencil is not null, "Two matching readings did not produce a name image.");
            Check(Next() == scoreboard && monitor.CheckInterval == TimeSpan.FromSeconds(60), "Text recognition kept reading a name that has an image.");

            var saved = Directory.GetFiles(directory.FullName, "*", SearchOption.AllDirectories);
            Check(saved is [var file] && !file.EndsWith(".json") && !Path.GetFileName(file).Contains(Name, StringComparison.OrdinalIgnoreCase), "The name image was not saved under a private file name.");
            Check(new Nba2K27ShotProfileStore(directory.FullName).LoadAll().Count == 0, "A name image was mistaken for a shot profile.");
            var later = new NbaNameTracking();
            later.Select(label, directory.FullName);
            Check(!later.NeedsImage && later.Stencil!.Marks.SequenceEqual(names.Stencil!.Marks), "The next session would read the name again.");
            later.Select(new(Name, IsLastName: false), directory.FullName);
            Check(later.NeedsImage, "The gamertag reused the Last Name image.");
            later.Select(label, directory.FullName);
            later.Report(matched: true, 720);
            Check(!later.NeedsImage, "A lower resolution asked for another reading.");
            later.Report(matched: true, 2160);
            Check(later.NeedsImage, "A much higher resolution kept a small image.");
            later.Report(matched: true, 1080);
            for (int i = 0; i < 300; i++) later.Report(matched: false, 1080);
            Check(later.NeedsImage, "An image that stopped matching was kept forever.");

            // The first reading can happen under a visible bar that is gone at the next check.
            // The next area must still be inside the picture, or Studio's grade reader stops for the session.
            var lost = new NbaNameTracking();
            monitor = new(() => mode, lost, () => new(Name, IsLastName: true), null, () => now);
            Observe(monitor.SearchRegion, "TIME 4:20");
            lost.SawBar((760d / Width, 640d / Height), now);
            Observe(monitor.SearchRegion, Name);
            now += Stopwatch.Frequency * 2;
            for (int i = 0; i < 6; i++) monitor.SearchRegion.Validate();
            Check(lost.NeedsImage, "The lost bar was not tested between two readings of the name.");
            monitor = new(() => mode, names, () => label, directory.FullName, () => now);

            // A change of mode is still confirmed without a name reading in between.
            now += Stopwatch.Frequency * 61;
            tracker.Find(scene.Pixels, Width, Height, Width * 4, now);
            label = new(Other, IsLastName: false);
            Check(monitor.SearchRegion == scoreboard && Observe(scoreboard, "THE THEATER 1V1") is { OptionId: "theater" } && monitor.SearchRegion == scoreboard,
                "Reading the name interrupted a game mode change.");

            VisionCrop Next()
            {
                now += Stopwatch.Frequency * 2;
                tracker.Find(scene.Pixels, Width, Height, Width * 4, now);
                return monitor.SearchRegion;
            }
            VisionEnvironmentUpdate? Observe(VisionCrop crop, string text)
            {
                int left = (int)(crop.Left * Width), top = (int)(crop.Top * Height), w = (int)(crop.Width * Width), h = (int)(crop.Height * Height);
                var pixels = new byte[w * h * 4];
                for (int y = 0; y < h; y++) scene.Pixels.AsSpan(((top + y) * Width + left) * 4, w * 4).CopyTo(pixels.AsSpan(y * w * 4));
                var box = Picture.Bounds(Name, 700, 690, Size);
                return monitor.Observe(crop, pixels, w, h, w * 4, [new(text, .97, new((box.Left - left) / w, (box.Top - top) / h, box.Width / w, box.Height / h))], null);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void CaptureChecks()
    {
        var joints = Enumerable.Range(0, 17).Select(_ => new VisionKeypoint(.4, .45, .95)).ToArray();
        joints[5] = new(.37, .35, .95); joints[6] = new(.42, .35, .95); joints[15] = new(.38, .58, .95); joints[16] = new(.41, .58, .95);
        var picture = new Picture(Width, Height, Wood);
        picture.Text(Name, 700, 690, Size);
        var box = Picture.Bounds(Name, 700, 690, Size);
        var models = new Models { People = [new(new(.34, .22, .12, .38), .95, joints)],
            Text = [new(Name, .98, new(box.Left / Width, box.Top / Height, box.Width / Width, box.Height / Height))] };
        var names = new NbaNameTracking();
        using var tracker = new Nba2K27AutomaticTracker(new() { Gamertag = Name, Feedback = new(.4, 0, .2, .1) }, () => models, names: names);
        long at = Stopwatch.Frequency;
        VisionRegionObservation Track(int sequence) => tracker.Track(picture.Pixels, Width, Height, Width * 4, sequence, 1, at += Stopwatch.Frequency * 4 / 10);
        Track(1);
        Check(Track(2).Valid && names.Stencil is not null && models.Reads == 2, "Capture setup did not turn the recognized name into an image.");
        models.Text = [];
        for (int i = 3; i < 8; i++)
            Check(Track(i) is { Valid: true, Identity: { ObservedTag: Name, CaseSensitive: true } } seen && seen.Identity.VerifiedSequence == i, "The name image did not identify the player.");
        Check(models.Reads == 2, "Capture setup kept reading text after it had a name image.");
        picture = new(Width, Height, Wood);
        Track(8); Track(9);
        Check(!Track(10).Valid && models.Reads > 2, "A missing name kept its identity or was never read again.");
    }

    private static NbaNameStencil? CutFrom(byte[] floor)
    {
        var picture = new Picture(Width, Height, floor);
        picture.Text(Name, 700, 690, Size);
        var box = Picture.Bounds(Name, 700, 690, Size);
        return Cut(picture, box.Left, box.Top, box.Left + box.Width, box.Top + box.Height);
    }

    private static NbaNameStencil? Cut(Picture picture, double left, double top, double right, double bottom) =>
        NbaNameStencil.Cut(picture.Pixels, Width, Height, Width * 4, (left, top, right, bottom), Height);

    private static NbaNameTracker Tracker(NbaNameStencil image)
    {
        var names = new NbaNameTracking(); var label = new NbaPlayerLabel(Name, IsLastName: true);
        names.Select(label, null); names.Replace(label, image);
        return new(names);
    }

    // The search is spread over several pictures, and the sizes are drawn in the background.
    private static (double X, double Y)? Follow(NbaNameTracker tracker, Picture picture, ref long at)
    {
        tracker.FindAnywhere(picture.Pixels, Width, Height, Width * 4);
        for (int i = 0; i < 40; i++)
        {
            at += Stopwatch.Frequency / 25;
            var mark = tracker.Find(picture.Pixels, Width, Height, Width * 4, at);
            if (tracker.Match is not null) return mark;
        }
        return null;
    }

    private sealed class Picture
    {
        // Strokes of each letter on a 10 by 14 grid: left, top, right, bottom.
        private static readonly Dictionary<char, double[][]> Letters = new()
        {
            ['H'] = [[0, 0, 3, 14], [7, 0, 10, 14], [3, 5.5, 7, 8.5]],
            ['T'] = [[0, 0, 10, 3], [3.5, 3, 6.5, 14]],
            ['E'] = [[0, 0, 3, 14], [3, 0, 10, 3], [3, 5.5, 8.5, 8.5], [3, 11, 10, 14]],
            ['L'] = [[0, 0, 3, 14], [3, 11, 10, 14]],
            ['I'] = [[3.5, 0, 6.5, 14]],
        };
        private readonly int _width, _height;
        internal byte[] Pixels { get; }

        internal Picture(int width, int height, byte[] floor)
        {
            (_width, _height) = (width, height);
            Pixels = new byte[width * height * 4];
            for (int i = 0; i < Pixels.Length; i += 4) { floor.CopyTo(Pixels, i); Pixels[i + 3] = 255; }
        }

        internal static VisionCrop Bounds(string text, double left, double top, double size) => new(left, top, (text.Length * 12.5 - 2.5) * size / 14, size);
        internal static (double X, double Y) Center(string text, double left, double top, double size)
        { var b = Bounds(text, left, top, size); return (b.Left + b.Width / 2, b.Top + b.Height / 2); }

        internal void Text(string text, double left, double top, double size, byte[]? letters = null, byte[]? outline = null)
        {
            double unit = size / 14, edge = letters is null ? size * .13 : 0;
            if (edge > 0) Draw(edge, outline ?? [8, 8, 8]);
            Draw(0, letters ?? [226, 222, 226]);
            void Draw(double grow, byte[] color)
            {
                for (int i = 0; i < text.Length; i++) foreach (var s in Letters[text[i]])
                    Fill(left + (i * 12.5 + s[0]) * unit - grow, top + s[1] * unit - grow, left + (i * 12.5 + s[2]) * unit + grow, top + s[3] * unit + grow, color);
            }
        }

        internal void Bar(double left, double top) => Fill(left, top - 4, left + 120, top + 4, [40, 180, 215]);

        // Edges cover part of a pixel, as in a real picture.
        private void Fill(double left, double top, double right, double bottom, byte[] color)
        {
            for (int y = Math.Max(0, (int)top); y < Math.Min(_height, bottom); y++) for (int x = Math.Max(0, (int)left); x < Math.Min(_width, right); x++)
            {
                double cover = (Math.Min(right, x + 1) - Math.Max(left, x)) * (Math.Min(bottom, y + 1) - Math.Max(top, y));
                int at = (y * _width + x) * 4;
                for (int c = 0; c < 3; c++) Pixels[at + c] = (byte)Math.Round(Pixels[at + c] + (color[c] - Pixels[at + c]) * cover);
            }
        }
    }

    private sealed class Models : IVisionAnalysisModels
    {
        internal VisionPersonPose[] People = [];
        internal VisionTextRegion[] Text = [];
        internal int Reads;
        public string ExecutionProvider => "synthetic";
        public VisionPersonPose[] DetectPeople(ReadOnlySpan<byte> pixels, int width, int height, int stride, VisionCrop? searchRegion = null) => People;
        public VisionTextRegion[] ReadText(ReadOnlySpan<byte> pixels, int width, int height, int stride) { Reads++; return Text; }
        public void RequestStop() { }
        public void Dispose() { }
    }

    private static void Check(bool result, string message) { if (!result) throw new InvalidOperationException(message); }
}
