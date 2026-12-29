using AccessRelay.GtaVi;
using AccessRelayStudio.Core;
using AccessRelayStudio.Vision;
using AccessRelay.GtaViDeadeye;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

// Real CPU pose inference and controller composition. No controller device is opened.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 2) throw new ArgumentException("Supply a Studio recording folder and the installed pose model folder.");
var recording = args[0];
var plugin = new GtaViDeadeyePlugin();
var settings = plugin.EnablePlayerAssistance(new())!.Value;
var region = plugin.MovementRegion!.Value;
using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(recording, "recording.json")));
using var probe = Process.Start(new ProcessStartInfo("ffprobe") {
    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
    ArgumentList = { "-v", "error", "-select_streams","v:0","-show_entries","stream=width,height","-of","csv=p=0",Path.Combine(recording,"game.mp4") }
})!;
var size = probe.StandardOutput.ReadToEnd().Trim().Split(',');
probe.WaitForExit();
int width = int.Parse(size[0]), height = int.Parse(size[1]);
const int rate = 12;
var polls = File.ReadLines(Path.Combine(recording, "controller.csv")).Skip(1).Select(line =>
{
    var c = line.Split(',');
    return (ms: double.Parse(c[0]), connected: c[3]=="1", physical: Read(c, 5), composed: Read(c, 13));
}).ToArray();
static ControllerState Read(string[] c, int i) => new(ushort.Parse(c[i]), byte.Parse(c[i+1]), byte.Parse(c[i+2]),
    short.Parse(c[i+3]), short.Parse(c[i+4]), short.Parse(c[i+5]), short.Parse(c[i+6]));
static long Ticks(double ms) => (long)((ms + 1000) * Stopwatch.Frequency / 1000);

// Sample LT at 12 Hz, plus one frame each second outside a hold for the
// independent cycling test. Use source resolution for the HUD and pose crop.
int cursor=0;
var frames = new List<int>();
var intervals = new List<string>();
for (int i=0; i*1000.0/rate <= polls[^1].ms; i++)
{
    while (cursor+1<polls.Length && polls[cursor+1].ms<=i*1000.0/rate) cursor++;
    if (polls[cursor].physical.LeftTrigger > 30 || i%rate==0) frames.Add(i);
}
for (int i=0; i<frames.Count; i++)
{
    int first = frames[i];
    while (i+1<frames.Count && frames[i+1]==frames[i]+1) i++;
    intervals.Add(first==frames[i] ? $"eq(n,{first})" : $"between(n,{first},{frames[i]})");
}
using var engine = new VisionAnalysisModels(plugin.MovementModels, VisionExecutionProvider.Cpu, args[1], poseOnly:true);
using var ff = Process.Start(new ProcessStartInfo("ffmpeg") {
    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
    ArgumentList = { "-loglevel", "error", "-i", Path.Combine(recording,"game.mp4"), "-an",
        "-vf", $"fps={rate},select='{string.Join('+',intervals)}'", "-fps_mode","passthrough","-pix_fmt","bgra","-f","rawvideo","pipe:1" }
})!;
var arbiter = new ControllerOutputArbiter(Stopwatch.Frequency);
var binding = new VisionMovement.Binding(plugin.Id, ControlId.LeftTrigger, plugin, settings, args[1]);
arbiter.Movement.Configure(binding);
var data = new byte[width*height*4];
var image = new byte[VisionPoseWorker.Size*VisionPoseWorker.Size*4];
var input = ff.StandardOutput.BaseStream;
int poll=0, scans=0, active=0, hud=0, locked=0, corrections=0, cycles=0;
var id = metadata.RootElement.GetProperty("id").GetString();
var neutral = new ControllerOutputArbiter(Stopwatch.Frequency);
neutral.Movement.Configure(binding);
int neutralChanges=0;
ControllerState Neutral(ControllerState state) => state with { RightX=0, RightY=0 };
void Apply(int index)
{
    var p = polls[index];
    var sent = arbiter.Sample(p.physical,p.composed,p.connected,true,false,Ticks(p.ms));
    neutral.Sample(Neutral(p.physical),Neutral(p.composed),p.connected,true,false,Ticks(p.ms));
    if (p.connected && (sent with { RightX=p.composed.RightX, RightY=p.composed.RightY }) != p.composed)
        throw new Exception("Unrelated control changed.");
    if (p.connected && sent!=p.composed && p.physical.LeftTrigger<=30) throw new Exception("Leaked output after release.");
}
foreach (int i in frames)
{
    int n=input.ReadAtLeast(data,data.Length,false);
    if (n==0 && i==frames[^1]) break;
    if (n!=data.Length) throw new EndOfStreamException();
    double ms = i*1000.0/rate;
    while (poll<polls.Length && polls[poll].ms<=ms) Apply(poll++);
    using var frame=new CapturedVisionFrame(data,width,height,Ticks(ms),i,1,()=>{});
    var (w,h)=VisionPoseWorker.Prepare(frame,region,image);
    var people=VisionPoseWorker.Analyze(engine,image,w,h,region,CancellationToken.None);
    var scene = new VisionSceneInput(new(0,0,Ticks(ms),people,0,engine.ExecutionProvider),region,width,height);
    scans++;
    if (arbiter.Movement.Active is { } hold)
    {
        active++;
        bool visible = new AimHud(data,width,height,frame.Stride).Visible();
        if (visible) hud++;
        hold.Observe(scene,data,frame.Stride);
        var decision = hold.Latest!.Decision;
        if (decision.ReleaseRequired || decision.Tracked && !visible) throw new Exception(decision.Status);
        var p = polls[poll-1];
        var output = arbiter.Sample(p.physical,p.composed,true,true,false,Ticks(ms));
        neutral.Movement.Active?.Observe(scene,data,frame.Stride);
        var assisted = neutral.Sample(Neutral(p.physical),Neutral(p.composed),true,true,false,Ticks(ms));
        if (assisted!=Neutral(p.composed)) neutralChanges++;
        if (decision.Tracked)
        {
            // Reviewed clip: the armed person is in the doorway. A poster
            // to the right becomes central as the camera turns at 04:22.
            if (id=="game-20261227-213545-4d05cd" &&
                (ms is < 260350 or > 261950 || decision.Target is not { X: > .46 and < .55, Y: > .44 and < .55 }))
                throw new Exception($"Unexpected lock at {ms} ms: {decision.Target}.");
            locked++;
            if (output!=p.composed) corrections++;
            Console.WriteLine($"{ms/1000:F3}s {decision.Status} x={decision.Target?.X:F3} y={decision.Target?.Y:F3} RS={output.RightX},{output.RightY}");
        }
        else if (output!=p.composed) throw new Exception("Correction without visible head.");
    }
    // Isolate target selection with genuine simultaneous poses, regardless
    // of HUD and LT. Inject both directions, never count these as live locks.
    var tracker = new HeadTracker(new());
    var initial = tracker.Track(people,0,Ticks(ms),width/(double)height);
    if (initial.Tracked)
    {
        var next = tracker.Track(people,1,Ticks(ms+30),width/(double)height);
        if (next.Target!=initial.Target)
        {
            var prev = tracker.Track(people,-1,Ticks(ms+60),width/(double)height);
            if (prev.Target!=initial.Target) throw new Exception("Cycling did not return to the original head.");
            cycles++;
        }
    }
    if (scans%150==0) Console.WriteLine($"Scanned {scans} at {ms/1000:F1}s");
}
while (poll<polls.Length) Apply(poll++);
ff.WaitForExit();
if (ff.ExitCode!=0 || scans==0) throw new InvalidDataException("Decode failed.");
Console.WriteLine($"{id} {width}x{height}: {scans} frames, {polls.Length} polls, {active} LT, {hud} aim HUD, {locked} tracked, {corrections} corrected, {neutralChanges} with neutral RS, {cycles} multi-pose cycle checks.");
if (corrections==0 || neutralChanges==0 || cycles==0) throw new Exception("Insufficient replay evidence.");
