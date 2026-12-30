# Package the same service installer for the setup wizard and Velopack.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$ServiceFolder,
    [Parameter(Mandatory)][string]$OutputFolder
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$source=Join-Path $root 'src\StabilityChecker.Setup'
$desktop=Join-Path $root 'src\StabilityChecker.Desktop'
$helper=Join-Path $OutputFolder 'StabilityChecker.ServiceSetup.exe'
$archive=Join-Path $OutputFolder 'Service.zip'
$constants=Join-Path $OutputFolder 'ServiceBuild.cs'
$assemblyVersion=($Version -split '-')[0]+'.0'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid version' }
foreach ($item in Get-ChildItem -LiteralPath $ServiceFolder) {
    if ($item.PSIsContainer -or $item.Name -notmatch '\.(dll|exe|json|LICENSE|txt)$') { throw "Unexpected service file $($item.Name)" }
}
[void][IO.Directory]::CreateDirectory($OutputFolder)
[IO.Compression.ZipFile]::CreateFromDirectory($ServiceFolder,$archive)
$serviceHash=(Get-FileHash -LiteralPath $archive).Hash
@"
[assembly:System.Reflection.AssemblyProduct("Stability Checker Services")]
[assembly:System.Reflection.AssemblyTitle("Stability Checker Service Setup")]
[assembly:System.Reflection.AssemblyFileVersion("$assemblyVersion")]
static class Build {
    internal const string FileVersion = "$assemblyVersion";
    internal const string ServiceHash = "$serviceHash";
}
"@ | Set-Content -LiteralPath $constants -Encoding utf8
$argsCsc=@('/nologo','/target:winexe','/platform:x64','/optimize+','/warnaserror+',
    "/win32icon:$desktop\Assets\App.ico","/win32manifest:$desktop\app.manifest","/out:$helper",
    "/resource:$archive,Service.zip",'/r:System.ServiceProcess.dll','/r:System.IO.Compression.dll','/r:System.Xaml.dll',
    "/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\WindowsBase.dll",
    $constants,"$desktop\CpuRange.cs","$source\ServiceOptions.cs","$source\ServiceInstaller.cs","$source\ServiceSetup.cs")
& (Join-Path $framework 'csc.exe') @argsCsc
if($LASTEXITCODE){throw 'Service installer compilation failed'}
$check=Start-Process -FilePath $helper -ArgumentList '--verify-package' -Wait -WindowStyle Hidden -PassThru
if($check.ExitCode){throw "Service installer verification failed ($($check.ExitCode))"}
