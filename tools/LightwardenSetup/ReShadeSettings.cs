#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FramePerfect;

internal static class ReShadeSettings
{
    internal static void Apply(string game,string backup)=>Apply(game,backup,false);
    internal static void Apply(string game,string backup,bool dedicated,bool settingsOnly=false,LightInventory? transaction=null)
    {
        string name=dedicated?"SodiumLight.ini":LightInventory.Ini;
        string path=Path.Combine(game,name);
        LightInventory.Safe(path);
        var inventory=transaction??new LightInventory(game,Directory.GetParent(backup)!.FullName);
        var encoding=new UTF8Encoding(false,true);
        var data=File.ReadAllBytes(path);
        string old=encoding.GetString(data).TrimStart('\uFEFF');
        string next=dedicated?old:ReShade(old);
        if(!settingsOnly){
            if(!File.Exists(Path.Combine(game,"Lightwarden.addon64")))throw new IOException("未找到 Lightwarden.addon64");
            var plan=ReShadeAddons.Check(game,next,dedicated,File.Exists(Path.Combine(game,LightInventory.Control)));
            if(plan.Pending)next=plan.Render();
        }
        if(old==next){transaction?.Save();return;}
        Directory.CreateDirectory(backup);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,next,new UTF8Encoding(data.Length>=3&&data[0]==239&&data[1]==187&&data[2]==191));
            File.Copy(path,Path.Combine(backup,name));
            if(!data.SequenceEqual(File.ReadAllBytes(path)))throw new IOException("配置已更改，请重试");
            File.Replace(temp,path,null);
            try{inventory.Changed(name,data);inventory.Save();}
            catch{File.Copy(Path.Combine(backup,name),path,true);throw;}
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    // ReShade may have saved unrelated changes during shutdown. Undo only
    // keys whose current values still match the exact merge we wrote.
    internal static byte[]? RestoreUnchangedKeys(byte[] original,byte[] current,byte[]? applied=null){
        var utf=new UTF8Encoding(false,true);
        try{
            var before=utf.GetString(original).TrimStart('\uFEFF');
            var merged=applied==null?ReShade(before):utf.GetString(applied).TrimStart('\uFEFF');
            var now=utf.GetString(current);
            var sep=now.Contains("\r\n")?"\r\n":"\n";
            string[] Lines(string s)=>s.Replace("\r\n","\n").Split('\n');
            Dictionary<string,int> Index(string[] lines){
                var result=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
                bool active=false;
                foreach(var i in Enumerable.Range(0,lines.Length)){
                    string line=lines[i].Trim().TrimStart('\uFEFF');
                    if(line.StartsWith("[",StringComparison.Ordinal))active=line.Equals("[GENERAL]",StringComparison.OrdinalIgnoreCase);
                    int eq=line.IndexOf('=');
                    if(active&&eq>0&&!line.StartsWith(";")&&!line.StartsWith("#"))result.Add(line.Substring(0,eq).Trim(),i);
                }
                return result;
            }
            var a=Lines(before);var b=Lines(merged);var c=Lines(now);
            var initial=Index(a);var live=Index(c);
            var remove=new HashSet<int>();
            foreach(var key in Index(b)){
                if(!live.TryGetValue(key.Key,out int index)||c[index]!=b[key.Value])continue;
                if(initial.TryGetValue(key.Key,out int old))c[index]=a[old];else remove.Add(index);
            }
            var result=string.Join(sep,c.Where((_,i)=>!remove.Contains(i)));
            if(applied!=null)result=ReShadeAddons.Restore(before,merged,result);
            return result==now?null:utf.GetBytes(result);
        }catch(ArgumentException){return null;}catch(InvalidDataException){return null;}
    }

    internal static string ReShade(string text)
    {
        var nl=text.Contains("\r\n")?"\r\n":"\n";
        var lines=text.Split(new[]{nl},StringSplitOptions.None).ToList();
        var cmp=StringComparison.OrdinalIgnoreCase;
        var section=lines.FindIndex(x=>x.Trim().Equals("[GENERAL]",cmp));
        if(section<0||lines.Count(x=>x.Trim().Equals("[GENERAL]",cmp))!=1)
            throw new InvalidDataException("请先启动一次 ReShade，确认 ReShade.ini 格式");
        var end=lines.FindIndex(section+1,x=>x.TrimStart().StartsWith("[",StringComparison.Ordinal));
        if(end<0)end=lines.Count;
        void Update(string key,Func<string,string> patch){
            int index=-1;
            for(int i=section+1;i<end;i++){
                int eq=lines[i].IndexOf('=');
                if(eq<0||!lines[i].Substring(0,eq).Trim().Equals(key,cmp))continue;
                if(index>=0)throw new InvalidDataException($"ReShade.ini 中存在多个 {key}");
                index=i;
            }
            if(index<0){lines.Insert(++section,key+"="+patch(""));end++;return;}
            var line=lines[index];
            var pos=line.IndexOf('=')+1;
            var old=line.Substring(pos).Trim();
            var value=patch(old);
            if(old!=value)lines[index]=line.Substring(0,pos)+value;
        }
        static string Append(string s,string dir){
            if(s.Split(',').Any(x=>x.Trim().TrimEnd('\\','/').Replace('/','\\').Equals(dir,StringComparison.OrdinalIgnoreCase)))return s;
            return s.Length==0?dir:s+","+dir;
        }
        Update("EffectSearchPaths",s=>Append(s,@".\reshade-shaders\Shaders"));
        Update("TextureSearchPaths",s=>Append(s,@".\reshade-shaders\Textures"));
        Update("PerformanceMode",_=>"0");
        Update("SkipLoadingDisabledEffects",_=>"0");
        Update("PreprocessorDefinitions",s=>{
            var fields=s.Length==0?new List<string>():s.Split(',').ToList();
            foreach(var name in new[]{"REVERSED","UPSIDE_DOWN","LOGARITHMIC"}){
                var key="RESHADE_DEPTH_INPUT_IS_"+name;
                var value=key+"="+(name=="REVERSED"?"1":"0");
                fields.RemoveAll(f=>f.Split('=')[0].Trim()==key);
                fields.Add(value);
            }
            return string.Join(",",fields);
        });
        return string.Join(nl,lines);
    }
}
