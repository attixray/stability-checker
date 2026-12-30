#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$')][string]$Version = '1.0.25',

    [switch]$Offline
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$channel='win'
$rid='win-x64'
$project='src/StabilityChecker.Desktop/StabilityChecker.Desktop.csproj'
function Invoke-BuildStep([string[]]$Arguments){
    & dotnet @Arguments
    if($LASTEXITCODE -ne 0){throw "dotnet $($Arguments[0]) failed ($LASTEXITCODE)"}
}
Push-Location -LiteralPath $root
try {
    $releases=Join-Path $root 'artifacts/releases' $Version
    $stage=Join-Path $root ('artifacts/pack/'+[guid]::NewGuid().ToString('N'))
    if(Test-Path -LiteralPath $releases){throw "Release already exists at $releases. Choose a new version."}
    $publish=Join-Path $root ('artifacts/publish/'+$Version+'/'+[guid]::NewGuid().ToString('N'))
    $options=@()
    if($Offline){$options=@('--source',"$env:USERPROFILE\.nuget\packages",'-p:NuGetAudit=false')}
    Invoke-BuildStep @('tool','restore','--ignore-failed-sources')
    Invoke-BuildStep (@('restore',$project,'-r',$rid,'--locked-mode')+$options)
    $tests='tests/StabilityChecker.Checks/StabilityChecker.Checks.csproj'
    Invoke-BuildStep (@('restore',$tests,'-r',$rid)+$options)
    Invoke-BuildStep @('run','--project',$tests,'--no-restore','-c','Release','-r',$rid)
    # Build one self-contained service installer and pin its digest in both callers.
    $service='src/StabilityChecker.PowerService/StabilityChecker.PowerService.csproj'
    $serviceOut=Join-Path $root ('artifacts/service-setup/'+[guid]::NewGuid().ToString('N'))
    Invoke-BuildStep (@('restore',$service,'-r',$rid,'--locked-mode','-p:SelfContained=true')+$options)
    Invoke-BuildStep @('clean',$service,'-c','Release','-r',$rid,'-v:q')
    Invoke-BuildStep @('publish',$service,'--no-restore','-c','Release','-r',$rid,'--self-contained','true',
        ('-p:PathMap='+$root+'=/_'),'-p:DebugType=None','-p:DebugSymbols=false',('-p:Version='+$Version),'-o',$serviceOut)
    $svcDeps=Get-Content (Join-Path $serviceOut 'StabilityChecker.PowerService.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    foreach($name in $svcDeps.libraries.Keys){
        if($svcDeps.libraries[$name].type -eq 'project'){continue}
        $pair=$name.Split('/',2)
        $package=$pair[0] -replace '^runtimepack\.',''
        foreach($cache in $assets.packageFolders.Keys){
            $dir=Join-Path $cache $package.ToLowerInvariant() $pair[1]
            if(-not (Test-Path -LiteralPath $dir -PathType Container)){continue}
            Get-ChildItem -LiteralPath $dir -File -Filter '*.txt' | Where-Object Name -Match '^(LICEN[CS]E|THIRD-PARTY-NOTICES|NOTICE)\.' |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $serviceOut "$package-$($_.Name)") }
            break
        }
    }
    Copy-Item -LiteralPath (Join-Path $root 'docs/ThirdParty.md') -Destination (Join-Path $serviceOut 'ThirdParty.txt')
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $serviceOut 'StabilityChecker-LICENSE.txt')
    $helperDir=Join-Path $root ('artifacts/service-helper/'+[guid]::NewGuid().ToString('N'))
    & (Join-Path $PSScriptRoot 'Build-ServiceSetup.ps1') -Version $Version -ServiceFolder $serviceOut -OutputFolder $helperDir
    $helper=Join-Path $helperDir 'StabilityChecker.ServiceSetup.exe'
    $helperHash=(Get-FileHash -LiteralPath $helper).Hash
    # Clear incremental build results so release binaries never inherit a local PDB path.
    Invoke-BuildStep @('clean',$project,'-c','Release','-r',$rid,'-v:q')
    Invoke-BuildStep @('publish',$project,'--no-restore','-c','Release','-r',$rid,'--self-contained','true',
        ('-p:PathMap='+$root+'=/_'),'-p:DebugType=None','-p:DebugSymbols=false',('-p:Version='+$Version),('-p:ServiceInstallerSHA256='+$helperHash),'-o',$publish)
    Copy-Item -LiteralPath $helper -Destination $publish
    foreach($binary in 'StabilityChecker.dll','StabilityChecker.exe'){
        $bytes=[IO.File]::ReadAllBytes((Join-Path $publish $binary))
        if($binary -eq 'StabilityChecker.dll' -and ![Text.Encoding]::ASCII.GetString($bytes).Contains($helperHash)){
            throw 'Service installer digest missing from desktop assembly'
        }
        foreach($encoding in [Text.Encoding]::UTF8,[Text.Encoding]::Unicode){
            if($encoding.GetString($bytes).Contains($root,[StringComparison]::OrdinalIgnoreCase)){
                throw "Local project path in $binary"
            }
        }
    }
    $licenses=Join-Path $publish 'licenses'
    $assets=Get-Content 'src/StabilityChecker.Desktop/obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    $deps=Get-Content (Join-Path $publish 'StabilityChecker.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    $inventory=foreach($name in $deps.libraries.Keys){
        if($deps.libraries[$name].type -eq 'project'){continue}
        $pair=$name.Split('/',2)
        $package=$pair[0] -replace '^runtimepack\.',''
        foreach($cache in $assets.packageFolders.Keys){
            $dir=Join-Path $cache $package.ToLowerInvariant() $pair[1]
            if(-not (Test-Path -LiteralPath $dir -PathType Container)){continue}
            $docs=Get-ChildItem -LiteralPath $dir -File | Where-Object Name -Match '^(LICEN[CS]E|THIRD-PARTY-NOTICES|NOTICE)(\..*)?$'
            if($docs){
                $dst=Join-Path $licenses $package
                [void][IO.Directory]::CreateDirectory($dst)
                $docs|Copy-Item -Destination $dst
            }
            $nuspec=Get-ChildItem -LiteralPath $dir -Filter '*.nuspec' |Select-Object -First 1
            if($nuspec){
                $xml=[xml](Get-Content -Raw -LiteralPath $nuspec.FullName)
                $license=$xml.package.metadata.license.InnerText
                "$name  $license  https://www.nuget.org/packages/$package/$($pair[1])"
            }
            break
        }
    }
    $inventory | Sort-Object -Unique | Set-Content -LiteralPath (Join-Path $publish 'Components.txt') -Encoding utf8
    $private=Get-ChildItem -LiteralPath $publish -File -Recurse | Where-Object Name -Match '\.(sqlite|csv|db|log|lnk|pdb)$'
    if($private){throw "Unexpected private or debug files: $($private.Name)"}
    Invoke-BuildStep @('tool','run','vpk','--','pack','--packId','StabilityChecker','--packTitle','Stability Checker',
        '--packVersion',$Version,'--packAuthors','attixray','--packDir',$publish,'--mainExe','StabilityChecker.exe',
        '--runtime',$rid,'--icon','src/StabilityChecker.Desktop/Assets/App.ico','--channel',$channel,
        '--shortcuts','StartMenuRoot','--noPortable','--outputDir',$stage)
    # Publish only the setup and the complete update referenced by the channel feed.
    $package="StabilityChecker-$Version-full.nupkg"
    $feed=Get-Content -Raw -LiteralPath (Join-Path $stage 'releases.win.json') | ConvertFrom-Json
    if($feed.Assets.Count -ne 1 -or $feed.Assets[0].FileName -cne $package -or
       $feed.Assets[0].SHA256 -ne (Get-FileHash (Join-Path $stage $package)).Hash){
        throw 'Invalid Windows update feed'
    }
    if(Get-ChildItem -LiteralPath $stage -Filter '*.zip'){throw 'Unexpected portable package'}
    $archive=[IO.Compression.ZipFile]::OpenRead((Join-Path $stage $package))
    try {
        $entry=@($archive.Entries | Where-Object Name -eq 'StabilityChecker.ServiceSetup.exe')
        if($entry.Count -ne 1){throw 'Missing service installer in update'}
        $inputStream=$entry[0].Open()
        try {
            if((Get-FileHash -InputStream $inputStream).Hash -ne $helperHash){throw 'Service installer hash mismatch'}
        } finally {$inputStream.Dispose()}
    } finally {$archive.Dispose()}
    & (Join-Path $PSScriptRoot 'Build-Setup.ps1') -Version $Version -Stage $stage -HelperHash $helperHash
    [void][IO.Directory]::CreateDirectory($releases)
    Copy-Item -LiteralPath (Join-Path $stage 'Setup.exe') -Destination (Join-Path $releases 'StabilityChecker-win-Setup.exe')
    foreach($file in $feed.Assets[0].FileName,'releases.win.json'){
        Copy-Item -LiteralPath (Join-Path $stage $file) -Destination $releases
    }
    Write-Output "Windows release assets: $releases"
}
finally{Pop-Location}
