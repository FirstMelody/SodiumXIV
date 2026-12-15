using System;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace FramePerfect;

/// <summary>Small D3D11 helpers shared by the post-DLSS passes (sharpening, flash probe).</summary>
internal static unsafe class D3DUtil
{
    /// <summary>The game's Kernel::Texture* -> its ID3D11Resource (AddRef'd, caller releases). Same path the
    /// game uses in its DLSS evaluate: Texture+0x80 -> view* -> ID3D11View::GetResource.</summary>
    public static ID3D11Resource* ResolveResource(nint gameTexture)
    {
        if (gameTexture == 0)
            return null;
        var viewSlot = *(nint*)(gameTexture + 0x80);
        if (viewSlot == 0)
            return null;
        var view = *(ID3D11View**)viewSlot;
        if (view == null)
            return null;
        ID3D11Resource* res = null;
        view->GetResource(&res);
        return res;
    }

    /// <summary>Compiles cs_5_0 HLSL to bytecode. Needs no device, so it can run on a worker thread.</summary>
    public static byte[] CompileCompute(string hlsl)
    {
        ID3DBlob* code = null;
        ID3DBlob* errors = null;
        var src = Encoding.ASCII.GetBytes(hlsl);
        var entry = Encoding.ASCII.GetBytes("main\0");
        var target = Encoding.ASCII.GetBytes("cs_5_0\0");
        HRESULT hr;
        fixed (byte* pSrc = src)
        fixed (byte* pEntry = entry)
        fixed (byte* pTarget = target)
        {
            hr = D3DCompile(pSrc, (nuint)src.Length, null, null, null, (sbyte*)pEntry, (sbyte*)pTarget,
                            D3DCOMPILE.D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
        }

        try
        {
            if (FAILED(hr) || code == null)
            {
                var msg = errors != null ? new string((sbyte*)errors->GetBufferPointer(), 0, (int)errors->GetBufferSize()) : string.Empty;
                throw new InvalidOperationException($"shader compile failed 0x{hr.Value:X8}: {msg}");
            }

            var bytes = new byte[(int)code->GetBufferSize()];
            new ReadOnlySpan<byte>(code->GetBufferPointer(), bytes.Length).CopyTo(bytes);
            return bytes;
        }
        finally
        {
            if (code != null) code->Release();
            if (errors != null) errors->Release();
        }
    }

    public static ID3D11ComputeShader* CreateCompute(ID3D11Device* device, byte[] bytecode)
    {
        ID3D11ComputeShader* cs = null;
        fixed (byte* p = bytecode)
        {
            var hr = device->CreateComputeShader(p, (nuint)bytecode.Length, null, &cs);
            if (FAILED(hr))
                throw new InvalidOperationException($"CreateComputeShader failed 0x{hr.Value:X8}");
        }

        return cs;
    }

    public static ID3D11Buffer* CreateConstants(ID3D11Device* device, uint size)
    {
        var bd = new D3D11_BUFFER_DESC
        {
            ByteWidth = size,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
        };
        ID3D11Buffer* b = null;
        var hr = device->CreateBuffer(&bd, null, &b);
        if (FAILED(hr))
            throw new InvalidOperationException($"CreateBuffer(constants) failed 0x{hr.Value:X8}");
        return b;
    }
}
