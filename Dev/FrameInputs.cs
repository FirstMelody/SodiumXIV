using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
namespace FramePerfect;

internal static unsafe class FrameInputs
{
    // Snapshot metadata only. A present backbuffer may already contain the HUD.
    internal static string Read()
    {
        var rt = RenderTargetManager.Instance();
        if (rt == null) return "等待游戏渲染资源";
        // FFXIV's TextureFormat can still say B8G8R8X8 after a wrapper has
        // changed DXGI buffer zero to RGB10. ColorReport records the latter.
        return $"游戏纹理（内部格式） · 后缓冲 {Describe(rt->SwapChainBackBuffer)} · 深度 {Describe(rt->DepthStencil)} · 运动矢量 {Describe(rt->Velocity)}";
    }

    private static string Describe(Texture* value)
    {
        if (value == null) return "未提供";
        var width=value->ActualWidth;
        var height=value->ActualHeight;
        if(width is 0 or >16384 || height is 0 or >16384) return "尺寸未知";
        return $"{width}×{height} {value->TextureFormat}";
    }
}
