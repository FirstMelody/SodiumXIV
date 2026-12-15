using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FramePerfect;

// This release is pinned down to the byte. Extract data only, never load its DLL.
internal sealed class XeMfgPrograms(string root)
{
    private const string ArchiveHash="004A22747FD00AA0EA906B5D9A6F2F7EF35578631B7F3849DA73CBA811CD1222";
    private const string DataHash="7B27A369C77B29A460B5D59D97B32B2DAD621CDAA77F32F2E0946846D23805E3";
    private const string Url="https://github.com/dashdogy/MFG-Unlocker/releases/download/v1.7.3/MFGUnlocker-v1.7.3.zip";
    private static string Digest(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private string Data=>Path.Combine(root,"programs.dat");
    internal volatile bool Installed=File.Exists(Path.Combine(root,"programs.dat"));
    internal volatile string Status="";
    private Task? install;
    internal bool Busy=>install is {IsCompleted:false};

    internal void Install(){
        if(Busy)return;
        Status="正在下载多帧模型数据…";
        install=Task.Run(async ()=>{
            try{
                using var client=DllUpdater.CreateClient();
                client.MaxResponseContentBufferSize=5365303;
                var data=Extract(await client.GetByteArrayAsync(Url));
                Directory.CreateDirectory(root);
                string temp=Data+"."+Guid.NewGuid().ToString("N");
                try{
                    await File.WriteAllBytesAsync(temp,data);
                    File.Move(temp,Data,true);
                }finally{File.Delete(temp);}
                Installed=true;
                Status="模型已就绪，点击应用启用";
            }catch(Exception ex){Status="模型安装失败 · "+ex.Message;}
        });
    }

    internal static byte[] Extract(byte[] archive){
        if(Digest(archive)!=ArchiveHash)throw new InvalidDataException("XeMFG 压缩包校验失败");
        using var zip=new ZipArchive(new MemoryStream(archive));
        var entry=zip.GetEntry("MFGUnlocker.dll");
        if(entry?.Length!=15880704)throw new InvalidDataException("XeMFG 资源大小异常");
        byte[] image=new byte[entry.Length];
        using(var stream=entry.Open())stream.ReadExactly(image);
        // 54 keys share 30 unique DXIL resources. Keep keys in manifest order.
        var blobs=new Dictionary<string,ReadOnlyMemory<byte>>();
        for(int i=0;i<=image.Length-32;i++){
            if(!image.AsSpan(i,4).SequenceEqual("DXBC"u8))continue;
            int size=BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(i+24));
            if(size is >=32 and <=1000000&&size<=image.Length-i)
                blobs[Digest(image.AsSpan(i,size))]=image.AsMemory(i,size);
        }
        using var output=new MemoryStream();
        using var manifest=new StringReader(Encoding.ASCII.GetString(image,9086928,4825));
        for(int i=0;i<54;i++){
            var row=manifest.ReadLine()!.Split('\t');
            output.Write(Encoding.ASCII.GetBytes(row[0]));
            output.WriteByte(0);
            output.Write(blobs[row[1].ToUpperInvariant()].Span);
        }
        var data=output.ToArray();
        if(Digest(data)!=DataHash)throw new InvalidDataException("XeMFG 模型校验失败");
        return data;
    }

    internal string Prepare(string intel){
        if(!Installed||new FileInfo(Data).Length!=1379993||Digest(File.ReadAllBytes(Data))!=DataHash){
            Installed=false;
            throw new IOException("请安装 XeMFG 模型");
        }
        foreach(var (name,hash) in new[]{("libxess_fg.dll",RuntimeManager.XeFgHash),("libxell.dll",RuntimeManager.XeLlHash)}){
            string source=Path.Combine(intel,name),copy=Path.Combine(root,name);
            using var input=File.OpenRead(source);
            if(Convert.ToHexString(SHA256.HashData(input))!=hash)throw new IOException("请安装 Intel 兼容版运行库");
            if(!File.Exists(copy))File.Copy(source,copy);
            using var check=File.OpenRead(copy);
            if(Convert.ToHexString(SHA256.HashData(check))!=hash)throw new IOException("XeMFG 独立运行库校验失败");
        }
        return Path.Combine(root,"libxess_fg.dll");
    }
}
