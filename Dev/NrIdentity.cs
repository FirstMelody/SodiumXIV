namespace FramePerfect;

// Only BCL values cross the collectible plugin assembly boundary.
internal static class NrIdentity
{
    internal static bool Matches((string Profile,nint Provider,nint Runtime) previous,
        string profile,nint provider,nint runtime) =>
        profile is "native" or "fp16" && provider!=0 && runtime!=0 &&
        previous==(profile,provider,runtime);
}
