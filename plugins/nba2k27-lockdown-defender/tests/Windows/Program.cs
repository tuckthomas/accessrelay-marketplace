if (args is ["--defense-scan", var defenseHost, var defenseModels, var defenseClip, var defenseScans, var defenseFrom, var defenseLength, var defenseRate, var scanPresses])
{ DefenseReplay.ScanClip(defenseHost, defenseModels, defenseClip, defenseScans, defenseFrom, defenseLength, defenseRate, scanPresses); return; }

if (args is ["--defense-replay", var defenseRecording, var defenseReport, var defensePresses])
{ DefenseReplay.Decide(defenseRecording, defenseReport, defensePresses); return; }
throw new ArgumentException("Use --defense-scan or --defense-replay. See docs/lockdown-defender.md.");
