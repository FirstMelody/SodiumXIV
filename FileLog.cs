using System.Text;
using System.Threading.Channels;

namespace FramePerfect;

// Producers never wait on storage. Limit queued records if a driver repeatedly reports errors.
internal sealed class FileLog : IDisposable
{
    private readonly Channel<(DateTime time,string level,string message)> queue =
        Channel.CreateBounded<(DateTime,string,string)>(new BoundedChannelOptions(2048){
            SingleReader=true,FullMode=BoundedChannelFullMode.Wait
        });
    private readonly Task pump;
    private int dropped;
    internal string FilePath { get; }
    internal string? Failure { get; private set; }

    private readonly long limit;
    internal FileLog(string directory,long limit=4*1024*1024)
    {
        this.limit=limit;
        FilePath=Path.Combine(directory,"startup.log");
        pump=Task.Run(Drain);
    }

    internal void Info(string line)=>Add("INF",line);
    internal void Warn(string line)=>Add("WRN",line);
    internal void Error(string line)=>Add("ERR",line);
    internal void Enqueue(string line)=>Add("RT",line);

    private void Add(string level,string line)
    {
        if(!queue.Writer.TryWrite((DateTime.Now,level,line)))Interlocked.Increment(ref dropped);
    }

    private async Task Drain()
    {
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            bool more=true;
            while(more){
                Rotate();
                using var file=new FileStream(FilePath,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
                using var writer=new StreamWriter(file,new UTF8Encoding(false));
                // A failed move keeps appending and waits for another interval.
                long next=file.Position<=limit?limit:file.Position+limit;
                while(more=await queue.Reader.WaitToReadAsync().ConfigureAwait(false)){
                    for(int n=0;n<256&&queue.Reader.TryRead(out var item);n++){
                        writer.WriteLine($"{item.time:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] [{item.level}] {item.message}");
                        if(item.level=="ERR")Plugin.PluginLog?.Error(item.message);
                        else if(item.level=="WRN")Plugin.PluginLog?.Warning(item.message);
                    }
                    int lost=Interlocked.Exchange(ref dropped,0);
                    if(lost>0)writer.WriteLine($"[WRN] skipped {lost} records");
                    writer.Flush();
                    if(file.Position>next)break;
                }
            }
        }catch(Exception e){
            Failure=e.Message;
            queue.Writer.TryComplete();
        }
    }

    // Clients opened side by side share this file, so check its size again here.
    private void Rotate()
    {
        var info=new FileInfo(FilePath);
        if(!info.Exists||info.Length<=limit)return;
        try{File.Move(FilePath,FilePath+".old",true);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }

    public void Dispose()
    {
        queue.Writer.TryComplete();
        pump.Wait(500);
    }
}
