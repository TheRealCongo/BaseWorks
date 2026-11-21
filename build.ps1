# Builds BaseWorks and its test bench with Windows' own C# compiler (C# 5, .NET Framework 4.x): nothing to install.
#   build\BaseWorks.exe        the launcher, with Works Connector and the app icons built in
#   build\WorksConnector.exe   Works Connector, the program AI apps run to reach ClipWorks, RoadWorks, VoxWorks and LeafWorks
#                              (BaseWorks carries it inside and writes it out for AI apps; this copy is what goes in)
#   build\standins\*.exe       the stand-in apps the tests publish on their local release server (test only)
#   build\FakeApp.exe          a fake AI-enabled app for the connector tests (test only)
#   build\HubTests.exe         the automated tests (test only)
# The icons come from assets\<app>\ (<app>.ico for the programs, <app>-256.png for the window). -HubVersion sets
# BaseWorks' version (default 1.1.0). Works in Windows PowerShell 5.1 and PowerShell 7.
param([string]$HubVersion = "1.1.0")
$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$fw = Join-Path $env:SystemRoot "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fw "csc.exe"
$build = Join-Path $root "build"
$assets = Join-Path $root "assets"
New-Item -ItemType Directory -Force $build | Out-Null

if ($HubVersion -notmatch '^\d+(\.\d+){1,3}(-[0-9A-Za-z.-]+)?$') { throw "HubVersion must look like 0.1.0 or 0.1.0-beta.1" }
$numeric = ($HubVersion -split '-')[0].Split('.')
while ($numeric.Count -lt 4) { $numeric += "0" }
$assemblyVersion = $numeric -join '.'

$refs = "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll", "System.Web.Extensions.dll",
        "System.IO.Compression.dll", "System.IO.Compression.FileSystem.dll", "Microsoft.VisualBasic.dll", "System.Management.dll" |
        ForEach-Object { "/reference:" + (Join-Path $fw $_) }

function Compile([string]$target, [string]$file, [string[]]$sources, [string[]]$extra = @()) {
  $cscArgs = @("/nologo", "/optimize+", "/codepage:65001", "/target:$target", "/out:$file") + $refs + $extra + $sources
  $output = & $csc @cscArgs 2>&1
  if ($LASTEXITCODE -ne 0) { $output | ForEach-Object { Write-Host $_ }; throw "Compile failed: $file" }
  Write-Host "Built $file"
}

# A program's name and version, compiled in (Application.ProductVersion; Explorer's details; Task Manager shows the title).
function VersionFile([string]$title, [string]$description) {
  $file = Join-Path $build ("version-" + [guid]::NewGuid().ToString("N") + ".cs")
  @"
using System.Reflection;
[assembly: AssemblyTitle("$title")]
[assembly: AssemblyProduct("BaseWorks")]
[assembly: AssemblyCompany("TheRealCongo")]
[assembly: AssemblyDescription("$description")]
[assembly: AssemblyCopyright("Copyright (c) 2026 TheRealCongo")]
[assembly: AssemblyVersion("$assemblyVersion")]
[assembly: AssemblyFileVersion("$assemblyVersion")]
[assembly: AssemblyInformationalVersion("$HubVersion")]
"@ | Set-Content -Path $file -Encoding UTF8
  return $file
}

function Icon([string]$app) { return Join-Path $assets "$app\$app.ico" }

$shared = Join-Path $root "src\Shared\Works.cs"
$hubSources = @($shared) + (Get-ChildItem (Join-Path $root "src\Hub") -Filter *.cs | ForEach-Object FullName)
$apps = "baseworks", "clipworks", "roadworks", "voxworks", "leafworks", "capworks"
foreach ($app in $apps) { foreach ($f in (Icon $app), (Join-Path $assets "$app\$app-256.png")) { if (-not (Test-Path $f)) { throw "Missing $f" } } }

# Works Connector: a windows-subsystem program (winexe), so it never has a console.
$connector = Join-Path $build "WorksConnector.exe"
$versionFile = VersionFile "Works Connector" "Connects AI apps to ClipWorks, RoadWorks, VoxWorks and LeafWorks"
try { Compile "winexe" $connector @($shared, (Join-Path $root "src\Connector\Connector.cs"), $versionFile) }
finally { Remove-Item $versionFile -ErrorAction SilentlyContinue }

# BaseWorks. CHANGELOG.md and WELCOME.md go inside it (the tour the user sees the first time BaseWorks opens, and What's
# new after it updates itself), and so do Works Connector, which it writes out for AI apps, and the apps' icons.
$resources = @(("/resource:" + (Join-Path $root "CHANGELOG.md") + ",Changelog.md"), ("/resource:" + (Join-Path $root "WELCOME.md") + ",Welcome.md"),
               ("/resource:" + $connector + ",WorksConnector.exe"))
foreach ($app in $apps) { $resources += "/resource:" + (Join-Path $assets "$app\$app-256.png") + ",icon-$app.png" }
$versionFile = VersionFile "BaseWorks" "Installs, updates and opens the Works apps"
try {
  Compile "winexe" (Join-Path $build "BaseWorks.exe") ($hubSources + $versionFile) (@("/win32icon:" + (Icon "baseworks")) + $resources)
} finally {
  Remove-Item $versionFile -ErrorAction SilentlyContinue
}

# Test only from here on. The stand-in names match the Exe of each app in src\Hub\Catalog.cs.
$standins = Join-Path $build "standins"
New-Item -ItemType Directory -Force $standins | Out-Null
foreach ($app in @(@{ Id = "clipworks"; Exe = "ClipWorks.exe" }, @{ Id = "roadworks"; Exe = "RoadWorks.exe" }, @{ Id = "voxworks"; Exe = "VoxWorks.exe" },
                   @{ Id = "leafworks"; Exe = "LeafWorks.exe" }, @{ Id = "capworks"; Exe = "CapWorks.exe" })) {
  Compile "winexe" (Join-Path $standins $app.Exe) @($shared, (Join-Path $root "src\StandIn\StandIn.cs")) @("/win32icon:" + (Icon $app.Id))
}
Compile "winexe" (Join-Path $build "FakeApp.exe") @($shared, (Join-Path $root "tests\FakeApp.cs"))
$testSources = @($shared) + (Get-ChildItem (Join-Path $root "src\Hub") -Filter *.cs | Where-Object Name -ne "Program.cs" | ForEach-Object FullName) +
               @((Join-Path $root "tests\FakeGitHub.cs"), (Join-Path $root "tests\HubTests.cs"))
Compile "exe" (Join-Path $build "HubTests.exe") $testSources $resources
