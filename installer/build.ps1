# Builds the Claudive installer: publishes a self-contained app (no .NET needed on the
# target PC), stages the speech models, then compiles Claudive.iss with Inno Setup 6.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path $here -Parent
$stage = Join-Path $here 'stage'

[xml]$proj = Get-Content (Join-Path $root 'src\Claudive.App\Claudive.App.csproj')
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
dotnet publish (Join-Path $root 'src\Claudive.App') -c Release -r win-x64 --self-contained true -o (Join-Path $stage 'app') -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Get-ChildItem (Join-Path $stage 'app') -Filter *.pdb | Remove-Item

if (-not (Test-Path (Join-Path $root 'models\tinyasr\en-es-it-pt.tzf.gz'))) { throw "No TinyASR models in $root\models\tinyasr (see README, Voice)" }
foreach ($model in Get-ChildItem (Join-Path $root 'models') -Directory) {
    $dest = Join-Path $stage "models\$($model.Name)"
    New-Item -ItemType Directory -Force $dest | Out-Null
    Get-ChildItem $model.FullName -File | Copy-Item -Destination $dest   # leaves out test_wavs
}

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed (ISCC.exe not found).' }
& $iscc "/DAppVersion=$version" (Join-Path $here 'Claudive.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }
Get-ChildItem (Join-Path $here 'output') | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
