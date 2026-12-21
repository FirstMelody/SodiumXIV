param([switch]$HeadersOnly)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..\obj'
New-Item -ItemType Directory -Force $root | Out-Null
$proxyArgs=if($env:GITHUB_ACTIONS -eq 'true'){@()}else{@('-x','http://127.0.0.1:10808')}
$ngx=New-Item -ItemType Directory -Force (Join-Path $root 'ngx-headers')
$headers=@{
    'nvsdk_ngx_defs.h'='EA23F33497CD274860D1C25A97644FCE807DCB0037C594547203343103FAD03E'
    'nvsdk_ngx_loader.h'='ABDF5F66A692620538357D29FDF78E3E2A677EE8140B7A638962ECB766585E75'
}
foreach($name in $headers.Keys){
    $path=Join-Path $ngx $name
    if(!(Test-Path $path)){
        curl.exe @proxyArgs -fsSL --retry 3 "https://raw.githubusercontent.com/NVIDIA/DLSS/9981c6350dc58c0ce21f024fd65e31e851c31689/include/$name" -o "$path.part"
        if($LASTEXITCODE -or (Get-FileHash "$path.part").Hash -ne $headers[$name]){throw "NGX header download failed: $name"}
        Move-Item "$path.part" $path
    }
    if((Get-FileHash $path).Hash -ne $headers[$name]){throw "NGX checksum mismatch: $name"}
}
$zip = Join-Path $root 'sl214.zip'
if (!(Test-Path $zip)) {
    curl.exe @proxyArgs -fSL --retry 2 https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.16/streamline-sdk-v2.14.16.zip -o "$zip.part"
    if ($LASTEXITCODE) { throw 'SDK download failed' }
    Move-Item "$zip.part" $zip
}
if ((Get-FileHash $zip).Hash -ne '32041E51DB0CAB709A271B72A352281B690C2ABBD669A827809401A5DD23956B') { throw 'SDK checksum mismatch' }
$dir = New-Item -ItemType Directory -Force (Join-Path $root 'sl-probe')
if($HeadersOnly){
    tar.exe -xf $zip -C $dir include
    if($LASTEXITCODE){throw 'SDK header extraction failed'}
    return
}
tar.exe -xf $zip -C $dir include bin/x64
if ($LASTEXITCODE) { throw 'SDK unpack failed' }
$runtime = New-Item -ItemType Directory -Force (Join-Path $root 'official-probe')
foreach ($dll in 'sl.interposer','sl.common','sl.pcl','sl.reflex','sl.dlss_g','nvngx_dlssg') {
    Copy-Item "$dir\bin\x64\$dll.dll" $runtime -Force
}
Push-Location $runtime
try {
    cmd.exe /d /c "call ""$PSScriptRoot\..\NativeToolchain.cmd"" && cl /nologo /EHsc /std:c++20 /MT /O2 /DNOMINMAX /I..\sl-probe\include ""$PSScriptRoot\Probe.cpp"" dxgi.lib d3d12.lib user32.lib"
    if ($LASTEXITCODE) { throw 'Build failed' }
    .\Probe.exe
    if ($LASTEXITCODE) { throw 'Probe failed' }
    .\Probe.exe --host
    if ($LASTEXITCODE) { throw 'Host test failed' }
    if(Test-Path -LiteralPath (Join-Path $root 'FsrCheck\SodiumStreamlineHost.dll')){
        .\Probe.exe --resident
        if ($LASTEXITCODE) { throw 'Resident host admission test failed' }
    }
} finally { Pop-Location }
