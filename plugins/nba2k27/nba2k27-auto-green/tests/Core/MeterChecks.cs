using System.Diagnostics;
using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.Packs.Nba2K27;

internal static class MeterChecks
{
    internal static void Inspect(string directory, string output, int scale = 1)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "session.json")));
        var root = document.RootElement;
        var stream = root.GetProperty("captureEvidence").GetProperty("streams").EnumerateArray().First(s => s.GetProperty("name").GetString() == "scene");
        int w = stream.GetProperty("width").GetInt32(), h = stream.GetProperty("height").GetInt32(), stride = stream.GetProperty("stride").GetInt32();
        if (scale is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(scale));
        int originalWidth = w, originalHeight = h, originalStride = stride;
        byte[] source = new byte[stride * h];
        w *= scale; h *= scale; stride = scale == 1 ? originalStride : w * 4;
        byte[] pixels = scale == 1 ? source : new byte[stride * h];
        using var file = File.OpenRead(Path.Combine(directory, stream.GetProperty("file").GetString()!));
        var detector = new NbaMeterDetector(new());
        var profile = root.GetProperty("shotProfile").Deserialize<Nba2K27ShotProfile>(NbaMeterSettings.Json)! with { Gamertag = "" };
        var settings = VisionSettings.Default with { MinimumConfidence = .65, MaximumUncertaintyMs = 12 };
        using var predictor = new NbaMeterPredictor(profile, new() { Enabled = true, GameBuild = "2.0.0.12" }, settings);
        using var continuedHold = new NbaMeterPredictor(profile, new() { Enabled = true, GameBuild = "2.0.0.12" }, settings);
        using var scheduled = new NbaMeterPredictor(profile, new() { Enabled = true, GameBuild = "2.0.0.12" }, settings);
        var arbiter = new ControllerOutputArbiter(Stopwatch.Frequency);
        arbiter.Configure(settings, scheduled.Action); arbiter.BeginSession();
        long timeline = 0, holdUntil = 0;
        bool wasVisible = false;
        using var trace = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "controller-trace.json")));
        if (root.GetProperty("stopwatchFrequency").GetInt64() != Stopwatch.Frequency) throw new InvalidDataException("Replay requires the original QPC frequency.");
        var inputs = trace.RootElement.GetProperty("samples").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "poll").ToArray();
        int inputIndex = 0;
        bool checkedEdges = false;
        var rows = new List<object>();
        int index = 0;
        foreach (var frame in root.GetProperty("frames").EnumerateArray())
        {
            var scene = frame.GetProperty("evidence").EnumerateArray().FirstOrDefault(e => e.GetProperty("name").GetString() == "scene");
            if (scene.ValueKind == JsonValueKind.Undefined) { index++; continue; }
            file.Position = scene.GetProperty("offsetBytes").GetInt64(); file.ReadExactly(source);
            if (scale != 1)
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                    Buffer.BlockCopy(source, (y / scale) * originalStride + (x / scale) * 4, pixels, y * stride + x * 4, 4);
            long start = Stopwatch.GetTimestamp(); var found = detector.Detect(pixels, w, h, stride);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(!checkedEdges && found is { Progress: > .55 and < .8, Score: > .7 } visible)
            { VerifyEdges(pixels,w,h,stride,visible); checkedEdges=true; }
            long ticks = frame.GetProperty("captureTicks").GetInt64();
            while (inputIndex + 1 < inputs.Length && inputs[inputIndex + 1].GetProperty("sampleTicks").GetInt64() <= ticks) inputIndex++;
            var input = inputs[inputIndex];
            var physical = input.GetProperty("physical").Deserialize<ControllerState>(NbaMeterSettings.Json);
            var signal = predictor.Observe(pixels, w, h, stride, index, 1, ticks,
                new(input.GetProperty("connected").GetBoolean() ? physical : null, input.GetProperty("sampleTicks").GetInt64(), 1, 0, 0, false));
            // Explicit counterfactual: keep down held to inspect the predictor after the
            // recorded player manually reversed. No controller report is written.
            var hypothetical = continuedHold.Observe(pixels,w,h,stride,index,1,ticks,
                new(found is not null ? new ControllerState { RightY=short.MinValue } : null,ticks,1,0,0,false));
            // A separate device-free replay exercises predictor + host arbiter together.
            // Hold for two seconds from each new visible meter, rather than replaying the manual upswing.
            var down = new ControllerState { RightY = short.MinValue };
            if (timeline == 0)
            {
                timeline = ticks;
                arbiter.Sample(default, default, true, true, false, ticks);
                if (!arbiter.SetArmed(true)) throw new Exception(arbiter.Status.Message);
            }
            long schedulerStep = Math.Max(1, Stopwatch.Frequency / 500);
            while (timeline + schedulerStep < ticks)
            {
                timeline += schedulerStep;
                var state = timeline <= holdUntil ? down : default;
                arbiter.Sample(state, state, true, true, false, timeline);
            }
            if (found is not null && !wasVisible && ticks > holdUntil) holdUntil = ticks + Stopwatch.Frequency * 2;
            wasVisible = found is not null;
            var physicalHold = ticks <= holdUntil ? down : default;
            timeline = ticks;
            arbiter.Sample(physicalHold, physicalHold, true, true, false, ticks);
            var outputBefore = arbiter.Status;
            var forecast = scheduled.Observe(pixels, w, h, stride, index, 1, ticks,
                new(physicalHold, ticks, outputBefore.SessionGeneration, outputBefore.ShotToken, outputBefore.ShotStartedTimestamp, true)
                { HoldStartedTimestamp = arbiter.HoldStartedTimestamp, StrokeAnchorTimestamp = arbiter.StrokeAnchorTimestamp });
            bool submitted = false;
            if (forecast.HasDecision)
                submitted = arbiter.Submit(new(outputBefore.SessionGeneration, outputBefore.ShotToken, index, ticks, ticks,
                    forecast.TimeToTargetMs ?? 0, forecast.Confidence, forecast.UncertaintyMs, forecast.Acquired && !forecast.InvalidateAttempt)
                    { WithdrawPendingForecast = forecast.WithdrawPendingForecast, ContinueCommittedAction = forecast.ContinueCommittedAction && !forecast.InvalidateAttempt }, ticks);
            rows.Add(new { index, found, ms, signal, simulatedContinuedHold = hypothetical,
                simulatedScheduledHold = new { forecast, submitted, status = arbiter.Status, rightY = arbiter.Output.RightY, receipt = arbiter.LastAction } }); index++;
        }
        File.WriteAllText(output, JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web) { IncludeFields = true, WriteIndented = true }));
        Console.WriteLine($"SUCCESS Inspected {rows.Count} {originalWidth}×{originalHeight} frames at {scale}× scale ({w}×{h}), without pose/OCR/model inputs or device output: {output}");
    }
    private static void VerifyEdges(byte[] original,int w,int h,int stride,NbaMeterDetector.Measurement meter)
    {
        int left=(int)(meter.Bounds.Left*w),top=(int)(meter.Bounds.Top*h),pw=(int)(meter.Bounds.Width*w),ph=(int)(meter.Bounds.Height*h);
        byte[] patch=new byte[pw*ph*4];
        for(int y=0;y<ph;y++)Buffer.BlockCopy(original,(top+y)*stride+left*4,patch,y*pw*4,pw*4);
        foreach(bool mirror in new[]{false,true})
        {
            var frame=new byte[stride*h];
            int x0=mirror?w-pw:0,y0=(h-ph)/2;
            Blit(frame,x0,y0,mirror);
            var found=new NbaMeterDetector(new()).Detect(frame,w,h,stride);
            if(found is null || found.Value.Progress<.35)throw new Exception($"An edge-translated/mirrored real meter was lost (mirror={mirror}, patch={pw}x{ph}, found={found}).");
            Blit(frame,mirror?0:w-pw,y0,mirror);
            var duplicate = new NbaMeterDetector(new());
            if(duplicate.Detect(frame,w,h,stride) is not null || !duplicate.Ambiguous)throw new Exception("Synthetic clutter passed an uncertain match.");
        }
        Console.WriteLine("SUCCESS Synthetic tests for viewport edges, mirrored curve and false matches.");
        void Blit(byte[] frame,int x0,int y0,bool mirror)
        {for(int y=0;y<ph;y++)for(int x=0;x<pw;x++)Buffer.BlockCopy(patch,(y*pw+(mirror?pw-x-1:x))*4,frame,(y0+y)*stride+(x0+x)*4,4);}
    }
    internal static void Resolution(string directory)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "session.json")));
        var root = document.RootElement;
        var stream = root.GetProperty("captureEvidence").GetProperty("streams").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "scene");
        int sw = stream.GetProperty("width").GetInt32(), sh = stream.GetProperty("height").GetInt32(), ss = stream.GetProperty("stride").GetInt32();
        byte[] source = new byte[ss * sh];
        using var file = File.OpenRead(Path.Combine(directory, stream.GetProperty("file").GetString()!));
        foreach (int scale in new[] { 1, 2 })
        {
            int w = sw * scale, h = sh * scale, stride = w * 4;
            byte[] pixels = new byte[stride * h];
            var detector = new NbaMeterDetector(new());
            NbaMeterDetector.Measurement? clean = null;
            for (int index = 74; index <= 90; index++)
            {
                var scene = root.GetProperty("frames")[index].GetProperty("evidence").EnumerateArray().Single(e => e.GetProperty("name").GetString() == "scene");
                file.Position = scene.GetProperty("offsetBytes").GetInt64(); file.ReadExactly(source);
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                    Buffer.BlockCopy(source, (y / scale) * ss + (x / scale) * 4, pixels, y * stride + x * 4, 4);
                clean = detector.Detect(pixels, w, h, stride);
            }
            if (clean is not { Progress: > .65 } meter) throw new Exception("The real-frame resolution fixture has no rising fill.");
            // One 720p pixel (two native rows at 1440p), representing a compression break.
            // The same small break must not turn an already 75%-filled meter into a half-filled one.
            int gap = (int)(meter.TargetY + meter.Height * .52), left = (int)(meter.Bounds.Left * w), right = (int)((meter.Bounds.Left + meter.Bounds.Width) * w);
            for (int y = gap; y < gap + scale; y++) for (int x = left; x < right; x++)
                pixels.AsSpan(y * stride + x * 4, 4).Fill(70);
            var broken = detector.Detect(pixels, w, h, stride);
            Console.WriteLine($"Real meter {w}x{h}: clean={meter.Progress:P1}, small fill gap={broken?.Progress:P1}");
            if (broken is null || broken.Value.Progress < meter.Progress - .1)
                throw new Exception($"A resolution-scaled compression gap broke fill tracking at {w}x{h}.");
            for (int y = gap; y < gap + scale * 4; y++) for (int x = left; x < right; x++)
                pixels.AsSpan(y * stride + x * 4, 4).Fill(70);
            var separated = detector.Detect(pixels, w, h, stride);
            if (separated is { Progress: > .6 })
                throw new Exception("The fill tracker bridged a genuinely detached bright region.");
        }
        Console.WriteLine("SUCCESS Real-frame 720p/1440p fill continuity across a small scaled compression gap.");
    }
    internal static void Calibration()
    {
        var parsed = NbaMeterSettings.Parse(JsonSerializer.SerializeToElement(new { confirmed = true, trigger = "largeRight", unknownRetiredKey = 20 }));
        if (!parsed.Confirmed || parsed.Trigger != "largeRight" || parsed.ShotMeterGraphic != "Curve"
            || parsed.ShotMeterSize != "Large" || parsed.ShotMeterPlacement != "To The Side"
            || parsed.Export().TryGetProperty("unknownRetiredKey", out _))
            throw new Exception("Loading a saved meter profile lost settings or retained unknown keys.");
        var p = new Nba2K27ShotProfile(Guid.NewGuid(), "Fixture", 83, 91, "Base", "Upper 1", "Upper 2", true, "Push");
        var config = new NbaMeterSettings { Trigger = "physicalStick", Enabled = true };
        var settings = VisionSettings.Default with { CaptureSourceKey = "fixture-source" };
        var current = NbaMeterSettings.Parse(JsonSerializer.SerializeToElement(new { enabled = true, confirmed = false, gameBuild = "" }));
        var described = JsonSerializer.SerializeToElement(((IVisionCaptureProfile)p).DescribeLiveAssistance(settings with { PluginAssistance = current.Export() }));
        if (described.TryGetProperty("successfulTrials", out _) || described.TryGetProperty("accepted", out _))
            throw new Exception("A live profile still requires a practice counter.");
        if (config.TuningContextKey(p, settings) != (config with { StrokeDurationMs = 56 }).TuningContextKey(p, settings with { CorrectionMs = -8 }))
            throw new Exception("Tuning history could not span correction and stroke changes.");
        if (config.Key(p, settings) == config.Key(p, settings with { CaptureSourceKey = "another-source" })
            || config.Key(p, settings) == config.Key(p with { Id = Guid.NewGuid() }, settings)
            || config.Key(p, settings) == config.Key(p with { IsOnline = !p.IsOnline }, settings)
            || config.Key(p, settings) == config.Key(p with { CameraView = "2K Low" }, settings)
            || config.Key(p, settings) == (config with { ShotMeterGraphic = "Arrow 2" }).Key(p, settings)
            || config.Key(p, settings) == config.Key(p, settings with { TempoCorrectionMs = 100 }))
            throw new Exception("A source, profile, online mode, camera, graphic or tempo change reused the same live timing key.");
        if (config.Key(p, settings) != config.Key(p with { ShotSpeed = 2, HeightInches = 77, ThreePointRating = 65, Base = "Other", MeterReleaseType = "Set Point" }, settings))
            throw new Exception("Editing unused jump shot metadata invalidated the live meter key.");
        Reject(() => (config with { ShotMeterGraphic = "Funnel" }).Validate(), "Unsupported graphic was accepted.");
        Reject(() => (config with { ShotMeterSize = "Small" }).Validate(), "Unsupported size was accepted.");
        Reject(() => (config with { ShotMeterPlacement = "Below Feet" }).Validate(), "Unsupported placement was accepted.");
        Arrow2VerticalSmokeCheck();
        HumanizationAndEasingChecks(p, settings);
        string run = Guid.NewGuid().ToString("N");
        config = config with { Results = Enumerable.Range(1, 5).Select(id => new NbaMeterCalibrationResult(id,
            config.Key(p, settings), "excellent", "none", id, run, 2560, 1440, ShotType: "rhythm")).ToArray() };
        var smooth = config with { SmoothStroke = true, AnchorFraction = .85, StrokeDurationMs = 48, UpHoldMs = 0, Trigger = "largeRight" };
        JsonElement Trajectory(NbaMeterSettings meter, double tempo) => JsonSerializer.SerializeToElement(
            ((IVisionCaptureProfile)p).DescribeLiveAssistance(settings with { PluginAssistance = meter.Export(), TempoCorrectionMs = tempo }),
            NbaMeterSettings.Json).GetProperty("stickTrajectory");
        var graph = Trajectory(smooth, 6);
        if (graph.GetProperty("durationMs").GetDouble() != 54 || graph.GetProperty("fullUpHoldMs").GetDouble() != 2
            || graph.GetProperty("anchorFraction").GetDouble() != .85 || !graph.GetProperty("automaticDown").GetBoolean()
            || !graph.GetProperty("smooth").GetBoolean() || graph.GetProperty("anchorTimeFraction").GetDouble() != smooth.Action(p, settings).AnchorTimeFraction)
            throw new Exception("The trajectory disagrees with the adjusted rhythm action.");
        if (Trajectory(config, -200).GetProperty("durationMs").GetDouble() != 8 || !Trajectory(config, 0).GetProperty("automaticDown").GetBoolean()
            || Trajectory(config with { InputMode = "button" }, 0).ValueKind != JsonValueKind.Null)
            throw new Exception("The trajectory lost its duration limit or graphed a motion the assistant does not supply.");
        var forged = ((IVisionCaptureProfile)p).ConfigureLiveAssistance(settings with { PluginAssistance = new NbaMeterSettings().Export() }, config.Export());
        if(forged.Deserialize<NbaMeterSettings>(NbaMeterSettings.Json)!.Results.Length != 0) throw new Exception("UI configuration manufactured action receipts.");
        var changed = ((IVisionCaptureProfile)p).ConfigureLiveAssistance(settings with { PluginAssistance = config.Export() },
            (config with { StrokeDurationMs = 56, Results = [] }).Export()).Deserialize<NbaMeterSettings>(NbaMeterSettings.Json)!;
        if (!changed.Results.SequenceEqual(config.Results) || changed.StrokeDurationMs != 56)
            throw new Exception("Editing live settings lost the five historical results.");
        using var predictor = ((IVisionCaptureProfile)p).CreateLivePredictor(settings with { PluginAssistance = current.Export() })!;
        byte[] frame = new byte[1280*720*4];
        if (predictor.CanArm) throw new Exception("Meter assistance was available before receiving a frame.");
        predictor.Observe(frame,1280,720,5120,1,1,200,new(null,0,1,0,0,false));
        if (!predictor.CanArm) throw new Exception("Live assistance required a build number or practice result.");
        predictor.Observe(new byte[640*360*4],640,360,2560,2,2,300,new(null,0,2,0,0,false));
        if (!predictor.CanArm) throw new Exception("A new frame size incorrectly required practice.");
        var empty = new NbaMeterDetector(new());
        for(int y=100;y<108;y++)for(int x=200;x<210;x++){int o=y*5120+x*4;frame[o+1]=220;}
        if(empty.Detect(frame,1280,720,5120) is not null) throw new Exception("A lone colored patch was mistaken for a meter.");
        // A 720p frame always has the same scale across shot resets.
        byte[] sFrame = new byte[1280 * 720 * 4];
        for (int y = 0; y < 720; y++) for (int x = 0; x < 1280; x++) { int o = y * 5120 + x * 4; sFrame[o] = 32; sFrame[o + 1] = 28; sFrame[o + 2] = 24; sFrame[o + 3] = 255; }
        double mX = 640, mY = 240, trueH = 87.4, mBow = 16.6, mEnd = -6.1;
        for (int dy = -2; dy <= 2; dy++) for (int dx = -5; dx <= 5; dx++) { int o = (int)(mY + dy) * 5120 + (int)(mX + dx) * 4; sFrame[o] = 40; sFrame[o + 1] = 220; sFrame[o + 2] = 40; }
        for (double dh = 3; dh <= trueH; dh += 1)
        {
            double t = dh / trueH, cx = mX + mBow * 4 * t * (1 - t) + mEnd * t;
            byte lum = dh >= trueH * 0.55 ? (byte)195 : (byte)120;
            for (int dx = -4; dx <= 4; dx++) { int o = (int)Math.Round(mY + dh) * 5120 + (int)Math.Round(cx + dx) * 4; sFrame[o] = lum; sFrame[o + 1] = lum; sFrame[o + 2] = lum; }
        }
        var firstShot = empty.Detect(sFrame, 1280, 720, 5120) ?? throw new Exception("Synthetic meter was not detected.");
        empty.Reset();
        var secondShot = empty.Detect(sFrame, 1280, 720, 5120) ?? throw new Exception("Repeated shot meter was not detected.");
        if (secondShot.Height != firstShot.Height || Math.Abs(firstShot.Height - trueH) > 1e-6)
            throw new Exception($"Between-shot Reset drifted meter height ({firstShot.Height:F1} -> {secondShot.Height:F1}).");
        empty.ResetSession();
        if (NbaMeterSettings.Read(VisionSettings.Default).Trigger != "largeRight"
            || NbaMeterSettings.Parse(JsonSerializer.SerializeToElement(new { confirmed = false })).Trigger != "largeRight"
            || NbaMeterSettings.Parse(JsonSerializer.SerializeToElement(new { confirmed = true })).Trigger != "largeRight"
            || NbaMeterSettings.Parse(JsonSerializer.SerializeToElement(new { confirmed = true, trigger = "smallLeft" })).Trigger != "smallLeft")
            throw new Exception("Fresh or saved rhythm trigger selected the wrong input.");
        var exposedPlugin = new Nba2K27VisionPlugin(null);
        if (exposedPlugin.ControllerActions.Count != 1
            || exposedPlugin.ControllerActions[0].Id != "auto-green-shot"
            || exposedPlugin.ControllerActions[0].Kind != PluginControllerActionKind.VisionTrigger)
            throw new Exception("Auto-Green did not expose auto-green-shot VisionTrigger action.");
        foreach (var control in ControlMap.All)
        {
            string id = JsonNamingPolicy.CamelCase.ConvertName(control.ToString());
            var binding = config with { Trigger = id };
            binding.Validate();
            var act = binding.Action(p, settings);
            if (act.ControllerActionPluginId != "nba2k27-auto-green" || act.ControllerActionId != "auto-green-shot"
                || act.TriggerControl.HasValue || act.TriggerDirection.HasValue)
                throw new Exception($"Shot control {id} should bind via Controller page action.");
        }
        var paddleSettings = config with { Trigger = "largeRight" };
        paddleSettings.Validate();
        if (paddleSettings.Action(p, settings).ControllerActionId != "auto-green-shot")
            throw new Exception("Paddle trigger did not map to auto-green-shot plugin action.");
        if (paddleSettings.Key(p, settings) == config.Key(p, settings))
            throw new Exception("Changing the shot trigger did not isolate calibration keys.");
        Reject(() => (config with { Trigger = "invalidPaddle" }).Validate(), "Unsupported trigger was accepted.");
        using var paddlePredictor = ((IVisionCaptureProfile)p).CreateLivePredictor(settings with { PluginAssistance = paddleSettings.Export() })!;
        var idleObserve = paddlePredictor.Observe(frame, 1280, 720, 5120, 1, 1, Stopwatch.GetTimestamp(),
            new(default(ControllerState), Stopwatch.GetTimestamp(), 1, 0, 0, false) { AssignedTriggerMask = (uint)ControlId.LargeRight });
        if (idleObserve.Message != "Waiting for your assigned shot control.")
            throw new Exception("Paddle predictor did not wait for the configured paddle.");
        long holdTs = Stopwatch.GetTimestamp();
        var paddleObserve = paddlePredictor.Observe(frame, 1280, 720, 5120, 2, 1, holdTs,
            new(default(ControllerState), holdTs, 1, 1, holdTs, true) { HoldStartedTimestamp = holdTs, HeldPaddles = PaddleButtons.LargeRight, AssignedTriggerMask = (uint)ControlId.LargeRight });
        if (paddleObserve.Message == "Waiting for your assigned shot control.")
            throw new Exception("Paddle predictor ignored a held LargeRight paddle when the right stick stayed centered.");
        var virtualObserve = paddlePredictor.Observe(frame, 1280, 720, 5120, 3, 1, holdTs + Stopwatch.Frequency / 100,
            new(default(ControllerState), holdTs + Stopwatch.Frequency / 100, 1, 1, holdTs, true) { HoldStartedTimestamp = holdTs, VirtualTriggerHeld = true });
        if (virtualObserve.Message == "Waiting for your assigned shot control.")
            throw new Exception("Predictor ignored a Lua-chained VirtualTriggerHeld trigger.");
        Console.WriteLine("SUCCESS Live meter assistance preserves history, Arrow 2 routing, and normalized settings.");
    }
    private static void Arrow2VerticalSmokeCheck()
    {
        var arrowSettings = new NbaMeterSettings { ShotMeterGraphic = "Arrow 2", ShotMeterSize = "Large", ShotMeterPlacement = "To The Side", Enabled = true };
        arrowSettings.Validate();
        if (NbaMeterDetectorFactory.Create(arrowSettings) is not NbaArrow2MeterDetector detector)
            throw new Exception("Arrow 2 did not route to the vertical Arrow 2 detector.");
        if (NbaMeterDetectorFactory.Create(new NbaMeterSettings { ShotMeterGraphic = "Curve" }) is not NbaMeterDetector)
            throw new Exception("Curve did not route to the curved meter detector.");

        const int w = 1280, h = 720, stride = w * 4;
        byte[] frame = new byte[stride * h];
        int cx = 640, topY = 200, meterH = 210, shaftW = 37, halfW = shaftW / 2;
        int fillTop = topY + (int)(meterH * 0.50);
        void DrawArrow2(bool greenCap, bool withTick, int missingTop = 0)
        {
            for (int i = 0; i < frame.Length; i += 4) { frame[i] = 32; frame[i + 1] = 30; frame[i + 2] = 28; frame[i + 3] = 255; }
            for (int y = topY; y < topY + meterH; y++)
            {
                bool inCap = greenCap && y >= topY + missingTop && y < topY + 60;
                for (int x = cx - halfW - 1; x <= cx + halfW + 1; x++)
                {
                    int o = y * stride + x * 4;
                    bool edge = Math.Abs(x - cx) >= halfW;
                    bool innerWhite = y >= fillTop && Math.Abs(x - cx) <= halfW - 4;
                    if (edge) { frame[o] = frame[o + 1] = frame[o + 2] = 175; }
                    else if (innerWhite) { frame[o] = frame[o + 1] = frame[o + 2] = 215; }
                    else if (inCap) { frame[o] = 50; frame[o + 1] = 215; frame[o + 2] = 60; }
                    else { frame[o] = frame[o + 1] = frame[o + 2] = 85; }
                }
            }
            if (withTick)
            {
                int ty = topY + 75;
                for (int y = ty; y <= ty + 2; y++)
                for (int x = cx - halfW - 12; x <= cx + halfW + 12; x++)
                {
                    int o = y * stride + x * 4;
                    frame[o] = frame[o + 1] = frame[o + 2] = 235;
                }
            }
        }
        detector.RestoreRails(new(147, 16));
        DrawArrow2(greenCap: true, withTick: true);
        var found = detector.Detect(frame, w, h, stride) ?? throw new Exception("Arrow 2 green-cap vertical meter was not detected.");
        ClassifiedMeterFrame.Check(new NbaArrow2MeterDetector(arrowSettings), arrowSettings, frame, w, h, found);
        if (!found.MeasuredFill || found.Bow != 0 || found.Progress is < 0.42 or > 0.56 ||
            found.Height != meterH || found.Thickness != shaftW || found.TargetY != topY)
            throw new Exception($"Arrow 2 fill measurement was unexpected: {found}");
        DrawArrow2(greenCap: true, withTick: true, missingTop: 8);
        if (detector.Detect(frame, w, h, stride) is not { } partial ||
            partial.TargetY != topY || Math.Abs(found.Progress - partial.Progress) > .001)
            throw new Exception("Losing part of the green cap moved the Arrow 2 origin.");
        double ex = found.TargetX, ey = found.TargetY + 7;
        var early = detector.ReadEndpoint(frame, w, h, stride, ref ex, ref ey, 0, found.Thickness, found.Height, false, out _);
        if (early is not (>= 101 and <= 109)) throw new Exception($"Arrow 2 mistook a tempo tick for a short finish: {early}.");
        fillTop = topY + 24;
        DrawArrow2(greenCap: true, withTick: true);
        var gap = detector.ReadEndpoint(frame, w, h, stride, ref ex, ref ey, 0, found.Thickness, found.Height, false, out _);
        if (gap is not { } g || g < 20 || g > 28)
            throw new Exception($"Arrow 2 vertical endpoint check returned an unexpected gap: {gap}.");
        fillTop = topY + (int)(meterH * 0.50);
        detector.ResetSession();
        DrawArrow2(greenCap: false, withTick: true);
        var gray = detector.Detect(frame, w, h, stride) ?? throw new Exception("Arrow 2 zero-green fallback missed the vertical meter.");
        ClassifiedMeterFrame.Check(new NbaArrow2MeterDetector(arrowSettings), arrowSettings, frame, w, h, gray);
        if (!gray.MeasuredFill || !gray.InferredCap || gray.Progress is < 0.40 or > 0.60 ||
            gray.Height != meterH || gray.Thickness != shaftW || gray.TargetY != topY ||
            NbaMeterGeometry.Arrow2(arrowSettings, 2560, 1440) != new NbaMeterRails(420, 74))
            throw new Exception($"Arrow 2 zero-green progress was unexpected: {gray}");

        // Verify GPU edge screening matches CPU on cluttered green/white distractors
        // and skips pixel reads for wall-less distractors.
        DrawArrow2(greenCap: true, withTick: true);
        for (int y = 260; y < 300; y++) for (int x = 180; x < 216; x++) { int o = y * stride + x * 4; frame[o] = 50; frame[o + 1] = 215; frame[o + 2] = 60; }
        for (int y = 260; y < 360; y++) for (int x = 960; x < 984; x++) { int o = y * stride + x * 4; frame[o] = frame[o + 1] = frame[o + 2] = 215; }
        var cpuClutter = new NbaArrow2MeterDetector(arrowSettings).Detect(frame, w, h, stride)
            ?? throw new Exception("Arrow 2 missed the meter on a cluttered frame.");
        var screened = new ClassifiedMeterFrame(frame, w, h, arrowSettings) { EvaluateEdges = true };
        var gpuClutter = new NbaArrow2MeterDetector(arrowSettings).Detect(new MeterPixels(screened, w, h), w, h, stride);
        if (gpuClutter != cpuClutter || screened.BandEdgeCalls == 0 || screened.Reads >= frame.Length / 40)
            throw new Exception($"Arrow 2 GPU edge screening diverged ({gpuClutter} vs {cpuClutter}, calls={screened.BandEdgeCalls}, reads={screened.Reads}).");
        // Verify wall-less distractors alone trigger GPU screening with zero pixel reads.
        for (int i = 0; i < frame.Length; i += 4) { frame[i] = 32; frame[i + 1] = 30; frame[i + 2] = 28; frame[i + 3] = 255; }
        for (int y = 260; y < 300; y++) for (int x = 180; x < 216; x++) { int o = y * stride + x * 4; frame[o] = 50; frame[o + 1] = 215; frame[o + 2] = 60; }
        for (int y = 260; y < 360; y++) for (int x = 960; x < 984; x++) { int o = y * stride + x * 4; frame[o] = frame[o + 1] = frame[o + 2] = 215; }
        var emptyGpu = new ClassifiedMeterFrame(frame, w, h, arrowSettings) { EvaluateEdges = true };
        if (new NbaArrow2MeterDetector(arrowSettings).Detect(new MeterPixels(emptyGpu, w, h), w, h, stride) is not null
            || emptyGpu.BandEdgeCalls < 2 || emptyGpu.Reads != 0)
            throw new Exception($"Arrow 2 distractors should be rejected on GPU without pixel reads (calls={emptyGpu.BandEdgeCalls}, reads={emptyGpu.Reads}).");
    }
    private static void HumanizationAndEasingChecks(Nba2K27ShotProfile p, VisionSettings settings)
    {
        var baseMeter = new NbaMeterSettings { Enabled = true, InputMode = "rhythm", Trigger = "largeRight" };
        string baseKey = baseMeter.Key(p, settings);
        string baseGroupKey = baseMeter.ShotGroupKey(p, settings);
        var humanized = baseMeter with
        {
            StrokeCurve = "cubicBezier",
            HumanizationEnabled = true,
            JitterDistribution = "gaussian",
            TimingJitterMs = 3.0,
            TempoJitterMs = 3.5,
            FatTailProbability = 0.08,
            AxisDriftMinPercent = 2.0,
            AxisDriftMaxPercent = 7.0,
            MicroTremorPercent = 1.2,
            ContextualDrift = 0.6,
        };
        humanized.Validate();
        var curveOnly = baseMeter with { StrokeCurve = "cubicBezier" };
        if (curveOnly.Key(p, settings) != baseKey || curveOnly.ShotGroupKey(p, settings) != baseGroupKey)
            throw new Exception("Curve-only changes without humanization must keep saved timing keys.");
        if (humanized.Key(p, settings) == baseKey || humanized.ShotGroupKey(p, settings) == baseGroupKey)
            throw new Exception("Humanized profiles must use isolated timing keys.");
        double? seeded = p.InitialCorrectionForMode(humanized, settings.WithFeedbackCorrection(baseKey, 18), humanized.Key(p, settings));
        if (seeded != 18)
            throw new Exception($"New humanized profile did not seed from clean baseline (got {seeded}).");

        var action = humanized.Action(p, settings);
        if (action.Curve != VisionStrokeCurve.CubicBezier || action.Variation is not { Enabled: true } v
            || v.Distribution != VisionJitterDistribution.Gaussian
            || v.TimingJitterMs != 3.0 || v.TempoJitterMs != 3.5
            || Math.Abs(v.AxisDriftMin - 0.02) > 1e-9 || Math.Abs(v.AxisDriftMax - 0.07) > 1e-9
            || Math.Abs(v.MicroTremor - 0.012) > 1e-9 || v.ContextualDrift != 0.6)
            throw new Exception("Action did not carry configured curve and humanization settings.");

        var described = JsonSerializer.SerializeToElement(
            ((IVisionCaptureProfile)p).DescribeLiveAssistance(settings with { PluginAssistance = humanized.Export() }),
            NbaMeterSettings.Json).GetProperty("stickTrajectory");
        if (described.GetProperty("curve").GetString() != "cubicBezier" || !described.GetProperty("smooth").GetBoolean()
            || described.GetProperty("variation").GetProperty("timingJitterMs").GetDouble() != 3.0)
            throw new Exception("DescribeLiveAssistance did not expose curve and variation metadata.");

        // Legacy smoothStroke boolean maps to smoothstep when strokeCurve is empty.
        var legacy = baseMeter with { SmoothStroke = true, StrokeCurve = "" };
        if (legacy.EffectiveStrokeCurve != VisionStrokeCurve.Smoothstep || legacy.EffectiveStrokeCurveName != "smoothstep")
            throw new Exception("Legacy smoothStroke did not map to smoothstep.");

        // Validation guards.
        Reject(() => (baseMeter with { StrokeCurve = "bounce" }).Validate(), "Invalid strokeCurve accepted.");
        Reject(() => (baseMeter with { JitterDistribution = "cauchy" }).Validate(), "Invalid jitterDistribution accepted.");
        Reject(() => (baseMeter with { TimingJitterMs = 20 }).Validate(), "Out-of-range timingJitterMs accepted.");
        Reject(() => (baseMeter with { TempoJitterMs = -1 }).Validate(), "Negative tempoJitterMs accepted.");
        Reject(() => (baseMeter with { FatTailProbability = 0.5 }).Validate(), "Out-of-range fatTailProbability accepted.");
        Reject(() => (baseMeter with { AxisDriftMinPercent = 8, AxisDriftMaxPercent = 4 }).Validate(), "Inverted axis drift bounds accepted.");
        Reject(() => (baseMeter with { MicroTremorPercent = 10 }).Validate(), "Out-of-range microTremorPercent accepted.");
        Reject(() => (baseMeter with { ContextualDrift = 1.5 }).Validate(), "Out-of-range contextualDrift accepted.");

        // ConfigureLiveAssistance preserves humanization fields when omitted by older callers.
        var merged = ((IVisionCaptureProfile)p).ConfigureLiveAssistance(
            settings with { PluginAssistance = humanized.Export() },
            JsonSerializer.SerializeToElement(new { enabled = true, strokeDurationMs = 60 }, NbaMeterSettings.Json))
            .Deserialize<NbaMeterSettings>(NbaMeterSettings.Json)!;
        if (!merged.HumanizationEnabled || merged.StrokeCurve != "cubicBezier" || merged.TimingJitterMs != 3.0)
            throw new Exception("ConfigureLiveAssistance dropped humanization settings when omitted.");

        // Auto-tuning must hold on deliberate fat-tail outliers while emitting telemetry fields.
        var session = new NbaFeedbackSession(settings with { PluginAssistance = humanized.Export() }, null, online: false, profile: p);
        var outlierReceipt = new VisionActionReceipt(1, 1, 1, 100, 150, 200, 58, 0.85, humanized.Key(p, settings), "run1")
        {
            Outcome = VisionActionOutcome.Completed,
            EligibleForFeedback = true,
            StreamTelemetry = new StreamTelemetryAssessment("stable", "ok", true, 0, null, 2),
            AppliedTimingJitterMs = 5.4,
            AppliedTempoJitterMs = 2.1,
            AppliedAxisDrift = -0.045,
            AppliedCurve = VisionStrokeCurve.CubicBezier,
            AppliedContextLoad = 0.65,
            IsJitterOutlier = true,
        };
        var decision = session.Evaluate(new FeedbackContext(outlierReceipt,
            new ShotFeedbackAnalysis.ParsedBanner("rhythm", "late", "excellent", "RHYTHM LATE", null),
            220, 4.0, null, settings with { PluginAssistance = humanized.Export() }, 0, true, true, p.Id, p.Name));
        if (decision.ProposedCorrectionMs.HasValue || !decision.Message.Contains("outlier", StringComparison.OrdinalIgnoreCase))
            throw new Exception($"Fat-tail outlier was not held from auto-tuning: {decision.Message}");
        var logged = JsonSerializer.SerializeToElement(decision.Describe(0, decision.Message), NbaMeterSettings.Json);
        if (!logged.GetProperty("isJitterOutlier").GetBoolean()
            || Math.Abs(logged.GetProperty("appliedTimingJitterMs").GetDouble() - 5.4) > 1e-6
            || Math.Abs(logged.GetProperty("appliedAxisDrift").GetDouble() - -0.045) > 1e-6
            || logged.GetProperty("appliedCurve").GetString() != "cubicBezier")
            throw new Exception("Logged shot entry missed humanization telemetry fields.");
    }
    private static void Reject(Action action,string message) { try {action();} catch(InvalidDataException){return;} throw new Exception(message); }
}
