# Autopilot (Moved to Standalone Add-on)

Autopilot is now its own standalone plugin: **`nba2k27-autopilot`**, which declares
`nba2k27-auto-green`, `nba2k27-lockdown-defender`, and `nba2k27-dribble-moves` as Marketplace
prerequisites (installed automatically on confirmation).

See [plugins/nba2k27-autopilot/docs/autopilot.md](../../nba2k27-autopilot/docs/autopilot.md) for the
current architecture, Street Kings no-jersey/no-arrow defense design, and implementation checklist.

The prototype files inside `nba2k27-auto-green` (`src/NbaGameHud.cs` and `src/NbaMidRangeGoal.cs`)
remain here only as the original replay prototype until `nba2k27-autopilot` receives live hands-free
host support.
