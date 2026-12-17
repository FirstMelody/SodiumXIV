using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FramePerfect;

internal static class ReShadeSettings
{
    internal static void Apply(string game,string backup)
    {
        string path=Path.Combine(game,"ReShade.ini");
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("不支持链接配置");
        var encoding=new UTF8Encoding(false,true);
        var data=File.ReadAllBytes(path);
        string old=encoding.GetString(data).TrimStart('\uFEFF');
        string next=ReShade(old);
        if(old==next)return;
        Directory.CreateDirectory(backup);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,next,encoding);
            File.Copy(path,Path.Combine(backup,"ReShade.ini"));
            if(!data.SequenceEqual(File.ReadAllBytes(path)))throw new IOException("配置已更改，请重试");
            File.Replace(temp,path,null);
        }finally{if(File.Exists(temp))File.Delete(temp);}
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
