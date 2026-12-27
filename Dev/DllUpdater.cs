using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FramePerfect;

// Derived from Lucas / FramePerfect 5e412fb. Local development build.
internal sealed partial class DllUpdater
{
    internal const string DllName = "nvngx_dlss.dll";
    internal readonly string Root;
    private int busy;
    public bool Busy => Volatile.Read(ref busy) != 0;
    public volatile string State = "";
    public string LatestVersion { get; private set; } = "";
    public long LatestSize { get; private set; }
    internal volatile bool Offline;
    private string LatestSha = "", LatestUrl = "";
    private const string Repo = "NVIDIA/DLSS";
    private const string RepoPath = "lib/Windows_x86_64/rel/nvngx_dlss.dll";
    private static readonly HttpClient Http = CreateClient();

    public DllUpdater(string root) => Root = root;
    public string PathFor(string v)
    {
        if (!Version.TryParse(v, out var number) || number.ToString() != v)
            throw new InvalidDataException("版本号无效");
        return Path.Combine(Root, v, DllName);
    }

    internal const string Compatible="310.9.16";
    private static readonly Version CompatibleVersion=Version.Parse(Compatible);
    private const string CompatibleHash="D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E";
    internal static bool NeedsUpgrade(string current,string target)=>
        Version.TryParse(current,out var installed)&&Version.TryParse(target,out var next)&&next>installed;

    internal static (string Status,string? Update) VersionInfo(string installed,string latest,bool offline)
    {
        if(!Version.TryParse(installed,out var current))return ("未检测到",null);
        Version.TryParse(latest,out var available);
        var target=available>CompatibleVersion?available:CompatibleVersion;
        var update=target>current?target.ToString():null;
        if(offline)return ("离线清单",update);
        if(available==null)return ("待检查",update);
        if(update!=null)return ("有更新",update);
        return (current>available?"本地版本较新":"已是最新",null);
    }

    public void Fetch()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) return;
        State="";
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                await CheckCore(timeout.Token);
            }
            catch (Exception e) { State = "操作失败 · " + e.Message; }
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    private async Task CheckCore(CancellationToken ct)
    {
        var (release,offline)=await GitHubMetadata.Get(Http,Root,Repo,ct);
        var asset=release.Files[DllName];
        LatestSha=asset.Sha;
        LatestSize=asset.Size;
        LatestUrl=$"https://raw.githubusercontent.com/{Repo}/{release.Tag}/{RepoPath}";
        LatestVersion=release.Tag.TrimStart('v');
        Offline=offline;
    }

    internal async Task<string> Download(string version)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct=timeout.Token;
        bool pinned=version==Compatible;
        if(!pinned&&version!=LatestVersion)throw new InvalidOperationException("请先检查 DLSS 更新");
        string url=pinned?$"https://raw.githubusercontent.com/{Repo}/9981c6350dc58c0ce21f024fd65e31e851c31689/{RepoPath}":LatestUrl;
        long size=pinned?58956912:LatestSize;
        string blob=pinned?"23c4672e4a31ef303e8f98ff4f0d146bd1718ccf":LatestSha;
        var target=PathFor(version);
        bool Matches(string path)=>new FileInfo(path).Length==size&&
            string.Equals(RuntimeManager.Bundle.Blob(path,ct),blob,StringComparison.OrdinalIgnoreCase)&&
            (!pinned||LocalRuntime.Hash(path)==CompatibleHash);
        if(File.Exists(target)&&Matches(target))return target;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            // 1. download (same folder, so the final rename is atomic)
            this.State = "正在下载...";
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (done > size + 1)
                        throw new InvalidOperationException("download is larger than GitHub reported");
                    this.State = $"正在下载 {done / 1048576.0:0} / {size / 1048576.0:0} MB...";
                }
            }

            // 2. verify: size + git blob hash, NVIDIA signature, version
            this.State = "正在验证签名和文件哈希…";
            if(!Matches(temp))throw new InvalidDataException("DLSS 文件大小或哈希不匹配");
            var signer=VerifySignature(temp);
            if(FileVersion(temp)!=version)throw new InvalidDataException("DLSS 版本不符");
            File.Move(temp,target,true);
            State=$"已校验 {version}（{signer}）";
            return target;
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // best effort
                }
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    internal static HttpClient CreateClient()
    {
        var c = new HttpClient() { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("SodiumXIV-Dalamud-plugin");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    internal static string FileVersion(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Check Authenticode trust and the expected hardware vendor.</summary>
    internal static unsafe string VerifySignature(string path, bool presentMon = false, bool intel = false)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        fixed (char* p = path)
        {
            var file = new WintrustFileInfo { CbStruct = (uint)sizeof(WintrustFileInfo), FilePath = p };
            var data = new WintrustData
            {
                CbStruct = (uint)sizeof(WintrustData),
                UiChoice = 2, // WTD_UI_NONE
                RevocationChecks = 0, // WTD_REVOKE_NONE
                UnionChoice = 1, // WTD_CHOICE_FILE
                File = &file,
                StateAction = 0,
                ProvFlags = 0x1000, // cache-only URL retrieval during startup
            };
            var hr = WinVerifyTrust(-1, &action, &data);
            if (hr != 0)
                throw new InvalidOperationException($"signature check failed (WinVerifyTrust 0x{hr:X8})");
        }

#pragma warning disable SYSLIB0057 // no replacement exists for reading an Authenticode signer
        using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
        var subject = cert.Subject;
        if (intel)
        {
            if (!subject.Contains("O=Intel Corporation,", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Intel 签名不匹配");
            return "Intel Corporation";
        }
        if (presentMon)
        {
            if (!subject.Contains("O=Advanced Micro Devices,", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("运行库签名不属于 AMD");
            return "Advanced Micro Devices";
        }
        if (!subject.Contains("O=NVIDIA Corporation,", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"not signed by NVIDIA: {subject}");
        return "NVIDIA Corporation";
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WintrustFileInfo
    {
        public uint CbStruct;
        public char* FilePath;
        public nint File;
        public Guid* KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WintrustData
    {
        public uint CbStruct;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public WintrustFileInfo* File;
        public uint StateAction;
        public nint StateData;
        public char* UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }

    [LibraryImport("wintrust.dll")]
    private static unsafe partial int WinVerifyTrust(nint hwnd, Guid* action, WintrustData* data);
}
