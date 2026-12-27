[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Trace,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$BaselinePlanner
)
$ErrorActionPreference = 'Stop'
# The pre-creation planner uses the same decision fields and shared defensive policy.
# Isolate its court geometry, scoring and planner types from the candidate assembly.
$source = Get-Content -Raw -LiteralPath $BaselinePlanner
$first = $source.IndexOf('internal sealed class NbaAttack', [StringComparison]::Ordinal)
if ($first -lt 0) { throw 'Expected the pre-creation NbaShootingGoals.cs file.' }
$folder = Join-Path $PSScriptRoot 'obj/compare'
[void][IO.Directory]::CreateDirectory($folder)
$file = Join-Path $folder 'Baseline.cs'
$header = "using AccessRelayStudio.Core;`nusing AccessRelayStudio.Packs.Nba2K27;`nnamespace Baseline;`n"
[IO.File]::WriteAllText($file, $header + $source.Substring($first))
$project = Join-Path $PSScriptRoot 'AutopilotChecks.csproj'
dotnet build $project -m:1 "-p:BaselineSource=$file"
if ($LASTEXITCODE) { throw 'Replay build failed.' }
dotnet (Join-Path $PSScriptRoot 'bin/Debug/net10.0/Nba2k27Autopilot.Verification.dll') --trace $Trace $Output
if ($LASTEXITCODE) { throw 'Planner comparison failed.' }
