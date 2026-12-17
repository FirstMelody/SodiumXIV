using System.Globalization;

namespace FramePerfect;

internal static class NrPreset
{
    // Import numeric controls only. Never apply a library path, hotkey, enable
    // switch or other process setting from a shared ReShade.ini.
    internal static Dictionary<string,float> Parse(string text,
        IEnumerable<(string Key,float Low,float High,bool Integral)> allowed)
    {
        if(text.Length>1024*1024)throw new InvalidDataException();
        var bounds=allowed.ToDictionary(x=>x.Key,StringComparer.Ordinal);
        var result=new Dictionary<string,float>(StringComparer.Ordinal);
        bool read=true;
        foreach(var raw in text.Split('\n')){
            var line=raw.Trim().TrimStart('\uFEFF');
            if(line.StartsWith('[')){
                read=line is "[SodiumNR]" or "[RenoDX.DLSS5]";
                continue;
            }
            int split=line.IndexOf('=');
            if(!read || split<=0 || !bounds.TryGetValue(line[..split].Trim(),out var row))continue;
            if(!float.TryParse(line.AsSpan(split+1),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)
                || !float.IsFinite(value) || value<row.Low || value>row.High || (row.Integral && value!=MathF.Truncate(value)))
                throw new InvalidDataException(row.Key);
            result[row.Key]=value;
        }
        return result;
    }
}
