using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class MidRangeChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    internal static void Run()
    {
        Reads();
        Counts();
        Possession();
        AfterBasket();
        Chooses();
        Console.WriteLine("SUCCESS scoreboard text, possession, counted baskets and mid-range choices.");
    }

    private static VisionTextRegion Text(string text, double left, double top, double width = .02) => new(text, .95, new(left, top, width, .02));

    // Text as it sits in a full Street Kings frame.
    private static NbaHudRead Frame(params VisionTextRegion[] extra)
    {
        VisionTextRegion[] all = [Text("PTS", .872, .054), Text("REB", .9, .054), Text("V.TEPES III", .212, .93, .09), Text("THE SHELL", .716, .93, .07), .. extra];
        return NbaHudRead.Parse(crop => all.Where(t => t.Bounds.Left >= crop.Left && t.Bounds.Top >= crop.Top && t.Bounds.Left + t.Bounds.Width <= crop.Left + crop.Width && t.Bounds.Top + t.Bounds.Height <= crop.Top + crop.Height)
            .Select(t => t with { Bounds = new((t.Bounds.Left - crop.Left) / crop.Width, (t.Bounds.Top - crop.Top) / crop.Height, t.Bounds.Width / crop.Width, t.Bounds.Height / crop.Height) }).ToArray());
    }

    private static void Reads()
    {
        var mine = Frame(Text("19", .343, .92), Text("12", .872, .03), Text("TepesIIl", .5, .7, .05));
        Check(mine is { Playing: true, OurClock: true, Clock: 19, Points: "12", OtherHasBall: false, OutOfBounds: false }, "The user's possession was misread.");
        Check(Frame(Text("8", .637, .92), Text("Mays", .5, .5, .04)) is { OurClock: false, Clock: 8, OtherHasBall: true }, "The other team's possession was misread.");
        Check(Frame(Text("152", .872, .03, .035)) is { Points: "152", PointsTouchRebounds: true }, "Merged points and rebounds were not noticed.");
        Check(Frame(Text("OUT OFBOUNDS", .35, .87, .08)).OutOfBounds, "Out of bounds was missed.");
        Check(!NbaHudRead.Parse(_ => []).Playing, "A menu counted as a game.");
    }

    private static NbaHudRead Hud(string? points = null, bool? ours = null, int? clock = null, string? feet = null, bool merged = false, bool other = false) =>
        new(true, false, ours, clock, points, merged, feet is null ? null : new("rhythm", "excellent", "none", "", null, feet, null), other);

    private static NbaMake[] Play(params (double Seconds, NbaHudRead Read)[] reads)
    {
        var game = new NbaGameTracker();
        return reads.SelectMany(r => game.Update(r.Seconds, r.Read)).ToArray();
    }

    private static void Counts()
    {
        NbaMake[] Shot(string from, string to, string? feet) => Play((0, Hud(from)), (.5, Hud(from)), (1, Hud(from, feet: feet)), (1.5, Hud(to, feet: feet)), (2, Hud(to, feet: feet)), (4, Hud(to)));
        Check(Shot("6", "8", "15'11") is [{ Points: 2 } make] && Math.Abs(make.Feet!.Value - 15.917) < .01 && NbaMidRangeGoal.Counts(make), "A mid-range basket was not counted.");
        Check(Shot("6", "8", "22'4") is [var line] && NbaMidRangeGoal.Counts(line), "A two on the line was not counted.");
        Check(Shot("6", "9", "23'10") is [{ Points: 3 } three] && !NbaMidRangeGoal.Counts(three), "A three counted as mid-range.");
        Check(Shot("6", "8", "4'2") is [var close] && !NbaMidRangeGoal.Counts(close), "A close shot counted as mid-range.");
        Check(Shot("6", "8", null) is [var unknown] && !NbaMidRangeGoal.Counts(unknown), "A basket without a distance was counted.");
        Check(Shot("6", "6", "15'0").Length == 0, "A miss or someone else's shot was counted.");
        Check(Play((0, Hud("12")), (.5, Hud("12")), (1, Hud("14", feet: "15'0")), (1.5, Hud("12")), (2, Hud("12"))).Length == 0, "One wrong read counted a basket.");
        Check(Play((0, Hud("12")), (.5, Hud("12")), (1, Hud("152", merged: true, feet: "26'9")), (1.5, Hud("152", merged: true)), (2, Hud("15"))) is [{ Points: 3 }], "Merged points and rebounds lost a basket.");
        Check(Play((0, Hud("15")), (.5, Hud("15")), (1, Hud("18", feet: "25'10")), (1.5, new(false)), (2, new(false))) is [{ Points: 3 }], "The basket that ended the game was lost.");
        var next = Enumerable.Range(0, 6).Select(i => (1 + i * .5, Hud("0")));
        Check(Play([(0, Hud("15")), (.5, Hud("15")), .. next, (5, Hud("2", feet: "14'0")), (5.5, Hud("2"))]) is [{ Points: 2 }], "A new game did not start from its own points.");
    }

    private static void Possession()
    {
        var game = new NbaGameTracker();
        NbaPhase At(double t, NbaHudRead read) { game.Update(t, read); return game.Phase; }
        Check(At(0, Hud()) == NbaPhase.Unknown, "Possession was guessed.");
        Check(At(.5, Hud(ours: true, clock: 20)) == NbaPhase.OurBall && game.Mine, "The user's ball was missed.");
        Check(At(1, Hud(ours: true, clock: 19, other: true)) == NbaPhase.OurBall && !game.Mine, "A teammate's ball was given to the user.");
        Check(At(2, Hud()) == NbaPhase.OurBall, "One unread clock lost the possession.");
        Check(At(2.5, Hud(ours: false, clock: 23)) == NbaPhase.TheirBall, "A turnover was missed.");
        Check(At(4.5, Hud(ours: false, clock: 23)) == NbaPhase.Stopped, "A stopped clock counted as play.");
        Check(At(5, Hud(ours: false, clock: 22)) == NbaPhase.TheirBall, "Play did not resume.");
        Check(At(5.5, Hud(ours: false, clock: 22) with { OutOfBounds = true }) == NbaPhase.Stopped, "Out of bounds counted as play.");
        Check(At(9, Hud()) == NbaPhase.Unknown, "An old clock was trusted.");
    }

    private static void AfterBasket()
    {
        var game = new NbaGameTracker();
        void At(double t, NbaHudRead read) => game.Update(t, read);
        At(0, Hud("6", true, 9)); At(.5, Hud("6", true, 9)); At(1, Hud("8", true, 24, "15'0")); At(1.5, Hud("8", true, 24));
        Check(game.Phase == NbaPhase.Stopped, "Play went on after the user scored.");
        At(2, Hud("8", false, 24));
        Check(game.Phase == NbaPhase.TheirBall, "The other team did not get the ball after a basket.");
    }

    private static void Chooses()
    {
        string? Pick(NbaOffenseView view)
        {
            var options = NbaMidRangeGoal.Options(view);
            return new GoalEngine([new(NbaMidRangeGoal.Kind)]).Choose(options.Select(o => o.Option).ToArray())?.Option.Id;
        }
        NbaOffenseView Ball(CourtPoint me, params CourtPoint[] others) => new(NbaPhase.OurBall, true, 15, me, others);
        Check(Pick(Ball(new(0, 15), new CourtPoint(0, 5))) == "shootMidRange", "An open mid-range shot was passed up.");
        Check(Pick(Ball(new(0, 23.7))) == "moveToMidRange" && Pick(Ball(new(0, 23.7)) with { Clock = 3 }) == "shootMidRange", "A shot on the line was rushed, or passed up with the clock running out.");
        foreach (var at in new CourtPoint[] { new(0, 24.5), new(22.5, 2), new(0, 5), new(3, 9) })
            foreach (int clock in new[] { 15, 2 })
                Check(Pick(Ball(at) with { Clock = clock }) == "moveToMidRange", $"A shot outside mid-range was taken from {at}.");
        Check(Pick(Ball(new(0, 15), new CourtPoint(0, 13))) == "moveToMidRange", "A guarded shot was forced.");
        Check(Pick(Ball(new(0, 15), new CourtPoint(0, 13)) with { Clock = 3 }) == "shootMidRange", "The shot clock ran out.");
        Check(Pick(Ball(new(0, 15)) with { Mine = false }) == "getOpen", "A shot was tried without the ball.");
        Check(Pick(Ball(new(0, 15)) with { Phase = NbaPhase.TheirBall }) == "defend" && Pick(Ball(new(0, 15)) with { Phase = NbaPhase.Stopped }) == "wait", "The goal played without possession.");

        var attack = new NbaAttack();
        attack.Update(0, NbaPhase.TheirBall, new(0, 5));
        Check(!attack.Update(1, NbaPhase.OurBall, new(0, 14)), "A rebound was shot at the wrong basket.");
        Check(attack.Update(2, NbaPhase.OurBall, new(0, 45)) && attack.Update(4, NbaPhase.OurBall, new(0, 15)), "The attack never started.");
        Check(!attack.Update(5, NbaPhase.Stopped, null) && attack.Update(6, NbaPhase.OurBall, new(0, 15)), "A stoppage ended the attack.");
        Check(!attack.Update(7, NbaPhase.TheirBall, null) && !attack.Update(8, NbaPhase.OurBall, new(0, 14)) && attack.Update(15, NbaPhase.OurBall, new(0, 14)), "A steal near half court never became an attack.");
        Check(Pick(Ball(new(0, 15)) with { Attacking = false }) == "bringUp", "A shot was taken at the wrong basket.");

        // Standing at the top with someone on the left, the move goes down the picture's right side.
        var move = NbaMidRangeGoal.Options(Ball(new(0, 28), new CourtPoint(-8, 12), new CourtPoint(-2, 15))).Single(o => o.Option.Id == "moveToMidRange").Move!.Value;
        Check(move.Target.Across > 0 && move.StickX > 0 && move.StickY > 0 && NbaMidRangeGoal.InRange(move.Target), "The move went to a guarded spot or the wrong way.");
    }
}
