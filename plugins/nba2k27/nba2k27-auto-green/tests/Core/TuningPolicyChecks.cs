using AccessRelayStudio.Packs.Nba2K27;
using AccessRelayStudio.Core;

internal static class TuningPolicyChecks
{
    public static void Run()
    {
        var policy = new NbaTuningPolicy { Limits = true, StepMs = 3, SessionMs = 5, ProfileMs = 20 };
        var guard = new NbaTuningGuard();
        guard.Start(1, "test");
        if (guard.Limit(policy, "t", 0, 9) != 3 || guard.Limit(policy, "t", 3, 10) != 5 ||
            guard.Limit(policy, "t", 5, 10) != null || guard.Limit(policy, "t", 5, -9) != 2 ||
            guard.Limit(policy, "tempo", -19, -25) != -20) throw new Exception("Correction budgets failed.");
        guard.Start(2, "test");
        if (guard.Limit(policy, "t", 5, 9) != 8) throw new Exception("New sessions must reset their budget.");
        for (int i=0;i<19;i++)
            if (guard.Observe(i<10, i<10 ? 2 : 7, 1) != null) throw new Exception("Rollback before 20 clean shots.");
        if (guard.Observe(false,7,1) != (2,1)) throw new Exception("Missing rollback.");
        var profile=Nba2K27ShotProfile.Create();
        var cfg = new NbaMeterSettings { GameMode="theater", Baselines = new() { ["theater"] = new(4,2) }, ModeLocked = true };
        var settings = new VisionSettings { PluginAssistance = cfg.Export() };
        if (profile.InitialCorrectionForMode(cfg,settings,cfg.Key(profile,settings))!=4 ||
            cfg.Action(profile,settings).StrokeDurationMs!=cfg.StrokeDurationMs+2 ||
            (cfg with { GameMode="street-kings" }).Baseline is not null) throw new Exception("Mode calibration isolation failed.");
        try { profile.ConfigureFeedbackPreferences(settings, System.Text.Json.JsonSerializer.SerializeToElement(new { detectedMode="street-kings" })); throw new Exception("Mode lock failed."); }
        catch (InvalidOperationException) { }
        var unlocked = settings with { PluginAssistance = (cfg with {ModeLocked=false}).Export() };
        var detected=profile.ConfigureFeedbackPreferences(unlocked,System.Text.Json.JsonSerializer.SerializeToElement(new { detectedMode="street-kings" }));
        var audit=NbaMeterSettings.Parse(detected).ControlChanges.Single();
        if (audit.Source!="Automatic mode detection" || audit.Before!="theater" || audit.After!="street-kings")
            throw new Exception("Mode attribution was lost.");
        Console.WriteLine("SUCCESS correction limits, rollback, venue calibration and mode lock.");
    }
}
