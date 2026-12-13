using System.IO;

namespace FramePerfect;

// Native bridges are loaded from the plugin config folder so they survive plugin updates.
// A packaged build ships them next to the DLL; copy them over once (or when the bridge hash changes).
internal static class NativeAssets
{
    private static readonly string[] Folders = ["FSR", "XeSS"];

    internal static void Ensure(string configDir, string pluginDir, Action<string> log)
    {
        foreach (var folder in Folders)
        {
            var source = Path.Combine(pluginDir, folder);
            var target = Path.Combine(configDir, folder);
            if (Ready(target, source, folder)) continue;
            if (!Directory.Exists(source)) continue;
            try
            {
                Directory.CreateDirectory(target);
                foreach (var file in Directory.GetFiles(source))
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
                if (!Ready(target, source, folder)) throw new InvalidDataException($"{folder} 桥接文件不完整");
                log($"已部署 {folder} 桥接文件到 {target}");
            }
            catch (Exception e) { log($"{folder} 桥接文件部署失败 · {e.Message}"); }
        }
    }

    private static bool Ready(string target, string source, string folder)
    {
        try
        {
            var bridge = Path.Combine(target, "bridge.sha256");
            if (!File.Exists(bridge)) return false;
            var hash = File.ReadAllText(bridge).Trim();
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) return false;
            if (!File.Exists(Path.Combine(target, hash + ".dll"))) return false;
            var runtime = folder == "FSR" ? "amd_fidelityfx_framegeneration_dx12.dll" : "libxess.dll";
            if (!File.Exists(Path.Combine(target, runtime))) return false;
            if(folder=="FSR" && File.Exists(Path.Combine(source,runtime)) &&
                System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(target,runtime)).FileVersion!="4.0.2.4555")return false;
            if(folder=="XeSS" && (!File.Exists(Path.Combine(target,"libxell.dll")) ||
                !File.Exists(Path.Combine(target,"libxess_fg.dll"))))return false;
            var shipped = Path.Combine(source, "bridge.sha256");
            return !File.Exists(shipped) || string.Equals(File.ReadAllText(shipped).Trim(), hash, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
