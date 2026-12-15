# Builds SodiumDlssg.dll (our own DLSS-G kernel backend) from the kernel pack
# manifest. Nothing here ships by itself; deploy the DLL next to the DLSSG
# runtime directory and let the plugin load it.
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..\..\obj'
$work = New-Item -ItemType Directory -Force (Join-Path $root 'DlssG') 
$manifest = Join-Path $root 'fgk\manifest.json'
$table = Join-Path $PSScriptRoot 'PackTable.generated.h'
if (Test-Path $manifest) {
    & python (Join-Path $PSScriptRoot 'gen_pack.py') $manifest $table
    if ($LASTEXITCODE) { throw 'pack table generation failed' }
} elseif (!(Test-Path $table)) {
    throw "kernel manifest not extracted: $manifest"
}
Push-Location $work
try {
    cmd.exe /d /c "call ""$PSScriptRoot\..\..\NativeToolchain.cmd"" && cl /nologo /utf-8 /EHsc /std:c++20 /MT /O2 /DNOMINMAX /D_WINDOWS /LD ""$PSScriptRoot\SodiumDlssg.cpp"" /Fe:SodiumDlssg.dll"
    if ($LASTEXITCODE) { throw 'build failed' }
} finally { Pop-Location }
Write-Output (Join-Path $work 'SodiumDlssg.dll')
