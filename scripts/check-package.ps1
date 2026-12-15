param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
$archive = [IO.Compression.ZipFile]::OpenRead($Path)
try {
    $allowed = @('SodiumXIV.dll','DLSSG/SodiumDlssg.dll')
    foreach ($dir in 'FSR','XeSS','Streamline') {
        $reader = [IO.StreamReader]::new($archive.GetEntry("$dir/bridge.sha256").Open())
        try { $hash = $reader.ReadToEnd().Trim() } finally { $reader.Dispose() }
        if ($hash -notmatch '^[A-Fa-f0-9]{64}$') { throw "Invalid bridge digest for $dir" }
        $name = "$dir/$hash.dll"
        $stream = $archive.GetEntry($name).Open()
        try {
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ne $hash) {
                throw "Bridge digest mismatch for $dir"
            }
        } finally { $stream.Dispose() }
        $allowed += $name
    }
    $actual = @($archive.Entries | Where-Object Name -Like '*.dll' | ForEach-Object FullName)
    if (Compare-Object $allowed $actual -CaseSensitive) {
        throw 'Unexpected DLL list. Install vendor runtimes separately.'
    }
} finally { $archive.Dispose() }
