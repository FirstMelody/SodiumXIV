#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FramePerfect;

// Shared by the plugin and the .NET Framework exit helper. No paths from the
// inventory are used as destinations without resolving them against this list.
internal sealed class LightInventory
{
    internal static readonly string[] Reno={"renodx-dlss5.addon64","dlss5-dx11-bridge.addon64","dlss5-bridge.addon64"};
    internal const string Disabled=".sodium-disabled";
    internal const string Control="SodiumLightControl.addon64";
    internal static string ControllerLock(string backups,int pid)=>Path.Combine(backups,"controller-"+pid+".lock");
    internal const string Profile="@profile";
    internal const string Plugin="@plugin/";
    internal const string Ini="ReShade.ini";
    internal static readonly string[] Host={"SodiumLight.ini","SodiumLightPreset.ini","SodiumLight-Notices.txt","SodiumLightApi.dll","dxgi.dll"};
    // Program files of the dedicated host. Its settings are never replaced.
    internal static readonly string[] HostBinaries={"SodiumLightApi.dll","dxgi.dll"};
    internal static readonly string[] Addon={"Lightwarden.dll","Lightwarden.deps.json","Lightwarden.json","Lightwarden.files.json","LICENSE.txt","NOTICE.txt"};
    internal static readonly string[] Shaders={"Bloom","Diffusion","DoF","Finish","Grade","Halation","Lens","LensFlare","Light","MotionBlur","Tonemap"};
    internal static readonly string[] LegacyResources=new[]{"Lightwarden.addon64","reshade-shaders/Textures/Lightwarden_LUT.png","reshade-shaders/Textures/Lightwarden_LensDirt.png"}
        .Concat(Shaders.Select(x=>"reshade-shaders/Shaders/Lightwarden_"+x+".fx")).ToArray();
    // The manual 2.x build reads these beside its add-on. SodiumXIV owns FSR.
    internal static readonly string[] Resources=LegacyResources.Concat(new[]{
        "Lightwarden-ready.bin","Lightwarden-sounds.bin","Lightwarden-picked-textures.txt"}).ToArray();
    internal const string Header="reshade-shaders/Shaders/ReShade.fxh";
    readonly Dictionary<string,(string path,string hash,string mode,string original)> entries=new();
    readonly Dictionary<string,string> paths=new();
    readonly string file;
    readonly string backupRoot,managed;
    // Keep old unversioned entries tied to their original 1.208.4 folder.
    // New entries encode a validated numeric version, never a path from the manifest.
    void RegisterPlugin(string version){
        if(!Version.TryParse(version,out var parsed)||parsed.Build<0||parsed.ToString()!=version)
            throw new InvalidDataException("光照插件版本无效");
        foreach(var name in Addon)paths[Plugin+version+"/"+name]=Path.Combine(managed,version,name);
    }
    internal void TrackPlugin(string version){
        RegisterPlugin(version);
        foreach(var name in Addon)Track(Plugin+version+"/"+name,true);
    }
    internal bool Exists=>File.Exists(file);
    internal bool Paused=>entries.Values.Any(x=>x.mode=="paused");
    internal bool Owns(string name)=>entries.TryGetValue(name,out var item)&&item.mode=="created";
    // Installed or upgraded by us. "existing" files belong to the player.
    internal bool Manages(string name)=>entries.TryGetValue(name,out var item)&&(item.mode=="created"||item.mode=="upgraded");
    internal string Expected(string name)=>entries.TryGetValue(name,out var item)?item.hash:"";
    internal int Created=>entries.Values.Count(x=>x.mode=="created");
    internal int Restorable=>entries.Values.Count(x=>x.mode=="upgraded");
    internal int Borrowed=>entries.Values.Count(x=>x.mode=="existing");
    internal LightInventory(string game,string backups){
        backupRoot=backups;
        game=Path.GetFullPath(game).TrimEnd('\\','/');
        string sodium=Directory.GetParent(backups).FullName;
        string configs=Directory.GetParent(sodium).FullName;
        managed=Path.Combine(Directory.GetParent(configs).FullName,"installedPlugins","Lightwarden");
        string installed=Path.Combine(managed,"1.208.4");
        file=Path.Combine(sodium,"Lightwarden-"+Digest(Encoding.UTF8.GetBytes(game.ToUpperInvariant())).Substring(0,20)+".manifest");
        foreach(var name in Resources.Concat(Host).Concat(Reno).Concat(new[]{Header,Control,Ini,"d3d11.dll","ReShade64.dll"}))
            paths.Add(name,Path.Combine(game,name.Replace('/',Path.DirectorySeparatorChar)));
        paths.Add(Profile,Path.Combine(configs,"Lightwarden.json"));
        foreach(var name in Addon)paths.Add(Plugin+name,Path.Combine(installed,name));
        if(!Exists)return;
        Safe(file);
        foreach(var line in File.ReadAllLines(file)){
            var fields=line.Split('|');
            if(fields[0].StartsWith(Plugin,StringComparison.Ordinal)&&!paths.ContainsKey(fields[0])){
                var parts=fields[0].Split('/');
                if(parts.Length==3)RegisterPlugin(parts[1]);
            }
            if(fields.Length!=4||!paths.ContainsKey(fields[0])||fields[1].Length!=64)
                throw new InvalidDataException("光照清单损坏");
            var name=fields[0];
            var mode=fields[2];
            if(!(mode=="existing" || (mode=="paused"&&Reno.Contains(name)) ||
                (mode=="upgraded"&&(Resources.Contains(name)||HostBinaries.Contains(name)||name==Header||name==Control)) ||
                (mode=="changed"&&(name==Ini||name=="SodiumLight.ini"||name==Profile)) ||
                (mode=="created"&&(Resources.Contains(name)||Host.Contains(name)||name==Header||name==Control||name.StartsWith(Plugin,StringComparison.Ordinal)))))
                throw new InvalidDataException("光照清单条目无效");
            entries.Add(name,(paths[name],fields[1],mode,fields[3]));
        }
    }
    internal static void Safe(string path){
        for(var current=Path.GetFullPath(path);current!=null;current=Path.GetDirectoryName(current)){
            if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("检测到链接 · "+Path.GetFileName(current));
        }
    }
    internal static string Digest(byte[] bytes){
        using var hash=SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","");
    }
    internal static string Hash(string path){
        using var hash=SHA256.Create();
        using var stream=File.OpenRead(path);
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","");
    }
    internal void Track(string name,bool created=false,string verified=null){
        var path=paths[name];
        Safe(path);
        var hash=Hash(path);
        if(verified!=null&&hash!=verified)throw new IOException("文件已变化 · "+name);
        if(!created&&entries.ContainsKey(name))return;
        entries[name]=(path,hash,created?"created":"existing","");
    }
    internal void Changed(string name,byte[] before){
        var path=paths[name];
        // Old manifests have only the pre-install bytes. Keep the actual merge
        // too, since add-ons may disappear or be renamed before uninstall.
        if(entries.TryGetValue(name,out var prev)&&prev.mode=="changed"){
            var parts=prev.original.Split(':');
            var first=Convert.FromBase64String(parts[0]);
            if(prev.hash==Digest(before))before=first;
            else if(name!=Profile)before=ReShadeSettings.RestoreUnchangedKeys(first,before,
                parts.Length>1?Convert.FromBase64String(parts[1]):null)??before;
        }
        var applied=File.ReadAllBytes(path);
        var original=Convert.ToBase64String(before);
        if(name!=Profile)original+=":"+Convert.ToBase64String(applied);
        entries[name]=(path,Digest(applied),"changed",original);
    }
    internal void Save(){
        Safe(file);
        if(entries.Count==0){File.Delete(file);return;}
        var tmp=file+"."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllLines(tmp,entries.Select(e=>string.Join("|",e.Key,e.Value.hash,e.Value.mode,e.Value.original)));
            if(Exists)File.Replace(tmp,file,null);else File.Move(tmp,file);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal void UpdatedControl(string oldHash,string newHash){
        if(Expected(Control)==oldHash){
            entries[Control]=(paths[Control],newHash,entries[Control].mode,entries[Control].original);
            Save();
        }
    }
    // Keep the first backup across subsequent upgrades. User edits made
    // between upgrades become the new baseline instead.
    internal void Upgraded(string name,string before,string after,string backup){
        var original=Path.GetFileName(backup)+":"+before;
        if(entries.TryGetValue(name,out var old)&&old.hash==before){
            if(old.mode=="created"){Track(name,true,after);return;}
            if(old.mode=="upgraded")original=old.original;
        }
        entries[name]=(paths[name],after,"upgraded",original);
    }
    string OriginalAsset(string name,string[] source){
        if(source.Length!=2||!DateTime.TryParseExact(source[0],"yyyyMMdd-HHmmss-ffff",
            System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))
            throw new InvalidDataException("升级备份记录无效");
        var path=Path.Combine(backupRoot,source[0],"previous",name);
        Safe(path);
        if(!File.Exists(path)||Hash(path)!=source[1])throw new IOException("升级备份缺失或已变化 · "+name);
        return path;
    }
    internal void ToggleReno(bool pause){
        var undo=new Stack<Action>();
        try{
            foreach(var name in Reno){
                var path=paths[name];
                if(!entries.TryGetValue(name,out var item)||item.mode!=(pause?"existing":"paused"))continue;
                var src=pause?path:path+Disabled;
                var dest=pause?path+Disabled:path;
                Safe(src);Safe(dest);
                if(Hash(src)!=item.hash||File.Exists(dest))throw new IOException("请检查 "+name);
                File.Move(src,dest);
                undo.Push(()=>File.Move(dest,src));
                entries[name]=(path,item.hash,pause?"paused":"existing","");
            }
            if(undo.Count==0)throw new IOException("未找到已接管的 RenoDX");
            Save();
        }catch{while(undo.Count!=0)undo.Pop()();throw;}
    }
    internal string Remove(string backup){
        if(!Exists)throw new IOException("没有光照清单");
        var undo=new Stack<Action>();
        int preserved=0;
        try{
            foreach(var pair in entries){
                var item=pair.Value;
                var path=item.path;
                if(item.mode=="existing")continue;
                Safe(path);
                if(item.mode=="paused"){
                    var disabled=path+Disabled;
                    Safe(disabled);
                    if(File.Exists(path)||Hash(disabled)!=item.hash)throw new IOException("无法恢复 "+pair.Key);
                    File.Move(disabled,path);
                    undo.Push(()=>File.Move(path,disabled));
                    continue;
                }
                if(!File.Exists(path))continue;
                byte[] restore=null;
                var parts=item.original.Split(':');
                if(item.mode=="changed")restore=Convert.FromBase64String(parts[0]);
                var current=Hash(path);
                if(current!=item.hash){
                    if((pair.Key!=Ini&&pair.Key!="SodiumLight.ini")||restore==null){preserved++;continue;}
                    restore=ReShadeSettings.RestoreUnchangedKeys(restore,File.ReadAllBytes(path),
                        parts.Length>1?Convert.FromBase64String(parts[1]):null);
                    if(restore==null){preserved++;continue;}
                }
                string copy=Path.Combine(backup,"saved-"+undo.Count+"-"+Path.GetFileName(path));
                File.Copy(path,copy);
                if(Hash(copy)!=current||Hash(path)!=current)throw new IOException("文件刚刚发生变化");
                if(item.mode=="changed"||item.mode=="upgraded"){
                    var temp=path+"."+Guid.NewGuid().ToString("N");
                    try{
                        if(item.mode=="upgraded"){
                            File.Copy(OriginalAsset(pair.Key,parts),temp);
                            if(Hash(temp)!=parts[1])throw new IOException("升级备份校验失败");
                        }else File.WriteAllBytes(temp,restore);
                        File.Replace(temp,path,null);
                    }finally{if(File.Exists(temp))File.Delete(temp);}
                    undo.Push(()=>File.Copy(copy,path,true));
                }else{
                    File.Delete(path);
                    undo.Push(()=>File.Copy(copy,path));
                }
            }
            File.Copy(file,Path.Combine(backup,"previous.manifest"));
            File.Delete(file);
            return "已解除管理"+(preserved>0?" · 保留已修改文件 "+preserved:"");
        }catch{
            var failures=new List<Exception>();
            while(undo.Count>0)try{undo.Pop()();}catch(Exception ex){failures.Add(ex);}
            if(failures.Count>0)throw new AggregateException("请检查卸载备份",failures);
            throw;
        }
    }
}
