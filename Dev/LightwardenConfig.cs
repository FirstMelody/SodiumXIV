using System.Text.Json;
using System.Text.Json.Nodes;

namespace FramePerfect;

internal static class LightwardenConfig
{
    // Keep the upstream first-run preset for new installs. Never create a partial Dalamud config.
    internal static readonly Dictionary<string,bool> Options=new(){
        ["DlssControls"]=false,["DlssJitterMatch"]=false,["FsrOn"]=false,
        ["HdrOwn"]=false,["HdrDeepBackBuffer"]=false,["HdrOutput"]=false,
        ["PostBeforeUi"]=true,["PostKeepAlpha"]=true
    };

    internal static string Profile(string json,out string warning)
    {
        var profile=JsonNode.Parse(json)?.AsObject()??throw new InvalidDataException("Lightwarden 配置无效");
        if(profile["$type"]?.GetValue<string>()?.Split(',')[0]!="Lightwarden.Configuration")
            throw new InvalidDataException("无法识别 Lightwarden 配置，已保留原文件");
        var issues=new HashSet<string>();
        foreach(var (name,want) in Options){
            if(profile[name] is not {} node||node.GetValue<bool>()==want)continue;
            issues.Add(name.StartsWith("Post")?"请开启 UI 前特效与保留 Alpha":
                name.StartsWith("Hdr")?"请关闭 Lightwarden HDR 及高精度后备缓冲":"请将 Lightwarden 超分设为游戏默认，并关闭抖动接管");
            profile[name]=want;
        }
        warning=string.Join("。",issues);
        return issues.Count==0?json:profile.ToJsonString(new JsonSerializerOptions{WriteIndented=true});
    }
}
