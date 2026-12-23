# Windows ships the .NET Framework compiler used for the small setup wizard.
# The installed app and the optional service both carry their own .NET runtime.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$ServiceFolder
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$source=Join-Path $root 'src\StabilityChecker.Setup'
$desktop=Join-Path $Stage 'StabilityChecker-win-Setup.exe'
$wrapper=Join-Path $Stage 'Setup.exe'
$archive=Join-Path $Stage 'Service.zip'
$constants=Join-Path $Stage 'Build.cs'
$icon=Join-Path $root 'src\StabilityChecker.Desktop\Assets\App.ico'
$manifest=Join-Path $root 'src\StabilityChecker.Desktop\app.manifest'
$assemblyVersion=($Version -split '-')[0]+'.0'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid version' }
$driver=Get-Content -Raw -LiteralPath (Join-Path $root 'src\StabilityChecker.Desktop\Advanced.cs')
if ($driver -cnotmatch 'DriverUrl = "(https://github\.com/namazso/PawnIO\.Setup/releases/download/[\d.]+/PawnIO_setup\.exe)"') { throw 'Invalid driver URL' }
$url=$Matches[1]
if ($driver -cnotmatch 'DriverHash = "([0-9A-F]{64})"') { throw 'Missing driver digest' }
$driverHash=$Matches[1]
$desktopHash=(Get-FileHash -LiteralPath $desktop).Hash
foreach ($item in Get-ChildItem -LiteralPath $ServiceFolder) {
    if ($item.PSIsContainer -or $item.Name -notmatch '\.(dll|exe|json|LICENSE|txt)$') { throw "Unexpected service file $($item.Name)" }
}
[IO.Compression.ZipFile]::CreateFromDirectory($ServiceFolder,$archive)
$serviceHash=(Get-FileHash -LiteralPath $archive).Hash
@"
[assembly:System.Reflection.AssemblyProduct("Stability Checker Setup")]
[assembly:System.Reflection.AssemblyFileVersion("$assemblyVersion")]
[assembly:System.Reflection.AssemblyInformationalVersion("$Version")]
static class Build {
    internal const string Version = "$Version";
    internal const string FileVersion = "$assemblyVersion";
    internal const string DesktopHash = "$desktopHash";
    internal const string ServiceHash = "$serviceHash";
    internal const string DriverHash = "$driverHash";
    internal const string DriverUrl = "$url";
}
"@ | Set-Content -LiteralPath $constants -Encoding utf8
$argsCsc=@('/nologo','/target:winexe','/platform:x64','/optimize+','/warnaserror+',
    "/win32icon:$icon","/win32manifest:$manifest","/out:$wrapper",
    "/resource:$desktop,Desktop.exe","/resource:$archive,Service.zip","/resource:$source\Setup.xaml,Setup.xaml",
    '/r:System.ServiceProcess.dll','/r:System.IO.Compression.dll',
    "/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll",
    "/r:$framework\WPF\WindowsBase.dll",'/r:System.Xaml.dll',
    $constants,"$root\src\StabilityChecker.Desktop\CpuRange.cs","$source\Setup.cs","$source\ServiceSetup.cs")
& (Join-Path $framework 'csc.exe') @argsCsc
if($LASTEXITCODE){throw 'Setup wizard compilation failed'}
$check=Start-Process -FilePath $wrapper -ArgumentList '--verify-package' -Wait -WindowStyle Hidden -PassThru
if($check.ExitCode){throw "Setup verification failed ($($check.ExitCode))"}
