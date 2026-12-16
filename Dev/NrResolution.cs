using System.Globalization;
namespace FramePerfect;

internal sealed class NrResolution
{
    internal static readonly int[] Steps=[100,75,67,58,50];
    internal string Work="",Input="",Output="",Time="";
    internal int? Order;
    internal string OrderTime="";
    internal static string Name(int order)=>order switch{
        0=>"先超分，再 NR",1=>"先 NR，再超分",2=>"最终呈现时处理",_=>$"运行库模式 {order}"
    };
    internal float? Cost;
    internal bool? Enabled;
    private static string Field(string line,string marker){
        int i=line.IndexOf(marker,StringComparison.Ordinal);
        if(i<0)return "";
        var tail=line.AsSpan(i+marker.Length).TrimStart();
        int end=tail.IndexOf(' ');
        return (end<0?tail:tail[..end]).ToString();
    }
    private static string Size(string value){
        int x=value.IndexOf('x');
        return x>0&&int.TryParse(value.AsSpan(0,x),out int w)&&int.TryParse(value.AsSpan(x+1),out int h)
            &&w is >0 and <=32768&&h is >0 and <=32768?$"{w}×{h}":"";
    }
    internal void Observe(string line){
        if(!line.Contains("DLSS5 Generic:",StringComparison.Ordinal))return;
        if(line.Contains("NR-VERDICT v3 state=OFF ")){
            Enabled=false;
            Cost=null;
        }else if(line.Contains("NR effective settings:")){
            int? next=Field(line," path=") switch{"before" or "pre-SR"=>1,"after"=>0,"present"=>2,_=>null};
            if(Order!=null&&next!=Order){Work=Time="";Cost=null;}
            Order=next;
            OrderTime=line[..8];
            Enabled=Field(line,"enabled=") switch{"0"=>false,"1"=>true,_=>null};
            if(Enabled==false)Cost=null;
        }else if(line.Contains("frame contract path=")){
            string input=Size(Field(line," in=")),output=Size(Field(line," out="));
            if(input!=""&&output!=""){Input=input;Output=output;}
        }else if(line.Contains("NR working resolution")){
            var size=Size(Field(line,"evaluation:"));
            if(size=="")size=Size(Field(line," -> ").TrimEnd(';',')',',','.'));
            Work=size;
            Time=line[..8];
            Cost=null;
            Enabled=true;
        }else if(Enabled!=false&&float.TryParse(Field(line,"NR cost: gpu_ms="),NumberStyles.Float,
                 CultureInfo.InvariantCulture,out float ms)&&float.IsFinite(ms)&&ms>0)Cost=ms;
    }
    internal static NrResolution Read(string path){
        var sample=new NrResolution();
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        file.Position=Math.Max(0,file.Length-262144);
        using var reader=new StreamReader(file);
        if(file.Position!=0)reader.ReadLine();
        while(reader.ReadLine() is {} line)sample.Observe(line);
        return sample;
    }
}
