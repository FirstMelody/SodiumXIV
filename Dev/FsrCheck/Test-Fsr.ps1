param([switch]$PrepareOnly)
$ErrorActionPreference="Stop"
$proxyArgs=if($env:GITHUB_ACTIONS -eq 'true'){@()}else{@('-x','http://127.0.0.1:10808')}
$work=Join-Path $PSScriptRoot '..\obj\FsrCheck'
New-Item -Path $work -ItemType Directory -Force | Out-Null
function Get-PinnedFsrResource($file,$url,$hash) {
    if(!(Test-Path -LiteralPath $file)){
        curl.exe @proxyArgs --retry 2 --max-time 120 -fsSL $url -o "$file.part"
        if($LASTEXITCODE -ne 0 -or (Get-FileHash "$file.part").Hash -ne $hash){ throw "下载校验失败 $file" }
        Move-Item -LiteralPath "$file.part" -Destination $file
    }
    if((Get-FileHash -LiteralPath $file).Hash -ne $hash){ throw "文件校验失败 $file" }
}
$rev='b75ffba246beb16d9c8d3abdb944d2c2fb92560f'
$headers=Join-Path $env:TEMP 'fp-fg-src'
New-Item -ItemType Directory -Path $headers -Force | Out-Null
$zip=Join-Path $headers 'src.zip'
Get-PinnedFsrResource $zip "https://codeload.github.com/SirenBrink/FFXIVRender/zip/$rev" '49079AACCCD02F6CA66E9D0AF7CC73B5C816EA10DE43FF1A79B72AD67D507F18'
tar.exe -xf $zip -C $work "FFXIVRender-$rev/external/fsr"
if($LASTEXITCODE -ne 0){throw 'SDK 解包失败'}
$file='amd_fidelityfx_framegeneration_dx12.dll'
$runtime=Join-Path $work $file
Get-PinnedFsrResource $runtime "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/v2.4.0/Kits/FidelityFX/signedbin/$file" 'E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6'
if((Get-AuthenticodeSignature $runtime).Status -ne 'Valid'){throw 'AMD 数字签名验证失败'}
if($PrepareOnly){return}
& "$PSScriptRoot\build.cmd" "$work\FFXIVRender-$rev\external\fsr"
if($LASTEXITCODE -ne 0){throw '编译失败'}
& "$work\Probe.exe" | Tee-Object "$work\midpoints.log"
if($LASTEXITCODE -ne 0){throw '插值验证失败'}
& "$work\Probe.exe" --present | Tee-Object "$work\present.log"
if($LASTEXITCODE -ne 0){throw '呈现验证失败'}
