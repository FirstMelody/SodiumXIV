# Local Dev installation only. No proprietary binaries enter the plugin package.
param(
    [Parameter(Mandatory)][string]$Game,
    [string]$Library = "$PSScriptRoot\..\..\SodiumNR\out\SodiumNR.dll",
    [string]$Profile = "$env:APPDATA\XIVLauncherCN\pluginConfigs\SodiumXIV\SodiumNR",
    [switch]$Rollback
)
$ErrorActionPreference='Stop'
$legacy=Join-Path $Game 'renodx-dlss5.addon64'
$saved="$legacy.sodium-disabled"
$marker=Join-Path $Profile 'standalone.enabled'
if(!(Test-Path -LiteralPath (Join-Path $Game 'ffxiv_dx11.exe'))){throw 'Game directory not found'}
if($Rollback){
    if([IO.File]::Exists($saved)){[IO.File]::Move($saved,$legacy)}
    if([IO.File]::Exists($marker)){[IO.File]::Delete($marker)}
    Write-Output 'Standalone disabled. Restart FFXIV.'
    return
}
if([IO.File]::Exists($legacy) -and [IO.File]::Exists($saved)){throw 'Existing addon backup would be overwritten'}
[IO.Directory]::CreateDirectory($Profile) | Out-Null
foreach($source in $Library,(Join-Path $Game 'nvngx_dlssnr.dll')){
    $hash=(Get-FileHash -LiteralPath $source).Hash
    $target=Join-Path $Profile ([IO.Path]::GetFileName($source))
    if([IO.File]::Exists($target) -and (Get-FileHash -LiteralPath $target).Hash -eq $hash){continue}
    $temp="$target.$([guid]::NewGuid()).tmp"
    try {
        [IO.File]::Copy($source,$temp)
        if((Get-FileHash -LiteralPath $temp).Hash -ne $hash){throw 'Copy verification failed'}
        if([IO.File]::Exists($target)){[IO.File]::Replace($temp,$target,"$target.$([guid]::NewGuid()).bak")}
        else{[IO.File]::Move($temp,$target)}
    } finally {if([IO.File]::Exists($temp)){[IO.File]::Delete($temp)}}
}
$ini=Join-Path $Profile 'SodiumNR.ini'
if(![IO.File]::Exists($ini)){
    [IO.File]::WriteAllLines($ini,[string[]]@('[SodiumNR]','ConfigVersion=7','DX11Source=native',
        'NeuralUplift=0','NRHookPoint=1','NRFollowInputRes=1','NRResolutionScale=1',
        'NRRenderPasses=1','NRUpscaledPasses=0','NRPresentPasses=0','NRPasses=1',
        'NRCostMeter=1','NRRuntimePath=nvngx_dlssnr.dll'),[Text.Encoding]::ASCII)
}
# Optional local calibration for the three independent direction controls.
# Never package the addon or its coefficients with the plugin.
$sourceAddon=if([IO.File]::Exists($legacy)){$legacy}else{$saved}
if([IO.File]::Exists($sourceAddon) -and (Get-FileHash -LiteralPath $sourceAddon).Hash -eq '79871879324053D49931A9F8C1865FCB83E8146DF4A56B146D7A8A14CC7E70FE'){
    $data=[IO.File]::ReadAllBytes($sourceAddon)
    $coeff=[byte[]]::new(384)
    for($i=0;$i -lt 32;$i++){[Array]::Copy($data,5131108+32*$i,$coeff,12*$i,12)}
    [IO.File]::WriteAllBytes((Join-Path $Profile 'directions.bin'),$coeff)
}
if([IO.File]::Exists($legacy)){[IO.File]::Move($legacy,$saved)}
try {[IO.File]::WriteAllText($marker,'1')}
catch {
    if([IO.File]::Exists($saved)){[IO.File]::Move($saved,$legacy)}
    throw
}
Write-Output "Standalone staged in $Profile. Restart FFXIV if the old addon is loaded."
