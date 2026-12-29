using AccessRelay.GtaVi;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AccessRelay.GtaViLegwork;
using AccessRelayStudio.Core;
using AccessRelayStudio.Vision;

// Decode reviewed gameplay with the same pose model, native resolution, and
// movement region as Studio. All controller samples stay in memory.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 2) throw new ArgumentException("Supply the Studio recording folder and capture-models folder.");
using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(args[0], "recording.json")));
if (meta.RootElement.GetProperty("id").GetString() != "game-20261227-213545-4d05cd")
    throw new ArgumentException("The expected observations belong to the December 27 doorway clip.");
const int width = 2560, height = 1440, rate = 15;
var plugin = new GtaViLegworkPlugin();
var region = plugin.MovementRegion!.Value;
var settings = plugin.EnablePlayerAssistance(new())!.Value;
var arbiter = new ControllerOutputArbiter(Stopwatch.Frequency);
arbiter.Movement.Configure(new(plugin.Id, ControlId.LeftTrigger, plugin, settings, args[1]));
using var engine = new VisionAnalysisModels(plugin.MovementModels, VisionExecutionProvider.Cpu, args[1], poseOnly:true);
using var ff = Process.Start(new ProcessStartInfo("ffmpeg") {
    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
    ArgumentList = { "-loglevel","error","-ss","260","-i",Path.Combine(args[0],"game.mp4"),"-t","9",
        "-vf",$"fps={rate}","-an","-pix_fmt","bgra","-f","rawvideo","pipe:1" }
})!;
var data = new byte[width * height * 4];
var image = new byte[VisionPoseWorker.Size * VisionPoseWorker.Size * 4];
var history = new List<int>();
var controls = File.ReadLines(Path.Combine(args[0], "controller.csv")).Skip(1)
    .Select(row => row.Split(',')).Where(c => double.Parse(c[0]) is >= 259000 and <= 263000)
    .Select(c => (Time: double.Parse(c[0])/1000, Input: new ControllerState(ushort.Parse(c[5]),
        byte.Parse(c[6]),byte.Parse(c[7]),short.Parse(c[8]),short.Parse(c[9]),short.Parse(c[10]),short.Parse(c[11]))))
    .ToArray();
int cursor = 0;
var poll = default(ControllerState);
arbiter.Sample(poll, poll, true, true, false, 0);
int locks = 0, valid = 0, samples = 0, responses = 0;
while (ff.StandardOutput.BaseStream.ReadAtLeast(data, data.Length, false) == data.Length)
{
    double time = samples++ / (double)rate;
    long ticks = (long)((time + 1) * Stopwatch.Frequency);
    int? count = new AimHud(data, width, height, width * 4).ReadMagazine();
    if (count.HasValue)
    {
        valid++;
        if (history.Count == 0 || history[^1] != count) history.Add(count.Value);
    }
    // The recorded shots after 264s are manual and outside the LT hold.
    // Evaluate the ammunition reader independently of pose and input here.
    if (time > 2.5) continue;
    while (cursor < controls.Length && controls[cursor].Time <= 260 + time)
        poll = controls[cursor++].Input;
    var sent = arbiter.Sample(poll,poll,true,true,false,ticks);
    if (arbiter.Movement.Active is not { } hold)
    {
        if (sent != poll) throw new Exception("Output after LT release.");
        continue;
    }
    using var frame = new CapturedVisionFrame(data,width,height,ticks,samples,1,()=>{});
    var (w,h) = VisionPoseWorker.Prepare(frame,region,image);
    var poses = VisionPoseWorker.Analyze(engine,image,w,h,region,CancellationToken.None);
    hold.Observe(new(new(0,0,ticks,poses,0,engine.ExecutionProvider),region,width,height),data,width*4);
    var decision = hold.Latest!.Decision;
    sent = arbiter.Sample(poll,poll,true,true,false,ticks);
    if (sent.RightTrigger != 0 || decision.RightTriggerPulse != 0) throw new Exception("Fired off the leg.");
    if (!decision.Tracked) continue;
    if (decision.Target is not { X: > .46 and < .55, Y: > .50 and < .66 })
        throw new Exception($"Wrong target at {260+time:F2}s: {decision.Target}");
    locks++;
    if (sent.RightY < 0) responses++;
}
ff.WaitForExit();
Console.WriteLine($"{samples} frames, {valid} HUD reads, magazine {string.Join(",",history)}, {locks} leg locks, {responses} downward corrections.");
if (ff.ExitCode != 0 || samples != 135 || valid < 120 || !history.SequenceEqual([15,14,13,12,11,10,9,8]) ||
    locks == 0 || responses != locks) throw new Exception("Doorway replay failed.");
