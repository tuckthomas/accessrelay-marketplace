[CmdletBinding()]
param(
    [string]$InstallDirectory = (Join-Path $PSScriptRoot '../artifacts/CaptureAssets'),
    [string]$CacheDirectory = (Join-Path $PSScriptRoot '../artifacts/AutoCaptureModels')
)
$ErrorActionPreference = 'Stop'
# A PowerShell 7 parent can pass its module path to Windows PowerShell during MSBuild.
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$cacheRoot = [IO.Path]::GetFullPath($CacheDirectory)
$modelRoot = Join-Path ([IO.Path]::GetFullPath($InstallDirectory)) 'CaptureModels/nba2k27-automatic-v1'
New-Item -ItemType Directory -Force -Path $cacheRoot,$modelRoot | Out-Null
$assets = @(
    @{ Name='text-det.onnx'; Url='https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv4/det/en_PP-OCRv3_det_mobile.onnx'; Hash='ea07c15d38ac40cd69da3c493444ec75b44ff23840553ff8ba102c1219ed39c2' },
    @{ Name='text-rec.onnx'; Url='https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv4/rec/en_PP-OCRv4_rec_mobile.onnx'; Hash='e8770c967605983d1570cdf5352041dfb68fa0c21664f49f47b155abd3e0e318' },
    @{ Name='hand.onnx'; Url='https://raw.githubusercontent.com/PINTO0309/hand-gesture-recognition-using-onnx/main/model/hand_landmark/hand_landmark_sparse_Nx3x224x224.onnx'; Hash='9fcea307b52350eec3366cd6ad4eb11f89cff58f2a482a60ec8704d0e012e63a' }
)
foreach ($asset in $assets) {
    $file = Join-Path $cacheRoot $asset.Name
    if (-not (Test-Path -LiteralPath $file)) {
        $download = $file + '.' + [guid]::NewGuid().ToString('N') + '.download'
        Invoke-WebRequest -Uri $asset.Url -OutFile $download
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $asset.Hash) { throw "Capture download hash mismatch: $($asset.Name)" }
        Move-Item -LiteralPath $download -Destination $file -Force
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $asset.Hash) { throw "Capture asset hash mismatch: $($asset.Name)" }
}
# This standalone test fixture uses the same pinned pose bytes as every game.
$pose = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../shared/vision/pose.json') -Raw | ConvertFrom-Json
if ($pose.sha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid pose pin.' }
$poseFile = Join-Path $PSScriptRoot "../packages/.shared/vision/$($pose.sha256)/pose.onnx"
if ((Get-FileHash -LiteralPath $poseFile).Hash -ne $pose.sha256) { throw 'Pose model hash mismatch.' }
Copy-Item -LiteralPath $poseFile -Destination (Join-Path $modelRoot 'pose.onnx') -Force
foreach ($name in @('hand.onnx','text-det.onnx','text-rec.onnx')) { Copy-Item -LiteralPath (Join-Path $cacheRoot $name) -Destination (Join-Path $modelRoot $name) -Force }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../plugins/nba2k27/nba2k27-auto-green/notices/capture-models.md') -Destination (Join-Path $modelRoot 'NOTICE.md') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../plugins/nba2k27/nba2k27-auto-green/notices/capture-models-APACHE-2.0.txt') -Destination (Join-Path $modelRoot 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../plugins/nba2k27/nba2k27-auto-green/notices/capture-models-NOTICE.txt') -Destination (Join-Path $modelRoot 'THIRD-PARTY-NOTICES.txt') -Force
$manifest = @{
    schemaVersion = 1
    modelSet = 'nba2k27-automatic-v1'
    license = 'Apache-2.0'
    files = @(
        @{ name = 'pose.onnx'; source = $pose.source; archiveEntry = $pose.archiveEntry; sha256 = $pose.sha256 }
        foreach ($asset in $assets) {
            @{ name = $asset.Name; source = $asset.Url; sha256 = $asset.Hash }
        }
    )
}
[IO.File]::WriteAllText((Join-Path $modelRoot 'models.json'), ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
Write-Output "SUCCESS: verified pose/OCR assets installed in $modelRoot"
