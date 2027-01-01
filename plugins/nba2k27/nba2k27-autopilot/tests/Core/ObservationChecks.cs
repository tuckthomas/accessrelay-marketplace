using AccessRelay.Nba2k27Autopilot;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;
using System.Diagnostics;
using System.Text.Json;

internal sealed class ObservationChecks : IPluginHistory
{
    private readonly List<PluginHistoryEvent> _events = [];
    public HistoryOffer Offer(PluginHistoryEvent item) { _events.Add(item); return HistoryOffer.Queued; }
    internal JsonElement[] Rows(string kind) => _events.Select(e => JsonSerializer.Deserialize<JsonElement>(e.Payload))
        .Where(e => e.GetProperty("kind").GetString() == kind).ToArray();

    internal static void Hud(NbaLiveAutopilotSession session, double seconds, string? points, bool banner = false) =>
        session.ObserveHud(new((long)(seconds * Stopwatch.Frequency), new Dictionary<string, VisionTextRegion[]>
        {
            ["stats"] = points == null ? [] :
                [new("PTS", .95, new(.1, .5, .2, .1)), new(points, .95, new(.1, .2, .2, .1))],
            ["banners"] = banner ? [new("RHYTHM 25 FT", .95, new(.1, .1, .5, .1))] : [],
        }));

    internal void CheckBoundary(string cause)
    {
        var starts = Rows("gameStart");
        var ends = Rows("gameEnd");
        if (starts.Length != 2 || ends.Length != 1 || ends[0].GetProperty("source").GetString() != cause ||
            starts[0].GetProperty("gameId").GetString() != ends[0].GetProperty("gameId").GetString() ||
            starts[0].GetProperty("gameId").GetString() == starts[1].GetProperty("gameId").GetString() ||
            Rows("reward").Length != 0)
            throw new Exception($"Expected two distinct games, one {cause} and no inferred reward. Got {starts.Length} starts and {ends.Length} ends.");
    }

    private static void TeamReset()
    {
        foreach (int w in new[] { 1280, 1920, 2560 })
        {
            var sink = new ObservationChecks();
            var history = new AutopilotHistory(sink, Guid.NewGuid(), AutopilotGameMode.StreetKings);
            int h = w * 9 / 16;
            byte[] pixels = new byte[w * h * 4];
            void Box(int x, int y, int width, int height, byte blue, byte green, byte red)
            {
                for (int row = y*h/450; row < (y+height)*h/450; row++)
                for (int col = x*w/800; col < (x+width)*w/800; col++)
                {
                    int at = 4*(row*w+col);
                    pixels[at] = blue; pixels[at+1] = green; pixels[at+2] = red;
                }
            }
            void Board(double start, bool wide, int frames = 5)
            {
                Box(166,406,67,33,175,70,25);
                Box(565,407,65,32,45,50,190);
                Box(236,414,26,22,0,0,0);
                Box(wide ? 241 : 245,415,wide ? 16 : 8,20,210,210,210);
                Box(541,415,8,20,210,210,210);
                for (int i=0; i<frames; i++)
                    history.OnStreetScore((long)((start + i*.1) * Stopwatch.Frequency), new(pixels,w,h,w*4));
            }
            void HudAt(int time) => history.Observe(time * Stopwatch.Frequency,
                new(true, Points:"0"), [], -10, null, default, 0, 0, 0);
            HudAt(1); Board(2,true); Board(3,false); HudAt(4);
            Board(5,true); Board(10,false,1); Board(10.1,true); HudAt(12);
            if (sink.Rows("gameEnd").Length != 0) throw new Exception("Score animation split a game.");
            Board(20,false); HudAt(21); HudAt(22);
            sink.CheckBoundary("streetKingsScoreReset");
        }
    }

    private static void KingStreak()
    {
        var sink = new ObservationChecks();
        var history = new AutopilotHistory(sink, Guid.NewGuid(), AutopilotGameMode.StreetKings);
        var session = new NbaLiveAutopilotSession(new() { AutoStartKingOfCourt = true }, _ => {}, AutopilotChecks.Lockdown)
            { Observations = history };
        void See(double t, string? score, bool banner = false) => Hud(session, t, score, banner);
        See(1,"15"); See(2,"15");
        See(3,"18",true); See(4,"18",true);
        See(5,null);
        for (int i=6; i<=9; i++) See(i,"0");
        See(10,"18"); See(11,"18");
        if (sink.Rows("gameEnd").Length != 0) throw new Exception("Score flicker split a game.");
        // No automated restart after the win. A new score and possession follow the intermission.
        See(12,null);
        for (int i=30; i<=35; i++) See(i,"0");
        See(36,"3",true); See(37,"3",true);
        sink.CheckBoundary("confirmedPointsReset");
        var makes = sink.Rows("make");
        if (makes.Length != 2 || makes[0].GetProperty("gameId").GetString() == makes[1].GetProperty("gameId").GetString() ||
            sink.Rows("gameEnd")[0].GetProperty("spanSeconds").GetDouble() != 10)
            throw new Exception("The new game's make or the menu gap leaked into the previous game.");
        // Next opponent, no intervening menu or missing HUD sample.
        for (int i=38; i<=43; i++) See(i,"0");
        if (sink.Rows("gameEnd").Length != 2 || sink.Rows("gameStart").Length != 3 ||
            !sink.Rows("gameEnd")[1].GetProperty("startedAtZero").GetBoolean())
            throw new Exception("A second automatic continuation did not start a fresh game at zero.");

        // A loss initiates the restart even when the player never scored.
        int losses = 0;
        var restart = new KingOfCourtRestart(t => { losses++; history.OnRecap(t, "kingOfCourtLoss"); });
        restart.Update(56, KingScreen.None, 18); restart.Update(57, KingScreen.None, 17);
        for (int i=0; i<8; i++) restart.Update(58+i*.1, KingScreen.Loss);
        See(57.5,"0"); // an older HUD sample is still in flight
        See(59,null); See(60,"0");
        history.OnLiveClock(61 * Stopwatch.Frequency, false);
        See(62,"0");
        if (losses != 1 || sink.Rows("gameStart").Length != 3 || sink.Rows("gameEnd").Length != 3 ||
            sink.Rows("gameEnd")[2].GetProperty("source").GetString() != "kingOfCourtLoss")
            throw new Exception("A loss, stale HUD or wrong court clock advanced history incorrectly.");
        history.OnLiveClock(70 * Stopwatch.Frequency, true);
        See(65,"0"); See(71,"0"); See(72,"0");
        if (sink.Rows("gameStart").Length != 4 || sink.Rows("gameEnd").Length != 3)
            throw new Exception("Expected one new game after a loss.");
    }

    // The engine delivers each record once. A full or locked disk may delay the
    // goal count, but the make, the move and the recap still happened.
    private static void FailedSave()
    {
        var sink = new ObservationChecks();
        var performance = new MovePerformance();
        var saved = new List<int>();
        bool refused = true;
        var session = new NbaLiveAutopilotSession(new(), s =>
        {
            if (refused) throw new IOException("The disk is full.");
            saved.Add(s.ThreePointDone);
        }, AutopilotChecks.Lockdown, performance)
        { Observations = new(sink, Guid.NewGuid(), AutopilotGameMode.StreetKings) };

        void See(int second, int three, bool make = false)
        {
            var bytes = new MemoryStream();
            using var w = new BinaryWriter(bytes);
            w.Write("AP01"u8);
            w.Write(make ? 17 : 1);
            foreach (int n in new[] { 0, three, 600, 600 }) w.Write(n);
            if (make)
            {
                w.Write(1); w.Write(1); w.Write(1); w.Write(4.0);
                w.Write(Move.Length); w.Write(System.Text.Encoding.ASCII.GetBytes(Move));
            }
            w.Write((long)second * Stopwatch.Frequency);
            foreach (int n in new[] { 1, 1, 18, three * 3, three * 3, -1 }) w.Write(n);
            w.Write(-1.0); w.Write(-1.0); w.Write(0);
            for (int i = 0; i < NbaCourtLines.Count; i++) w.Write(0.0);
            w.Write(make ? 1 : 0);
            if (make) { w.Write(second - .5); w.Write(3); w.Write(25.0); w.Write(0); w.Write(0); }
            session.AcceptPolicyEvent(1, (long)second * Stopwatch.Frequency, bytes.ToArray());
        }
        See(1, 0); See(2, 0);
        See(3, 1, make: true);
        if (sink.Rows("make").Length != 1 || performance.Scores.Values.Sum(s => s.Samples) != 1)
            throw new Exception("A failed save lost a make or a move result.");
        See(4, 1);
        refused = false;
        See(5, 1);
        See(6, 1);
        if (!saved.SequenceEqual([1])) throw new Exception("The goal count was not saved once the disk recovered.");
        See(7, 2, make: true);
        if (!saved.SequenceEqual([1, 2]) || sink.Rows("make").Length != 2 || performance.Scores.Values.Sum(s => s.Samples) != 2)
            throw new Exception("A make was repeated or lost after the disk recovered.");
    }
    private const string Move = "crossover";

    internal static void Run()
    {
        KingStreak();
        TeamReset();
        FailedSave();
        var history = new ObservationChecks();
        var recorder = new AutopilotHistory(history, Guid.NewGuid(), "street-kings");
        void Observe(int second, NbaAutopilotHudRead hud, NbaAutopilotMake[]? makes = null, int three = 0) =>
            recorder.Observe(second * Stopwatch.Frequency, hud, makes ?? [], 5, new CourtPoint(0,25), default, 0, three);
        var play = new NbaAutopilotHudRead(true, OurClock:true, Clock:18, Points:"0");
        for (int i=1; i<=5; i++) Observe(i,play);
        if (history._events.Count != 2) throw new Exception("Shot request treated as a result.");
        Observe(6,play with { BannerKey = "excellent" });
        Observe(7,play with { BannerKey = "excellent" });
        if (history._events.Count != 3) throw new Exception("Timing banner counted twice or treated as a basket.");
        Observe(8,play with {OurClock=false}, [new(7,3,25,new CourtPoint(0,25))], 1);
        Observe(9,play with {TurnoverNotice=true});
        Observe(10,play with {TurnoverNotice=true});
        for(int i=11; i<=65; i++) Observe(i,play);
        var menu = new NbaAutopilotHudRead(false, RematchPromptVisible:true, EarnedVc:345);
        Observe(66,menu); Observe(67,menu); Observe(68,menu);
        var items = history._events.Select(e=>JsonSerializer.Deserialize<JsonElement>(e.Payload)).ToArray();
        JsonElement One(string key) => items.Single(e=>e.GetProperty("kind").GetString()==key);
        if (One("make").GetProperty("points").GetInt32()!=3 || One("attempt").GetProperty("zone").GetString()!="ThreePoint"
            || One("gameEnd").GetProperty("threePointProgress").GetInt32()!=1 || One("reward").GetProperty("vc").GetInt32()!=345
            || One("gameEnd").GetProperty("observedSeconds").GetDouble()!=64 || !One("gameEnd").GetProperty("startedAtZero").GetBoolean()
            || history._events.Select(e=>e.Key).Distinct().Count()!=items.Length || items.Any(e=>e.GetRawText().Contains("excellent")))
            throw new Exception("Observed game evidence mismatch.");
        _ = One("turnover");
        var results = items.Where(e=>e.GetProperty("kind").GetString()=="possessionResult")
            .Select(e=>e.GetProperty("source").GetString()).ToArray();
        if (!results.SequenceEqual(["confirmedPlayerPoints", "turnoverNotice"]))
            throw new Exception("Possession results must use confirmed scoring or explicit turnover evidence.");
        Observe(69,play);
        Observe(80,play with {OurClock=false}, [new(76,2,16)]);
        if(!history._events.Any(e=>JsonSerializer.Deserialize<JsonElement>(e.Payload).GetProperty("source").GetString()=="unresolved"))
            throw new Exception("Missing coverage must leave the possession unresolved.");
        if (NbaAutopilotHudRead.ReadEarnedVc("VC 350000")!=null || NbaAutopilotHudRead.ReadEarnedVc("VC earned 1,200")!=null
            || NbaAutopilotHudRead.ReadEarnedVc("Earned VC +345")!=345)
            throw new Exception("A balance or ambiguous amount cannot be used as a reward.");
        Console.WriteLine("PASS Autopilot observations, King of the Court streaks and loss, team score resets, challenge progress and reward evidence.");
    }
}
