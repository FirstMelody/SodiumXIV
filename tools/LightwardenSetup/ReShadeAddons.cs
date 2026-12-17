#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FramePerfect;

// Used both for the in-game preview and the final, post-shutdown INI.
internal sealed class ReShadeAddons
{
    internal readonly List<string> Enable=new(), Disable=new();
    internal bool Pending=>Enable.Count+Disable.Count!=0;
    internal string Hint=>string.Join("\n",new[]{
        Enable.Count==0?"":"需启用 · "+string.Join("、",Enable),
        Disable.Count==0?"":"需停用 · "+string.Join("、",Disable)
    }.Where(x=>x!=""));
    readonly List<string> lines;
    readonly string newline;
    readonly int section=-1,key=-1;
    readonly List<string> disabled=new();
    readonly string searchPath="";

    ReShadeAddons(string text){
        newline=text.Contains("\r\n")?"\r\n":"\n";
        lines=text.Replace("\r\n","\n").Split('\n').ToList();
        bool active=false;
        for(int i=0;i<lines.Count;i++){
            var line=lines[i].TrimStart('\uFEFF').Trim();
            if(line.StartsWith("[")){
                active=line=="[ADDON]";
                if(active){
                    if(section>=0)throw new InvalidDataException("重复的 [ADDON] 配置");
                    section=i;
                }
                continue;
            }
            if(!active)continue;
            int eq=line.IndexOf('=');
            if(eq<0)continue;
            var name=line.Substring(0,eq).Trim();
            var value=line.Substring(eq+1).Trim();
            if(name=="AddonPath")searchPath=value.Replace(",,",",");
            if(name!="DisabledAddons")continue;
            if(key>=0)throw new InvalidDataException("重复的 DisabledAddons 配置");
            key=i;
            // ReShade escapes literal commas by doubling them.
            int start=0;
            for(int j=0;j<=value.Length;j++){
                if(j<value.Length&&value[j]!=',')continue;
                if(j+1<value.Length&&value[j+1]==','){j++;continue;}
                if(j>start)disabled.Add(value.Substring(start,j-start).Replace(",,",","));
                start=j+1;
            }
        }
    }

    static readonly string[] Conflicts={"REST","ReShadeEffectShaderToggler","EffectShaderToggler","BetterShadows","KeepUI","renodx-dlss5"};
    static bool Conflict(string file){
        if(!file.EndsWith(".addon64",StringComparison.Ordinal)&&!file.EndsWith(".addon",StringComparison.Ordinal))return false;
        var stem=Path.GetFileNameWithoutExtension(file);
        if(LightInventory.Reno.Contains(file,StringComparer.OrdinalIgnoreCase))return true;
        // A similar prefix alone is not permission to disable another add-on.
        foreach(var name in Conflicts){
            if(stem.Equals(name,StringComparison.OrdinalIgnoreCase))return true;
            if(!stem.StartsWith(name,StringComparison.OrdinalIgnoreCase)||".-_".IndexOf(stem[name.Length])<0)continue;
            var suffix=stem.Substring(name.Length+1);
            if(suffix.Equals("x64",StringComparison.OrdinalIgnoreCase))return true;
            if(suffix.StartsWith("v",StringComparison.OrdinalIgnoreCase))suffix=suffix.Substring(1);
            if(suffix.Length!=0&&char.IsDigit(suffix[0])&&suffix.All(c=>char.IsDigit(c)||c=='.'))return true;
        }
        return false;
    }
    static bool Matches(string entry,string name,string? file){
        // The loader skips a file before reading its exported name.
        int at=entry.IndexOf('@');
        return at<0?entry==name:file!=null&&entry.Substring(at+1)==file;
    }
    internal static ReShadeAddons Check(string game,string text,bool dedicated,bool controls){
        var plan=new ReShadeAddons(text);
        if(plan.searchPath!=""&&!Path.GetFullPath(Path.Combine(game,plan.searchPath)).TrimEnd('\\','/')
            .Equals(Path.GetFullPath(game).TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AddonPath 未指向游戏目录 · "+plan.searchPath);
        var files=Directory.EnumerateFiles(game).Select(path=>Path.GetFileName(path)).ToArray();
        void Require(string name,string? file){
            var actual=file==null?null:files.FirstOrDefault(x=>x.Equals(file,StringComparison.OrdinalIgnoreCase))??file;
            if(plan.disabled.RemoveAll(x=>Matches(x,name,actual))>0)plan.Enable.Add(name);
        }
        Require("Generic Depth",null);
        Require("Lightwarden","Lightwarden.addon64");
        if(controls)Require("SodiumXIV Light Controls",LightInventory.Control);
        // SodiumLight already filters every other file before LoadLibrary.
        if(!dedicated){
            foreach(var file in files.Where(Conflict).OrderBy(x=>x,StringComparer.Ordinal)){
                var name=Path.GetFileNameWithoutExtension(file);
                if(plan.disabled.Any(x=>Matches(x,name,file)))continue;
                plan.disabled.Add(name+"@"+file);
                plan.Disable.Add(file);
            }
        }
        return plan;
    }

    internal string Render(){
        var lines=this.lines.ToList();
        var value=string.Join(",",disabled.Select(x=>x.Replace(",",",,")));
        if(key>=0)lines[key]=lines[key].Substring(0,lines[key].IndexOf('=')+1)+value;
        else if(section>=0)lines.Insert(section+1,"DisabledAddons="+value);
        else{
            if(lines.Last()=="")lines.RemoveAt(lines.Count-1);
            lines.Add("[ADDON]");
            lines.Add("DisabledAddons="+value);
            lines.Add("");
        }
        return string.Join(newline,lines);
    }

    // Undo only our membership changes, retaining unrelated later toggles.
    internal static string Restore(string original,string applied,string current){
        var before=new ReShadeAddons(original);
        var after=new ReShadeAddons(applied);
        var live=new ReShadeAddons(current);
        var added=after.disabled.Except(before.disabled).ToArray();
        var removed=before.disabled.Except(after.disabled).ToArray();
        if(added.Length+removed.Length==0)return current;
        live.disabled.RemoveAll(x=>added.Contains(x));
        foreach(var item in removed)
            if(!live.disabled.Contains(item))live.disabled.Add(item);
        if(live.disabled.Count==0&&before.key<0){
            if(live.key>=0)live.lines.RemoveAt(live.key);
            if(before.section<0&&live.section>=0&&live.lines.Skip(live.section+1).All(string.IsNullOrWhiteSpace))
                live.lines.RemoveAt(live.section);
            return string.Join(live.newline,live.lines);
        }
        return live.Render();
    }
}
