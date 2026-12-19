using System.Globalization;

namespace FramePerfect;

internal static class NrPreset
{
    // Both 310.9.16 variants use preset 1 for the original 310.8 model.
    internal static Dictionary<string,float> Classic()
        => new(StringComparer.Ordinal){
            ["NRPreset"]=1, ["NRStyle"]=0, ["NRCodecMode"]=0,
            ["NRSourceEncoding"]=2, ["NRLinearUnitNits"]=80, ["NRPaperWhiteScale"]=1,
            ["NRNeuralFloorGuard"]=0, ["NRDisplayPedestal"]=3,
            ["NRHookPoint"]=0, ["NRFollowInputRes"]=0, ["NRResolutionScale"]=1
        };

    internal static string Export(IEnumerable<(string Key,float Value)> settings)
        => "[SodiumNR]\n"+string.Join("\n",settings.Select(x=>
            FormattableString.Invariant($"{x.Key}={x.Value:R}")));

    internal static bool Routing(string key)=>key is "NRHookPoint" or "NRFollowInputRes" or "NRResolutionScale";

    // Import numeric controls only. Never apply a library path, hotkey, enable
    // switch or other process setting from a shared ReShade.ini.
    internal static Dictionary<string,float> Parse(string text,
        IEnumerable<(string Key,float Low,float High,bool Integral)> allowed)
    {
        if(text.Length>1024*1024)throw new InvalidDataException();
        var bounds=allowed.ToDictionary(x=>x.Key,StringComparer.Ordinal);
        var result=new Dictionary<string,float>(StringComparer.Ordinal);
        bool read=true, sodium=false;
        foreach(var raw in text.Split('\n')){
            var line=raw.Trim().TrimStart('\uFEFF');
            if(line.StartsWith('[')){
                sodium=line=="[SodiumNR]";
                read=sodium || line=="[RenoDX.DLSS5]";
                continue;
            }
            int split=line.IndexOf('=');
            if(!read || split<=0 || !bounds.TryGetValue(line[..split].Trim(),out var row))continue;
            if(!sodium && Routing(row.Key))continue;
            if(!float.TryParse(line.AsSpan(split+1),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)
                || !float.IsFinite(value) || value<row.Low || value>row.High || (row.Integral && value!=MathF.Truncate(value)))
                throw new InvalidDataException(row.Key);
            if(!result.TryAdd(row.Key,value))throw new InvalidDataException(row.Key);
        }
        if(result.Keys.Count(Routing) is 1 or 2)throw new InvalidDataException("NR routing");
        return result;
    }
}
