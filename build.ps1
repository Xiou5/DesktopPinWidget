$ErrorActionPreference = "Stop"

$ProjectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$OutDir = Join-Path $ProjectRoot "bin"
if (!(Test-Path $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir | Out-Null
}

$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$WpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$OutExe = Join-Path $OutDir "DesktopPinWidget.exe"
$IconPath = Join-Path $ProjectRoot "assets\app.ico"
$ManifestPath = Join-Path $ProjectRoot "assets\app.manifest"

$SourceFiles = Get-ChildItem -Path (Join-Path $ProjectRoot "src") -Recurse -Filter "*.cs" | Select-Object -ExpandProperty FullName

$ArgsList = @(
    "/nologo",
    "/warn:4",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/win32icon:$IconPath",
    "/win32manifest:$ManifestPath",
    "/out:$OutExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Runtime.Serialization.dll",
    "/r:System.Xaml.dll",
    "/r:$WpfDir\PresentationCore.dll",
    "/r:$WpfDir\PresentationFramework.dll",
    "/r:$WpfDir\WindowsBase.dll"
) + $SourceFiles

Write-Host "Building DesktopPinWidget.exe..." -ForegroundColor Cyan
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $OutExe" -ForegroundColor Green
