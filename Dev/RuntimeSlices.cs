using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace FramePerfect;

// Raw DEFLATE payloads of the two pinned release archives. These offsets are
// only a transfer optimization. The DLL hash is authoritative on both paths.
internal static class RuntimeSlices
{
    private readonly record struct Slice(int Start,int Compressed,int Size);
    private static Slice Locate(string path)=>path switch{
        "bin/x64/nvngx_dlssg.dll"=>new(54977042,3740014,7506544),
        "bin/x64/sl.common.dll"=>new(58724780,390611,843904),
        "bin/x64/sl.dlss_g.dll"=>new(59659917,291415,637056),
        "bin/x64/sl.interposer.dll"=>new(60146399,284521,652928),
        "bin/x64/sl.pcl.dll"=>new(61120315,167273,360064),
        "bin/x64/sl.reflex.dll"=>new(61287639,180986,388736),
        "dlssg_sm86/backend/sm86_backend.dll"=>new(2512393,1231698,2794784),
        "dlssg_sm86/kernels/fg_kernels.dll"=>new(3744154,5289966,19995936),
        "dlssg_sm86/runtime/nvngx_dlssg.dll"=>new(54841205,3722593,7506544),
        "dlssg_sm86/xefg/xefg_kernels.dll"=>new(127557880,17869439,24363296),
        _=>default
    };

    internal static async Task<bool> Fetch(HttpClient client,string url,bool legacy,string stage,
        StreamlineInstaller.Asset[] files,Action<string> progress,CancellationToken token)
    {
        var groups=files.GroupBy(a=>a.Entry).ToArray();
        long expected=legacy?145644848:276016170;
        for(int i=0;i<groups.Length;i++){
            var group=groups[i];
            var slice=Locate(group.Key);
            if(slice.Size==0)return false;
            progress($"按需下载 {i+1}/{groups.Length} · {Path.GetFileName(group.Key)}");
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("SodiumXIV-Dalamud-plugin");
            int end=slice.Start+slice.Compressed-1;
            request.Headers.Range=new RangeHeaderValue(slice.Start,end);
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            if(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable)return false;
            response.EnsureSuccessStatusCode();
            var range=response.Content.Headers.ContentRange;
            if(response.StatusCode!=HttpStatusCode.PartialContent||range?.From!=slice.Start||
                range.To!=end||range.Length!=expected||range.Unit!="bytes")return false;
            var path=Path.Combine(stage,group.First().Name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using(var input=await response.Content.ReadAsStreamAsync(token))
            await using(var deflate=new DeflateStream(input,CompressionMode.Decompress))
            await using(var output=File.Create(path)){
                byte[] buffer=new byte[131072];
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for(int n;(n=await deflate.ReadAsync(buffer,token))>0;){
                    if(output.Length+n>slice.Size)throw new InvalidDataException("运行库大小异常");
                    hash.AppendData(buffer,0,n);
                    await output.WriteAsync(buffer.AsMemory(0,n),token);
                }
                string actual=Convert.ToHexString(hash.GetHashAndReset());
                if(output.Length!=slice.Size||group.Any(a=>a.Hash!=actual))
                    throw new InvalidDataException("分段下载校验失败 · "+group.Key);
            }
            // The compatibility runtime is needed at two paths but transferred once.
            foreach(var copy in group.Skip(1)){
                var dest=Path.Combine(stage,copy.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(path,dest);
            }
        }
        return true;
    }
}
