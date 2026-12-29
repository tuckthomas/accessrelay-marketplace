using AccessRelay.GtaVi;
using System.Diagnostics;
using System.Text.Json;
using AccessRelay.GtaViLegwork;
using AccessRelayStudio.Core;

static void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}
static long T(int ms) => (long)((ms + 1000) * (Stopwatch.Frequency / 1000d));
static VisionPersonPose Person(double x, double y = .5)
{
    var k = new VisionKeypoint[17];
    for (int i = 0; i < k.Length; i++)
    {
        double dy = i switch { < 5 => -.13, < 11 => -.09, < 13 => -.036, < 15 => .014, _ => .069 };
        k[i] = new(x + (i % 2 == 0 ? .016 : 0), y + dy, .94);
    }
    return new(new(x - .028, y - .15, .072, .235), .93, k);
}

var plugin = new GtaViLegworkPlugin();
var defaults = plugin.EnablePlayerAssistance(new())!.Value;
Check(plugin.UsesRightStick && plugin.UsesRightTriggerPulses && LegSettings.Parse(defaults) == new LegSettings(),
    "Wrong defaults.");
foreach (var bad in new object[] { -1, 0, 1.1, 11, "2", true })
{
    try
    {
        LegSettings.Parse(JsonSerializer.SerializeToElement(new { control = "LeftTrigger", shotsPerTarget = bad, strength = 65, radius = 16 }));
        throw new Exception($"Accepted {bad}.");
    }
    catch (InvalidDataException) { }
}
var hidden = Person(.5);
Array.Clear(hidden.Keypoints,13,4);
Check(LegPose.Locate(hidden) == null && LegPose.Locate(hidden with { Keypoints = [] }) == null,
    "Inferred a leg from a box.");
var other = Person(.5);
other.Keypoints[13] = default;
Check(LegPose.Locate(other)?.Aim.X > .51, "Visible other leg ignored.");
var left = Person(.5);
var right = Person(.62);
var tracker = new LegTracker(new());
VisionMovementDecision Step(int ms, int? count, int pulse, params VisionPersonPose[] people) =>
    tracker.Track(people, T(ms), 16d/9, count, pulse);
Check(!Step(0,null,0,left).Tracked, "No HUD.");
Check(!Step(10,15,0,Person(.76)).Tracked, "Initial radius ignored.");
Check(Step(40,15,0,Person(.51,.54)) is { X: > 0, Y: < 0, RightTriggerPulse: 0 }, "Wrong direction.");
Check(Step(80,15,0,left,right).RightTriggerPulse == 0, "Fired without settling.");
Check(Step(160,15,0,right,left).RightTriggerPulse == 1, "Missing first pulse.");
Check(Step(200,15,0,left,right).RightTriggerPulse == 1, "Unacknowledged request repeated with another ID.");
Check(Step(240,15,1,right,left).RightTriggerPulse == 0, "Duplicate pulse after acknowledgement.");
Check(!Step(280,14,1,right).Tracked, "Switched during occlusion.");
Check(Step(320,15,1,left,right).Status.Contains("0/2"), "Transient ammo change credited.");
Check(Step(360,14,1,left,right).RightTriggerPulse == 0, "Did not wait for confirmation.");
Check(Step(400,14,1,right,other).Status.Contains("1/2"), "Other leg reset count.");
Check(Step(480,14,1,left,right).RightTriggerPulse == 0, "Rate limit ignored.");
Check(Step(560,14,1,left,right).RightTriggerPulse == 2, "Second pulse missing.");
Step(600,14,2,left,right);
Step(640,13,2,left,right);
var advanced = Step(680,13,2,right,left);
Check(advanced is { Target.X: > .6, RightTriggerPulse: 0 }, $"Did not switch. {advanced}");
Check(Step(720,13,2,left,right).Target?.X > .6, "Returned to completed target.");
Check(Step(760,null,2,left,right) is { Tracked: false, RightTriggerPulse: 0 }, "Shot after HUD loss.");
Check(Step(1700,13,2,left) is { ReleaseRequired: true, RightTriggerPulse: 0 }, "Lost person reassigned before quota.");

tracker = new LegTracker(new(1));
Step(0,15,0,left,right); Step(40,15,0,left,right);
Check(Step(120,15,0,left,right).RightTriggerPulse == 1, "Missing single tap.");
Step(160,15,1,left,right);
Check(Step(920,15,1,right,left) is { Target.X: .5, RightTriggerPulse: 0 }, "Unfired tap credited.");
Step(960,15,1,left,right);
Check(Step(1040,15,1,left,right).RightTriggerPulse == 2, "Single retry missing.");
Step(1080,15,2,left,right);
Check(Step(1880,15,2,left,right).ReleaseRequired, "Unlimited dry firing.");
Check(new AimHud([],2560,1440,10240).ReadMagazine() == null, "Empty HUD read.");

tracker = new LegTracker(new(2));
Step(0,15,0,left,right); Step(40,15,0,left,right);
Step(120,15,0,left,right); Step(160,15,1,left,right);
Step(200,14,1,left,right); Step(240,14,1,left,right);
Check(tracker.Track([right,left],T(280),16d/9,14,1,1) is { Target.X: > .6, RightTriggerPulse: 0 },
    "Flick did not select the other person.");
Check(tracker.Track([left,right],T(320),16d/9,14,1,-1).Status.Contains("1/2"),
    "Manual switch erased per-person progress.");
Check(Step(360,0,1,left,right) is { ReleaseRequired: true, RightTriggerPulse: 0 }, "Empty magazine fired.");

// Full controller pipeline. Simulate a magazine that responds to rising RT
// edges after 120 ms and a camera that follows the right stick at 25 Hz.
const int width = 2560, height = 1440, stride = width * 4;
byte[] frame = new byte[stride * height];
void Display(int n)
{
    string[] numbers = ["75557","22227","71747","71717","55711","74717","74757","71224","75757","75717"];
    void WriteDigit(int x,int value)
    {
        int[] rows = [3,9,14,19,25];
        for (int row=0; row<5; row++)
            for (int i=0; i<3; i++)
            {
                int at = (141+rows[row])*stride + (x+3+7*i)*4;
                bool on = value >= 0 && ((numbers[value][row]-'0') & (4>>i)) != 0;
                Array.Fill(frame, on ? (byte)199 : (byte)0, at, 3);
            }
    }
    WriteDigit(2489,0); WriteDigit(2466,7);
    WriteDigit(2421,n%10); WriteDigit(2398,n>=10 ? n/10%10 : -1); WriteDigit(2375,n>=100 ? n/100 : -1);
    Check(new AimHud(frame,width,height,stride).ReadMagazine() == n, $"HUD misread at {n}.");
}
for (int n=0; n<=100; n++) Display(n);
for (int quota = 1; quota <= 10; quota++)
{
    var arbiter = new ControllerOutputArbiter(Stopwatch.Frequency);
    var cfg = JsonSerializer.SerializeToElement(new { control = "LeftTrigger", shotsPerTarget = quota, strength = 65, radius = 16 });
    arbiter.Movement.Configure(new(plugin.Id,ControlId.LeftTrigger,plugin,cfg,""));
    arbiter.Sample(default,default,true,true,false,T(0));
    var input = new ControllerState(4096,255,0,13000,-2000,0,0);
    int shots = 0, nextChange = -1, ammo = 40;
    bool down = false;
    double pan = 0;
    Display(ammo);
    for (int ms=4; ms<20000; ms+=4)
    {
        var output = arbiter.Sample(input,input,true,true,false,T(ms));
        if (ms==nextChange) Display(--ammo);
        if (ms%40==0 && arbiter.Movement.Active is { } active)
        {
            var a = Person(.5-pan);
            var b = Person(.60-pan);
            var c = Person(.70-pan);
            VisionPersonPose[] poses = ms%80==0 ? [c,b,a,a] : [a,b,c];
            active.Observe(new(new(0,0,T(ms),poses,0,"test"),plugin.MovementRegion!.Value,width,height),frame,stride);
            output = arbiter.Sample(input,input,true,true,false,T(ms));
            if (output.RightX > 0) pan = Math.Round(pan + .02, 2);
        }
        Check((output with { RightX=0,RightY=0,RightTrigger=0 }) == input, "Unrelated control changed.");
        if (!down && output.RightTrigger>0)
        {
            Check(Math.Abs(pan - (shots / quota)*.1)<.001, $"Incorrect target on shot {shots+1}, quota {quota}.");
            Check(ms>nextChange, "Fired on an unconfirmed shot.");
            nextChange = ms + 120;
            shots++;
        }
        down = output.RightTrigger>0;
        if (arbiter.Movement.Active == null) break;
    }
    Check(!down && arbiter.Movement.Active == null && shots == 3*quota && ammo == 40-shots, $"Quota {quota} failed at {shots} shots.");
    Check(arbiter.Sample(input,input,true,true,false,T(20001)) == input && arbiter.Movement.Active == null,
        "Completed hold restarted without LT release.");
    arbiter.Sample(default,default,true,true,false,T(20002));
    arbiter.Sample(input,input,true,true,false,T(20003));
    Check(arbiter.Movement.Active != null, "New LT hold did not reset the sequence.");
    Console.WriteLine($"PASS {quota} per target, {shots} controller pulses across three people, stopped after last target.");
}
Console.WriteLine("PASS settings, leg selection, occlusion, magazine, recoil delay, retry limit and controller composition.");
