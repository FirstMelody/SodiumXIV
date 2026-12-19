namespace FramePerfect;

public sealed partial class Plugin
{
    private RuntimeCatalog catalog;
    private Task<RuntimeCatalog>? catalogCheck;
    private bool catalogChecked;

    private void CheckCatalog(){
        if(catalogCheck!=null||nrInstalling||lwRunning||shuttingDown!=0)return;
        catalogChecked=true;
        var previous=catalog;
        string root=cache.Root;
        var ct=reportCancel.Token;
        catalogCheck=Task.Run(async ()=>{
            using var client=DllUpdater.CreateClient();
            var (index,_)=await GitHubMetadata.Index(client,root,ct);
            return RuntimeCatalog.Read(index,previous);
        },ct);
    }

    private void PollCatalog(){
        if(catalogCheck is not {IsCompleted:true} task||nrInstalling||lwRunning||scan!=null)return;
        catalogCheck=null;
        if(!task.IsCompletedSuccessfully){
            if(task.Exception is {} error)Write("保留本地运行库清单 · "+error.GetBaseException().Message);
            return;
        }
        var next=task.Result;
        if(next.Nr!=catalog.Nr){
            acceptNr=confirmNrRepair=keepLegacyNr=false;
            refreshNr=true;
        }
        if(next.Light!=catalog.Light){
            lwSetup=new(AppContextGameDir(),qualityDir,release:next.Light);
            lwStatus=null;
            lwManagement=null;
            lwAction=null;
            lwConfirm=null;
            lwUpgrade=null;
            lightVerified=false;
            scanRequested=true;
        }
        catalog=next;
    }
}
