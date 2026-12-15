$ErrorActionPreference='Stop'
$revision='753953773d4925bece82f92f191d0747b9973105'
$root=Join-Path $PSScriptRoot '../obj/XeMfg/src'
$files=@{
    'sha256_util.h'='c8de2b37ccb6a3d1053ff265128f93d880b3c3dea58d8819825c1c2675cedf9c'
    'xess/host_unlock.cpp'='1a655f6cefbfdd3ed0a7924de8e2010ddd44aafe162bc9026a1f07d785b4c752'
    'xess/host_unlock.h'='e83fca10758b4d7e9bd9672dbde0fff207b4aabfb24d83fef30ec38e3a3e1be9'
    'xess/runtime_layout.h'='7147ed67885930ae61a0a0a1822b89ed8789dfe8b1df6a89dacf8d7e1bbaf87e'
    'xess/runtime_layout.generated.h'='c8fc3211b5ec57a2a1eda47001f5ff305b540d808c79cc73753a298516cee284'
    'xess/runtime_payload.h'='7b362b407e4be008e4ca7d09e44c9463670d1b3866b1d224301fc2b16deb1add'
    'xess/xess_mod.h'='8d7b62eb2f1a17b37268e49b1b34657561d9def31c40db66dd62f734eb80fff1'
    'xess/port/port_support.h'='de9187c30972036617348191dc7f880e2f30aa43b8bba689a1672517ecde4e47'
    'xess/port/model_port.h'='605bb9484ebdafe98b64544effcb24ede27492890e560789b78f3fb99ab15f6b'
    'xess/port/shader_port.h'='c584bbb04248b5e3686f0257e5f938a30d6ee4cac86638784b337a43db8463aa'
}
foreach($entry in $files.GetEnumerator()){
    $file=Join-Path $root $entry.Key
    if((Test-Path $file) -and (Get-FileHash $file).Hash -eq $entry.Value){continue}
    New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
    Invoke-WebRequest "https://raw.githubusercontent.com/dashdogy/MFG-Unlocker/$revision/source/native/$($entry.Key)" -OutFile $file -UseBasicParsing
    if((Get-FileHash $file).Hash -ne $entry.Value){throw "XeMFG source mismatch: $file"}
}
