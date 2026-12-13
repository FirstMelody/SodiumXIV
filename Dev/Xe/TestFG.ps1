param([switch]$PrepareOnly)
$ErrorActionPreference='Stop'
$proxyArgs=if($env:GITHUB_ACTIONS -eq 'true'){@()}else{@('-x','http://127.0.0.1:10808')}
$dest=Join-Path $PSScriptRoot '..\obj\XeSS'
$rev='de0fb9c1c510661c571164e1418ceca8101dab69'
$files=@{
    'bin/libxess_fg.dll'='EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27'
    'bin/libxell.dll'='D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7'
    'inc/xell/xell.h'='D6D713A708B546A7189277923F28C9B7F746EB033F1EBC80BA76C9F57A93B398'
    'inc/xell/xell_d3d12.h'='D948779F3CD9F0E31652377346017B9FEFFEA5D1A64346149C048B218E2BD84B'
    'inc/xess_fg/xefg_swapchain.h'='39F20FC1EEF0B5D3FD41E25A2C5C04734D1A2CBDCF3F3DA1C86CEFEF181CE976'
    'inc/xess_fg/xefg_swapchain_d3d12.h'='1AA9A1C31214AAEFB2C4CA4FD3BCE29A166C8384148466D69F679EA554CF2DBC'
}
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

if($PrepareOnly){return}
Push-Location $dest
try {
    foreach($file in 'bin/libxess_fg.dll','bin/libxell.dll'){
        $sig=Get-AuthenticodeSignature $file
        if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=Intel Corporation,'){throw 'Intel signature failed'}
    }
    & cmd.exe /d /c 'call "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul && cl /nologo /EHsc /std:c++20 /Iinc ../../Xe/ProbeFG.cpp d3d12.lib dxgi.lib user32.lib && ProbeFG.exe'
    if($LASTEXITCODE){throw "XeFG probe failed $LASTEXITCODE"}
} finally {Pop-Location}
