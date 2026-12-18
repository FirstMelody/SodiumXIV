using FramePerfect;
using System.Reflection;

var notice = new CleanWindowCompat();
void Check(Version? loaded, bool needsUpdate, bool notify)
{
    if (notice.Refresh(loaded) != notify || notice.NeedsUpdate != needsUpdate || notice.LoadedVersion != loaded)
        throw new InvalidOperationException($"Unexpected CleanWindow state for {loaded}");
}

Check(null, false, false);
Check(new(1,0,0,2), true, true);
Check(new(1,0,0,2), true, false); // Another plugin changed.
Check(new(1,0,0,3), false, false);
Check(new(1,0,0,4), false, false);
Check(new(1,0,1), false, false);
Check(new(1,0,0,1), true, true);
Check(null, false, false);
Check(new(1,0,0,1), true, true);
Check(null, false, false);
Console.WriteLine("PASS: CleanWindow version boundary, reload and notification deduplication");

if (args.Length > 0)
{
    if (args.Length != 2) throw new ArgumentException("Expected old and fixed CleanWindow DLLs");
    var old = AssemblyName.GetAssemblyName(args[0]).Version;
    var fixedBuild = AssemblyName.GetAssemblyName(args[1]).Version;
    Check(old, true, true);
    Check(fixedBuild, false, false);
    Console.WriteLine($"PASS: CleanWindow DLLs {old} -> {fixedBuild}");
}
