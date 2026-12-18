namespace FramePerfect;

internal sealed class CleanWindowCompat
{
    // CleanWindow 1.0.0.3 filters secondary swap chains in its own Present detour.
    private static readonly Version FixedVersion = new(1,0,0,3);
    internal static readonly string Warning = $"请将 CleanWindow 更新至 {FixedVersion} 或更高版本，以免补帧时崩溃。";
    internal Version? LoadedVersion { get; private set; }
    internal bool NeedsUpdate => LoadedVersion is { } version && version < FixedVersion;

    internal bool Refresh(Version? loadedVersion)
    {
        bool warned = NeedsUpdate;
        LoadedVersion = loadedVersion;
        return NeedsUpdate && !warned;
    }
}
