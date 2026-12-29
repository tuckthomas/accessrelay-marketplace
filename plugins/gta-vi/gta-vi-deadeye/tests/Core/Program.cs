using AccessRelay.GtaVi;
using AccessRelay.GtaViDeadeye;
using AccessRelayStudio.Core;
using System.Diagnostics;
using System.Text.Json;

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}
static VisionPersonPose Person(double x, double y, double h = .23, double confidence = .92)
{
    VisionKeypoint[] keys = new VisionKeypoint[17];
    for (int i = 0; i < keys.Length; i++)
    {
        double offset = i == 0 ? 0 : (i % 2 == 0 ? .02 : -.02) * h;
        keys[i] = new(x + offset, y + (i < 5 ? 0 : (i - 3) * h / 16), .92);
    }
    return new(new(x - .13*h, y - .09*h, .26*h, h), confidence, keys);
}
var plugin = new GtaViDeadeyePlugin();
var settings = plugin.EnablePlayerAssistance(new())!.Value;
Check(settings.GetProperty("control").GetString()=="LeftTrigger" && plugin.UsesRightStick, "Invalid binding.");
try { plugin.CreateMovementTracker(JsonSerializer.SerializeToElement(new { strength=900 })); throw new Exception("Unbounded gain."); }
catch (InvalidDataException) { }
var tracker = new HeadTracker(new());
long ticks = Stopwatch.Frequency;
var left = Person(.39, .45);
var mid = Person(.51, .48);
var right = Person(.63, .56);
VisionMovementDecision Step(int flick, params VisionPersonPose[] poses) =>
    tracker.Track(poses,flick,ticks += Stopwatch.Frequency / 30,16d/9);
var first = Step(0, right, left, mid);
Check(first is { Tracked:true, X: > 0, Y: > 0 } && first.Target?.X is > .50 and < .52,"Acquire nearest head.");
var next = Step(1, mid, right, left);
Check(next is { Tracked:true, X: > 0, Y: < 0 } && next.Target?.X > .62,"Right cycle and vertical sign.");
Check(Step(0, mid, left, Person(.62,.56)).Target?.X > .61,"Target changed on reorder.");
Check(Step(1, left, mid, right).X < 0,"Right wrap.");
Check(Step(-1, right, mid, left).Target?.X > .62,"Left wrap.");
Check(Step(-1, mid, left, right).Target?.X is > .50 and < .52,"Left cycle.");
Check(!Step(0).Tracked && !Step(0, right).Tracked, "Occlusion continued output or changed targets.");
Check(Step(0, mid).Tracked, "Short occlusion lost target.");
ticks += Stopwatch.Frequency;
Check(Step(0, left).Target?.X < .4, "Reacquire after gap.");
ticks += Stopwatch.Frequency;
Check(Step(0, Person(.5,.5)) is { Tracked:true,X:0,Y:0 }, "No center dead zone.");
Check(HeadTracker.Locate(Person(.36,.43,.5)) is null, "Player shoulder matched.");
var print=Person(.6,.4,.12,.52);
Array.Clear(print.Keypoints,7,10);
Check(HeadTracker.Locate(print) is null,"Poster-like detection matched.");
var hidden=Person(.52,.55);
Array.Clear(hidden.Keypoints,0,5);
Check(HeadTracker.Locate(hidden) is null,"Invisible head matched.");
Check(HeadTracker.Locate(Person(.49,.5) with { Keypoints=[] }) is null,"Malformed landmarks.");
var data = new byte[1280 * 720 * 4];
bool Visible() => new AimHud(data,1280,720,1280 * 4).Visible();
Check(!Visible() && !new AimHud([],1280,720,5120).Visible(), "Empty frame activated.");
var live=plugin.CreateMovementTracker(settings);
VisionMovementDecision Sample(int flick = 0) =>
    live.Analyze(new VisionSceneInput(new(0,0,ticks+=Stopwatch.Frequency/30,[mid,right,left],0,"test"),
        plugin.MovementRegion!.Value,1280,720) { HorizontalFlicks=flick }, data,1280*4);
Check(!Sample().Tracked,"LT alone activated without a weapon.");
for(int i=5;i<12;i++)
    foreach (int sign in new[]{-1,0,1})
        for(int n=-1;n<=0;n++)
        {
            int x = sign==0 ? n : sign==1 ? i : -i-1;
            int y = sign==0 ? i : n;
            data[((360+y)*1280 + 640+x)*4+1] = 220;
        }
Check(Visible() && Sample().Tracked && Sample(1).Target?.X>.62, "Reticle plus gesture.");
Array.Clear(data);
Check(!Sample().Tracked, "HUD disappearance retained lock.");
foreach (int top in new[]{46,71})
{
    Array.Clear(data);
    for(int x=1200;x<1254;x++) for(int y=top;y<top+14;y++)
        if (x%6<3) Array.Fill(data,(byte)198,(y*1280+x)*4,3);
    Check(Visible(),"Ammunition HUD not recognized.");
}
Array.Fill(data,(byte)255);
Check(!Visible(), "Bright sky matched.");
Console.WriteLine("PASS LT, aim HUD, head and self filtering, cycling, wrap, occlusion, bounded input and release.");
