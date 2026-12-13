using System.Text.Json;

namespace FramePerfect;

internal static class GitHubMetadata
{
    private const string Url="https://raw.githubusercontent.com/FirstMelody/SodiumXIV/main/runtimes.json";
    internal sealed record Asset(string Sha,long Size);
    internal sealed record Release(string Tag,Dictionary<string,Asset> Files);
    private static readonly JsonSerializerOptions Options=new(){PropertyNameCaseInsensitive=true};
    private static Dictionary<string,Release> Parse(byte[] data){
        var map=JsonSerializer.Deserialize<Dictionary<string,Release>>(data,Options)??throw new JsonException();
        foreach(var repo in new[]{"NVIDIA/DLSS","GPUOpen-LibrariesAndSDKs/FidelityFX-SDK","intel/xess"}){
            if(!map.TryGetValue(repo,out var entry)||entry?.Tag is not {Length:>0} tag||
                !Version.TryParse(tag.TrimStart('v'),out var version)||tag!="v"+version&&tag!=version.ToString()||
                entry.Files==null||entry.Files.Count==0||entry.Files.Values.Any(a=>a?.Sha is not {Length:40}||
                !a.Sha.All(Uri.IsHexDigit)||a.Size is <100000 or >268435456))throw new JsonException();
        }
        return map;
    }
    internal static async Task<(Release Data,bool Offline)> Get(HttpClient client,string root,string repo,CancellationToken ct)
    {
        string dir=Path.Combine(Path.GetDirectoryName(root)!,"update-cache");
        string file=Path.Combine(dir,"runtimes.json"),retry=Path.Combine(dir,"index-retry.txt");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        Dictionary<string,Release>? cached=null;
        try{
            Directory.CreateDirectory(dir);
            using var gate=await Acquire(Path.Combine(dir,"check.lock"),timeout.Token);
            if(File.Exists(file)){
                try{cached=Parse(await File.ReadAllBytesAsync(file,timeout.Token));}
                catch(JsonException){}
                if(cached!=null&&DateTime.UtcNow-File.GetLastWriteTimeUtc(file)<TimeSpan.FromHours(6))
                    return (cached[repo],false);
            }
            if(DateTime.UtcNow-File.GetLastWriteTimeUtc(retry)>=TimeSpan.FromMinutes(10)){
                // Share a short failure cooldown across all three checks and game processes.
                await File.WriteAllTextAsync(retry,"",timeout.Token);
                using var request=new HttpRequestMessage(HttpMethod.Get,Url);
                request.Headers.Accept.ParseAdd("application/json");
                using var response=await client.SendAsync(request,timeout.Token);
                response.EnsureSuccessStatusCode();
                var bytes=await response.Content.ReadAsByteArrayAsync(timeout.Token);
                var index=Parse(bytes);
                await File.WriteAllBytesAsync(file+".tmp",bytes,timeout.Token);
                File.Move(file+".tmp",file,true);
                File.Delete(retry);
                return (index[repo],false);
            }
        }catch(Exception ex) when(!ct.IsCancellationRequested&&ex is IOException or HttpRequestException or JsonException or UnauthorizedAccessException or OperationCanceledException){}
        ct.ThrowIfCancellationRequested();
        if(cached==null){
            using var stream=typeof(GitHubMetadata).Assembly.GetManifestResourceStream("runtimes.json")!;
            using var buffer=new MemoryStream();
            stream.CopyTo(buffer);
            cached=Parse(buffer.ToArray());
        }
        return (cached[repo],true);
    }
    private static async Task<FileStream> Acquire(string path,CancellationToken ct){
        while(true){
            ct.ThrowIfCancellationRequested();
            try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException ex) when((ex.HResult&0xffff)==32){await Task.Delay(150,ct);}
        }
    }
}
