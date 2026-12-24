param([switch]$PrepareOnly)
$ErrorActionPreference='Stop'
$proxyArgs=if($env:GITHUB_ACTIONS -eq 'true'){@()}else{@('-x','http://127.0.0.1:10808')}
$dest=Join-Path $PSScriptRoot '..\obj\XeSS'
$rev='de0fb9c1c510661c571164e1418ceca8101dab69'
$files=@{
    'inc/xess/xess.h'='D6F09F2DFA7050C09C679FBADA2281CEF421CDB14A51AFD94EFD9AC366D71677'
    'inc/xess/xess_d3d12.h'='E740A3FC97E3E42FAF7B3CBF23D64C5484A297E70523FC44B98433D31774FB98'
    'bin/libxess.dll'='251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7'
    'LICENSE.txt'='784BE42C39A4A4D03CF85D88E15E59D75828FCA773CE45B8DBFFFBD7EAF208DF'
}
# Headers and test runtime of the AMD FSR upscaler, built into the same bridge.
$amd=Join-Path $PSScriptRoot '..\obj\FSR'
$amdFiles=@{
    'upscalers/include/ffx_upscale.h'='13091E7FE5FD9C82B1FB7C044B9F08F664D9653F599D2EA500738709236FCA4D'
    'api/include/ffx_api.h'='4D9DCF243EF5EFBF03340A02F16B51A22053243A22E8A9A0B3CE91C26982B4BF'
    'api/include/ffx_api_types.h'='53F07C113A9BA493F297656E4481B6539AED0AFC9F3CC8DA682AA477D270C46C'
    'api/include/dx12/ffx_api_dx12.h'='C9AFBC3C4C673723E9E5369A666F0FF54560543B5A93537F8FF453BF1C3BF530'
    'signedbin/amd_fidelityfx_upscaler_dx12.dll'='AAD4FCCCCB29084A655F9A4F9F613BD22C8C03FB4A0F8840148CC6543B4CCACE'
}
foreach($name in $amdFiles.Keys){
    $file=Join-Path $amd $name
    if(!(Test-Path $file)){
        New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
        curl.exe @proxyArgs -fsSL --retry 2 --max-time 180 "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/v2.4.0/Kits/FidelityFX/$name" -o "$file.part"
        if($LASTEXITCODE -ne 0 -or (Get-FileHash "$file.part").Hash -ne $amdFiles[$name]){throw "FSR 下载校验失败 $name"}
        Move-Item -LiteralPath "$file.part" -Destination $file
    }
    if((Get-FileHash $file).Hash -ne $amdFiles[$name]){throw "FSR 文件校验失败 $name"}
}
if((Get-AuthenticodeSignature "$amd/signedbin/amd_fidelityfx_upscaler_dx12.dll").Status -ne 'Valid'){throw 'AMD 数字签名验证失败'}
foreach($name in $files.Keys){
    $file=Join-Path $dest $name
    if(!(Test-Path $file)){
        New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
        curl.exe @proxyArgs -fsSL --retry 2 --max-time 180 "https://raw.githubusercontent.com/intel/xess/$rev/$name" -o "$file.part"
        if($LASTEXITCODE -ne 0 -or (Get-FileHash "$file.part").Hash -ne $files[$name]){throw "XeSS 下载校验失败 $name"}
        Move-Item -LiteralPath "$file.part" -Destination $file
    }
    if((Get-FileHash $file).Hash -ne $files[$name]){throw "XeSS 文件校验失败 $name"}
}
& "$PSScriptRoot\TestFG.ps1" -PrepareOnly
if($PrepareOnly){return}
& "$PSScriptRoot\Build.cmd"
if($LASTEXITCODE){throw "XeSS 构建或像素检查失败"}
