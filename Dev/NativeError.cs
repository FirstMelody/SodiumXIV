namespace FramePerfect;

// Bridge failures use fixed numbers, one block per stage (STEP in Bridge.cpp and
// Xe.cpp). A log keeps its meaning after an update. Never renumber or reuse one.
internal static class NativeError
{
    internal static string Stage(int code)=>code is >-5000 or <=-5800?"":(-code/100) switch{
        50=>"打开输出",51=>"接收画面",52=>"提交画面",53=>"输出画面",54=>"生成补帧",55=>"合成界面",56=>"XeSS",57=>"FSR",_=>""
    };
    internal static string Describe(int code)=>Stage(code) is {Length:>0} stage?$"{stage} {code}":code.ToString();
}
