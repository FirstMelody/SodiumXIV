# Offline, standalone GPU test. Nothing from this build goes into the plugin.
$ErrorActionPreference='Stop'
$proxy='http://127.0.0.1:10808'
$root=New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot '..\obj')
Push-Location $root
try {
    function Get-VerifiedInput($url,$file,$hash) {
        if(!(Test-Path -LiteralPath $file)){
            curl.exe -x $proxy -fsSL --retry 2 $url -o "$file.part"
            if($LASTEXITCODE){throw "Download failed $file"}
            if((Get-FileHash "$file.part").Hash -ne $hash){throw "Invalid download $file"}
            Move-Item "$file.part" $file
        }
        if((Get-FileHash $file).Hash -ne $hash){throw "Unexpected digest $file"}
    }
    $url='https://developer.download.nvidia.com/compute/cuda/redist'
    $meta=Invoke-RestMethod "$url/redistrib_13.2.0.json" -Proxy $proxy
    New-Item -ItemType Directory -Force cuda132,cuda-input | Out-Null
    foreach($name in 'cuda_nvcc','cuda_cudart','cuda_cccl','libnvvm','cuda_crt'){
        $entry=$meta.$name.'windows-x86_64'
        Get-VerifiedInput "$url/$($entry.relative_path)" "$name.zip" $entry.sha256
        tar.exe -xf "$name.zip" -C cuda132 --strip-components 1
        if($LASTEXITCODE){throw "Extract failed $name"}
    }
    $src='https://raw.githubusercontent.com/dashdogy/MFG-Unlocker/753953773d4925bece82f92f191d0747b9973105/source/native/xess/cuda'
    Get-VerifiedInput "$src/xefg_cuda_layers.cu" 'cuda-input/xefg_cuda_layers.cu' 'B1094F1C3B1EA08BCBAE9EAAD3050FB91CD7FFCF6D612268621072BF6F4E9A5F'
    Get-VerifiedInput "$src/xefg_cuda_params.h" 'cuda-input/xefg_cuda_params.h' 'B520C18B841AC88D3C217E8E9A4C6F642A92CCDEAEF002289370EE871F8C2ADB'
    cmd.exe /d /c "call ""$PSScriptRoot\..\NativeToolchain.cmd"" && cuda132\bin\nvcc.exe -arch=sm_86 -O3 -Xcompiler /utf-8 -cubin cuda-input\xefg_cuda_layers.cu -o layers.cubin && cl /utf-8 /nologo /O2 /EHsc /std:c++20 /Icuda132\include /Icuda-input ""$PSScriptRoot\CudaSmoke.cpp"" cuda132\lib\x64\cuda.lib && CudaSmoke.exe"
    if($LASTEXITCODE){throw 'CUDA smoke test failed'}
} finally { Pop-Location }
