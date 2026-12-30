using System.Diagnostics;
using AccessRelay.Dribble;
using AccessRelayStudio.Core;

/// <summary>The ball hand with the shared detector: which boxes count, how long they count, and when colors take over.</summary>
internal static class BallHandChecks
{
    private const int Size = 100;
    private static readonly long Start = Stopwatch.GetTimestamp();
    private static readonly VisionPersonPose Person = new(new(.20, .1, .6, .8), .95, Wrists());

    internal static void Run()
    {
        var plugin = new DribbleFactory().Create(new GamePluginContext(".", null));
        Check(plugin is IVisionObjectConsumer consumer && consumer.ObjectClasses.SequenceEqual(["ball", "rim"]), "The add-on does not ask for the shared detector.");
        var provider = (IControllerPoseProvider)plugin;
        Check(provider.CreateSignal("auto-quick-stop") is not null && provider.CreateSignal("auto-quick-stop-left") is null
            && provider.CreateSignal("crossover") is null, "Only Auto Quick Stop reads the ball hand.");

        // A blue ball: colors cannot see it, boxes can. The orange sleeve sits at the other wrist.
        var signal = provider.CreateSignal("auto-quick-stop")!;
        Look(signal, 0, Auto(0, .70), orange: 30);
        Check(signal.Read(At(0)) == 0, "One box was enough.");
        Look(signal, 60, Auto(60, .70), orange: 30);
        Check(signal.Read(At(60)) == 1, "Two boxes at the right hand did not agree.");
        // The age counts from the picture, not from the arrival of the result.
        Check(signal.Read(At(380)) == 1 && signal.Read(At(381)) == 0, "A box was used after 320 ms.");

        // The same box in two pose updates is one look.
        signal = provider.CreateSignal("auto-quick-stop")!;
        Look(signal, 0, Auto(0, .70), orange: 30);
        Look(signal, 16, Auto(0, .70), orange: 30);
        Check(signal.Read(At(16)) == 0, "One box counted twice.");

        // A current result without a ball is an answer. It must not start the color search.
        signal = provider.CreateSignal("auto-quick-stop")!;
        for (int ms = 0; ms <= 200; ms += 50) Look(signal, ms, Auto(ms, null), orange: 30);
        Check(signal.Read(At(200)) == 0, "An orange sleeve became the ball while the detector saw none.");

        // Every way of having no current result uses colors, exactly as without a detector.
        foreach (var state in new[] { VisionObjectState.Off, VisionObjectState.Missing, VisionObjectState.Loading, VisionObjectState.Late, VisionObjectState.Failed })
        {
            signal = provider.CreateSignal("auto-quick-stop")!;
            Look(signal, 0, new(state, VisionObjectMode.Auto), orange: 30);
            Look(signal, 60, new(state, VisionObjectMode.Auto), orange: 30);
            Check(signal.Read(At(60)) == -1, $"No color fallback with the detector {state}.");
        }

        // Shadow compare sees the boxes, decides by color, and counts the difference.
        var compared = (IVisionObjectConsumer)plugin;
        long before = compared.Comparison?.Compared ?? 0;
        var color = provider.CreateSignal("auto-quick-stop")!;
        signal = provider.CreateSignal("auto-quick-stop")!;
        for (int ms = 0; ms <= 480; ms += 60)
        {
            int orange = ms < 240 ? 30 : 70;
            Look(signal, ms, Auto(ms, .70) with { Mode = VisionObjectMode.Compare }, orange);
            Look(color, ms, default, orange);
            Check(signal.Read(At(ms)) == color.Read(At(ms)), "Shadow compare changed the hand.");
        }
        Check(compared.Comparison is { } counts && counts.Compared - before == 9 && counts.Agreed > 0, "Shadow compare counted " + compared.Comparison);

        // Turning the detector off in the middle leaves the last hand to age out and colors take over with their own two looks.
        signal = provider.CreateSignal("auto-quick-stop")!;
        Look(signal, 0, Auto(0, .70), orange: 30);
        Look(signal, 60, Auto(60, .70), orange: 30);
        Look(signal, 120, default, orange: 30);
        Check(signal.Read(At(120)) == 1, "One color look replaced two boxes.");
        Look(signal, 180, default, orange: 30);
        Check(signal.Read(At(180)) == -1, "Colors did not take over.");

        // Out of reach of both hands, or between them, stays unknown.
        foreach (double x in new[] { .50, .02 })
        {
            signal = provider.CreateSignal("auto-quick-stop")!;
            for (int ms = 0; ms <= 120; ms += 60) Look(signal, ms, Auto(ms, x), orange: -50);
            Check(signal.Read(At(120)) == 0, $"A ball at {x} got a hand.");
        }
        Console.WriteLine("PASS ball hand: two separate boxes, 320 ms age, empty result, color fallback, shadow comparison and switching back.");
    }

    private static VisionKeypoint[] Wrists()
    {
        var points = new VisionKeypoint[17];
        points[9] = new(.30, .5, .95);
        points[10] = new(.70, .5, .95);
        return points;
    }

    private static long At(int ms) => Start + ms * Stopwatch.Frequency / 1000;

    private static VisionObjectRead Auto(int ms, double? x) => new(VisionObjectState.Current, VisionObjectMode.Auto,
        new("test", At(ms), 1, ms, x is { } at ? [new(0, "ball", .9, new(at - .03, .52, .06, .06))] : []));

    private static void Look(IControllerPoseSignal signal, int ms, VisionObjectRead read, int orange)
    {
        var pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
            if ((y - 55) * (y - 55) + (x - orange) * (x - orange) <= 25)
                (pixels[(y * Size + x) * 4], pixels[(y * Size + x) * 4 + 1], pixels[(y * Size + x) * 4 + 2]) = (32, 95, 190);
        signal.Observe(new VisionSceneInput(new(1, 0, At(ms), [Person], 1, "test"), new(0, 0, 1, 1), Size, Size)
            { Pixels = pixels, Width = Size, Height = Size, Stride = Size * 4, Objects = read },
            new(1, VisionSceneRole.Subject, true, Person), 1);
    }

    private static void Check(bool pass, string message) { if (!pass) throw new Exception(message); }
}
