namespace FramePerfect;

// Only BCL values cross the collectible plugin assembly boundary.
internal static class NrIdentity
{
    // Only select a provider already installed beside the game. Never load a DLL here.
    internal static string Detect(string game)
    {
        try
        {
            string FileAt(string name)=>Path.Combine(game,name);
            string marker=FileAt("SodiumNR.profile");
            string profile=File.Exists(marker)?File.ReadAllText(marker).Trim():"";
            if(profile is "fp16" or "native")return profile;
            if(!File.Exists(FileAt("renodx-dlss5.addon64")) ||
               !File.Exists(FileAt("nvngx_dlssnr.dll")) ||
               File.Exists(FileAt("dlss5-dx11-bridge.addon64")) ||
               File.Exists(FileAt("dlss5-bridge.addon64")))return "";
            bool section=false,enabled=false,native=false;
            foreach(var raw in File.ReadLines(FileAt("ReShade.ini"))){
                string line=raw.Trim();
                if(line.StartsWith('[')){
                    section=line.Equals("[RenoDX.DLSS5]",StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if(!section)continue;
                int i=line.IndexOf('=');
                if(i<1)continue;
                string key=line[..i].Trim(),value=line[(i+1)..].Trim();
                if(key.Equals("NeuralUplift",StringComparison.OrdinalIgnoreCase))enabled=value=="1";
                if(key.Equals("DX11Source",StringComparison.OrdinalIgnoreCase))
                    native=value.Equals("native",StringComparison.OrdinalIgnoreCase);
            }
            return enabled&&native?"auto":"";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return "";}
    }

    internal static bool Matches((string Profile,nint Provider,nint Runtime) previous,
        string profile,nint provider,nint runtime) =>
        profile is "native" or "fp16" or "auto" && provider!=0 && runtime!=0 &&
        previous==(profile,provider,runtime);
}
