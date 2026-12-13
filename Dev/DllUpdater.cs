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
    private string LatestTag = "", LatestSha = "", LatestUrl = "";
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

    public void Fetch(bool install)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                await CheckCore(timeout.Token);
                if (install && !File.Exists(PathFor(LatestVersion)))
                    await InstallCore(timeout.Token);
            }
            catch (Exception e) { State = "操作失败 · " + e.Message; }
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    private async Task CheckCore(CancellationToken ct)
    {
        this.State = "正在查询 NVIDIA 官方版本…";
        using (var rel = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct)))
            this.LatestTag = rel.RootElement.GetProperty("tag_name").GetString() ?? string.Empty;
        if (string.IsNullOrEmpty(this.LatestTag))
            throw new InvalidOperationException("no release tag");

        using (var file = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/contents/{RepoPath}?ref={Uri.EscapeDataString(this.LatestTag)}", ct)))
        {
            var root = file.RootElement;
            this.LatestSha = root.GetProperty("sha").GetString() ?? string.Empty;
            this.LatestSize = root.GetProperty("size").GetInt64();
            this.LatestUrl = root.GetProperty("download_url").GetString() ?? string.Empty;
        }

        if (!this.LatestUrl.StartsWith("https://raw.githubusercontent.com/NVIDIA/DLSS/", StringComparison.Ordinal) || this.LatestSha.Length != 40 || this.LatestSize < 1_000_000)
            throw new InvalidOperationException($"unexpected file info from GitHub ({this.LatestUrl}, {this.LatestSize} bytes)");

        this.LatestVersion = this.LatestTag.TrimStart('v', 'V');
        State = File.Exists(PathFor(LatestVersion)) ? $"最新版本 {LatestVersion} 已缓存" : $"可下载 {LatestVersion}（{LatestSize / 1048576.0:0.0} MB）";
    }

    private async Task InstallCore(CancellationToken ct)
    {
        var target = PathFor(LatestVersion);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            // 1. download (same folder, so the final rename is atomic)
            this.State = "正在下载...";
            using (var resp = await Http.GetAsync(this.LatestUrl, HttpCompletionOption.ResponseHeadersRead, ct))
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
                    if (done > this.LatestSize + 1)
                        throw new InvalidOperationException("download is larger than GitHub reported");
                    this.State = $"正在下载 {done / 1048576.0:0} / {this.LatestSize / 1048576.0:0} MB...";
                }
            }

            // 2. verify: size + git blob hash, NVIDIA signature, version
            this.State = "正在验证签名和文件哈希…";
            var bytes = await File.ReadAllBytesAsync(temp, ct);
            if (bytes.LongLength != this.LatestSize)
                throw new InvalidOperationException($"size mismatch: got {bytes.LongLength}, expected {this.LatestSize}");
            var sha = GitBlobSha1(bytes);
            if (!string.Equals(sha, this.LatestSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"hash mismatch: got {sha}, expected {this.LatestSha}");
            var signer = VerifySignature(temp);
            var version = FileVersion(temp);
            if (!SameOrNewer(version, this.LatestVersion) || !SameOrNewer(this.LatestVersion, version))
                throw new InvalidOperationException($"file version {version} doesn't match release {this.LatestVersion}");

            File.Move(temp, target);
            State = $"已缓存 {version}（{signer}）。请选择该版本后重启游戏。";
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

    /// <summary>True when <paramref name="have"/> is the same as or newer than <paramref name="want"/>.</summary>
    private static bool SameOrNewer(string have, string want)
    {
        if (!Version.TryParse(Pad(have), out var h) || !Version.TryParse(Pad(want), out var w))
            return false;
        return h >= w;

        static string Pad(string s) => s.Split('.').Length == 1 ? s + ".0" : s;
    }

    /// <summary>Git's blob id: SHA-1 over "blob &lt;size&gt;\0" + content (what the GitHub contents API reports as sha).</summary>
    private static string GitBlobSha1(byte[] content)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha.AppendData(Encoding.ASCII.GetBytes($"blob {content.LongLength}\0"));
        sha.AppendData(content);
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>WinVerifyTrust on the file, then checks that the Authenticode signer is NVIDIA. Returns the signer subject.</summary>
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
                throw new InvalidDataException("PresentMon 签名不属于 AMD");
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
