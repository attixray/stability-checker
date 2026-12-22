#requires -Version 7.0
# Run as the Windows user who will use the controls, after publishing the service.
[CmdletBinding()]
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\artifacts\service\1.0.18'),
    [string]$AccountSid,
    [string]$ExpectedDigest
)
$ErrorActionPreference = 'Stop'
$name = 'StabilityCheckerPower'
$destination = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'StabilityChecker.PowerService'
$files = @(
    'StabilityChecker.PowerService.exe', 'StabilityChecker.PowerService.dll',
    'StabilityChecker.PowerService.runtimeconfig.json', 'StabilityChecker.PowerService.deps.json',
    'System.ServiceProcess.ServiceController.dll', 'System.Diagnostics.EventLog.dll',
    'System.Diagnostics.EventLog.Messages.dll', 'PawnIO.Modules.LICENSE'
)
function Get-ServiceFileDigest([string]$Directory) {
    $values = foreach ($file in $files) {
        (Get-FileHash -LiteralPath (Join-Path $Directory $file) -Algorithm SHA256).Hash
    }
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes(($values -join ''))))
}
$Source = (Resolve-Path -LiteralPath $Source).Path
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$admin = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (!$ExpectedDigest) {
    $AccountSid = $identity.User.Value
    $ExpectedDigest = Get-ServiceFileDigest $Source
}
if (!$admin) {
    $params = '-NoProfile -File "{0}" -Source "{1}" -AccountSid {2} -ExpectedDigest {3}' -f $PSCommandPath, $Source, $AccountSid, $ExpectedDigest
    $install = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -ArgumentList $params -Verb RunAs -WindowStyle Hidden -PassThru -Wait
    if ($install.ExitCode -ne 0) { throw "Service installation failed (exit $($install.ExitCode))." }
    Get-Service -Name $name
    return
}
$sid = [Security.Principal.SecurityIdentifier]::new($AccountSid)
if (!$sid.IsAccountSid() -or !$sid.Equals($identity.User)) { throw 'Elevate with the same Windows account.' }
if ((Get-Service -Name PawnIO).Status -ne 'Running') { throw 'Start PawnIO before installation.' }
if ((Test-Path -LiteralPath $destination) -or (Get-Service -Name $name -ErrorAction SilentlyContinue) -or
    (Test-Path -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\StabilityCheckerPower')) {
    throw 'Existing service or installation folder. No files replaced.'
}
if ($ExpectedDigest -ne (Get-ServiceFileDigest $Source)) { throw 'Publish output changed.' }
try {
    $folder = New-Item -ItemType Directory -Path $destination
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($principal in 'S-1-5-18','S-1-5-32-544') {
        $id = [Security.Principal.SecurityIdentifier]::new($principal)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($id, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    }
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    Set-Acl -LiteralPath $folder.FullName -AclObject $acl
    foreach ($file in $files) {
        $sourceFile = Join-Path $Source $file
        if ((Get-Item -LiteralPath $sourceFile).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link' }
        [IO.File]::WriteAllBytes((Join-Path $destination $file), [IO.File]::ReadAllBytes($sourceFile))
    }
    if ($ExpectedDigest -ne (Get-ServiceFileDigest $destination)) { throw 'Copy verification failed.' }
    $binary = Join-Path $destination 'StabilityChecker.PowerService.exe'
    $command = '"{0}" {1}' -f $binary, $sid.Value
    New-Service -Name $name -BinaryPathName $command -DisplayName 'Stability Checker Power' -DependsOn 'PawnIO' -StartupType Manual -Description 'Handles local CPU package limits for the installing account. Applies a saved profile at startup only if enabled.' | Out-Null
    & "$env:SystemRoot\System32\sc.exe" privs $name SeChangeNotifyPrivilege
    if ($LASTEXITCODE) { throw 'Could not restrict service privileges.' }
    Start-Service -Name $name
    Set-Service -Name $name -StartupType Automatic
    Get-Service -Name $name
}
catch {
    Write-Error $_.Exception.Message -ErrorAction Continue
    throw
}
