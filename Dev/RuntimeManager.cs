using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FramePerfect;

internal sealed class RuntimeManager
{
    internal const string Amd="amd_fidelityfx_framegeneration_dx12.dll";
    internal const string NewHash="E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6";
    internal const string OldHash="02297BEEDD285E822D3A64F314CF00FAF378DCEC0EDC47FF0C4DD71B3A8C2F18";
    private static readonly HttpClient Http=DllUpdater.CreateClient();
    internal readonly Bundle Fsr,Intel;
    internal RuntimeManager(string dir)
    {
        Fsr=new(Path.Combine(dir,"FSR"),"GPUOpen-LibrariesAndSDKs/FidelityFX-SDK","Kits/FidelityFX/signedbin/",[Amd]);
        Intel=new(Path.Combine(dir,"XeSS"),"intel/xess","bin/",["libxess.dll","libxess_fg.dll","libxell.dll"]);
    }
    internal sealed class Bundle
    {
        private readonly string root,repo,prefix,pointer;
        private readonly string[] files;
        internal readonly string Current;
        internal readonly string[] Versions;
        internal volatile string Status="待检查";
        internal volatile string Pending="";
        internal volatile bool Available,Busy;
        private string tag="";
        private string[] blobs=[];
        private bool IsIntel=>files.Length==3;
        internal string Default=>root;
        internal string Previous=>Path.Combine(root,"versions","4.0.1.2740");
        internal Bundle(string path,string repository,string folder,string[] names)
        {
            root=path;repo=repository;prefix=folder;files=names;
            pointer=Path.Combine(root,"runtime.txt");
            Current=root;
            try{
                if(File.Exists(pointer)){
                    var candidate=Path.Combine(root,"versions",Version.Parse(File.ReadAllText(pointer).Trim()).ToString());
                    Validate(candidate);
                    Current=candidate;
                }
            }catch(Exception ex){Status="回退内置版 · "+ex.Message;}
            Versions=files.Select(f=>{
                string file=Path.Combine(Current,f);
                return File.Exists(file)?FileVersionInfo.GetVersionInfo(file).FileVersion??"未知":"缺失";
            }).ToArray();
        }
        private static string Hash(string file){
            using var s=File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(s));
        }
        internal string Expected(string path,string fallback)=>
            Path.GetDirectoryName(path)==root?fallback:
            File.Exists(path+".sha256")?File.ReadAllText(path+".sha256").Trim():fallback;
        private void Validate(string folder)
        {
            foreach(var name in files){
                string file=Path.Combine(folder,name);
                DllUpdater.VerifySignature(file,!IsIntel,IsIntel);
                var sha=Hash(file);
                if(sha!=Expected(file,""))throw new IOException("哈希不匹配");
                if(folder==Previous&&sha!=OldHash)throw new IOException("备份无效");
            }
        }
        internal static string Blob(string path,CancellationToken token=default)
        {
            using var input=File.OpenRead(path);
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            sha.AppendData(Encoding.ASCII.GetBytes($"blob {input.Length}\0"));
            var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            try{
                for(int n;(n=input.Read(buffer))>0;){
                    token.ThrowIfCancellationRequested();
                    sha.AppendData(buffer,0,n);
                }
            }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        private void Run(Func<Task> work)
        {
            if(Busy)return;
            Busy=true;
            _=Task.Run(async()=>{
                try{await work();}
                catch(Exception e){Status="失败 · "+e.Message;}
                finally{Busy=false;}
            });
        }
        internal void Check()=>Run(async()=>{
            Status="检查中";Available=false;
            var api="https://api.github.com/repos/"+repo;
            using var release=JsonDocument.Parse(await Http.GetStringAsync(api+"/releases/latest"));
            tag=release.RootElement.GetProperty("tag_name").GetString()!;
            _=Version.Parse(tag.TrimStart('v'));
            using var tree=JsonDocument.Parse(await Http.GetStringAsync(api+"/git/trees/"+tag+"?recursive=1"));
            var entries=tree.RootElement.GetProperty("tree").EnumerateArray().ToArray();
            blobs=files.Select(f=>entries.Single(e=>e.GetProperty("path").GetString()==prefix+f).GetProperty("sha").GetString()!).ToArray();
            Available=files.Where((f,i)=>!File.Exists(Path.Combine(Current,f))||Blob(Path.Combine(Current,f))!=blobs[i]).Any();
            Status=Available?"有更新 "+tag:"最新";
        });
        internal void Select(string folder)=>Run(()=>{Activate(folder);return Task.CompletedTask;});
        private void Activate(string folder)
        {
            if(folder==root)File.Delete(pointer);
            else{
                Validate(folder);
                Directory.CreateDirectory(root);
                var tmp=pointer+Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp,Path.GetFileName(folder));
                File.Move(tmp,pointer,true);
            }
            Pending=folder==Current?"":folder;
            Status=Pending==""?"待检查":"重启游戏后生效";
        }
        internal void Install()=>Run(async()=>{
            if(!Available)return;
            Status="下载及校验中";
            string dest=Path.Combine(root,"versions",Version.Parse(tag.TrimStart('v')).ToString());
            var temp=dest+"-"+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(temp);
            try{
                for(int i=0;i<files.Length;i++){
                    string file=Path.Combine(temp,files[i]);
                    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                    using var response=await Http.GetAsync($"https://raw.githubusercontent.com/{repo}/{tag}/{prefix}{files[i]}",HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                    response.EnsureSuccessStatusCode();
                    await using(var output=File.Create(file))await response.Content.CopyToAsync(output,timeout.Token);
                    if(Blob(file)!=blobs[i])throw new IOException("官方文件哈希不匹配");
                    File.WriteAllText(file+".sha256",Hash(file));
                }
                Validate(temp);
                if(!Directory.Exists(dest))Directory.Move(temp,dest);
                if(files.Where((f,i)=>Blob(Path.Combine(dest,f))!=blobs[i]).Any())throw new IOException("缓存版本不一致");
                Activate(dest);
            }finally{if(Directory.Exists(temp))Directory.Delete(temp,true);}
        });
    }
}
