using System.Text.Json;
using AccessRelayStudio.Core;

namespace AccessRelayStudio.Packs.Nba2K27;

internal sealed class NbaReplayPractice : IReplayPractice
{
    public static NbaReplayPractice Instance { get; } = new();
    public int RequiredConfirmations => 3;
    public int DelayMs => 8000;
    public PracticeInput Preparation { get; } = new(ControlId.A, 100);
    public bool Accepts(LuaControllerScript script) => LuaShotCalibration.IsCompatible(script);
    public RecordedInputTraining Describe(LuaControllerScript script) => LuaShotCalibration.TrainingFor(script);

    public PracticeAdjustment Adjust(LuaControllerScript script, JsonElement feedback)
    {
        string Field(string key) => feedback.TryGetProperty(key, out var value) ? value.GetString() ?? "none" : "none";
        string timing = Field("timing"), tempo = Field("tempo"), shotType = Field("shotType");
        if (shotType is not ("rhythm" or "timing")) throw new InvalidOperationException("Report the game's RHYTHM or TIMING heading.");
        if (timing == "none" && tempo == "none") throw new InvalidOperationException("Enter the feedback shown by the game.");
        if (shotType == "timing" && tempo != "none") throw new InvalidOperationException("A TIMING result has no rhythm tempo grade.");

        var before = Describe(script);
        var updated = LuaShotCalibration.ApplyFeedback(script, timing, tempo);
        var after = Describe(updated);
        var message = $"Result saved. Lua down hold changed from {before.HoldMs} to {after.HoldMs} ms. "
            + (tempo == "none" ? "No tempo grade reported. Upswing duration kept."
                : $"Lua upswing changed from {before.TempoMs} to {after.TempoMs} ms.");
        return new(updated, shotType == "rhythm" && timing == "excellent" && tempo is "none" or "excellent", message);
    }
}
