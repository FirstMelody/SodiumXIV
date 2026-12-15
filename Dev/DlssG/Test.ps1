param([switch]$HeadersOnly)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..\obj'
New-Item -ItemType Directory -Force $root | Out-Null
$zip = Join-Path $root 'sl214.zip'
if (!(Test-Path $zip)) {
    $proxyArgs=if($env:GITHUB_ACTIONS -eq 'true'){@()}else{@('-x','http://127.0.0.1:10808')}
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
