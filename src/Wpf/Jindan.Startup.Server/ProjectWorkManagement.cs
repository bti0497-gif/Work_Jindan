using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;

namespace Jindan.Startup.Server;

internal sealed partial class ProjectWorkspace
{
    public IWorkManagement Management=>this;
    public string CurrentProcessProject=>choice.Id;
    public string DraftDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Deojon","Jindan","work-management",user,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.Server.ProjectId+"|"+choice.Id))));
    public async Task<ManagementList> ReadAsync(CancellationToken ct){
        RequireSession();
        var path=Path.Combine(DraftDirectory,"list.json");
        try{
            var snapshot=await server.ManagedListAsync(ct);RequireSession();
            if(choice.Id!=manifest.Server.ScopeProjectId){
                snapshot=snapshot with {Projects=snapshot.Projects.Select(p=>p.Id==choice.Id?p with{ProcessScope=manifest.Server.ScopeProjectId}:p).ToArray()};
            }
            Directory.CreateDirectory(DraftDirectory);var temp=path+"."+Guid.NewGuid().ToString("N");
            try{await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(snapshot),ct);File.Move(temp,path,true);}
            finally{File.Delete(temp);}
            return snapshot;
        }catch(CloudConnectionException error) when((error.Message is "CLOUD_REQUEST_FAILED" or "CLOUD_RETRY_LATER") && File.Exists(path)){
            RequireSession();return (JsonSerializer.Deserialize<ManagementList>(await File.ReadAllBytesAsync(path,ct))??throw new InvalidDataException()) with{FromCache=true};
        }
    }
    public async Task SaveAsync(IReadOnlyList<WorkChange> changes,CancellationToken ct){
        RequireSession();await server.SaveManagedAsync(changes,ct);
        foreach(var c in changes.Where(x=>x.Kind==WorkKind.Project && x.Id==Project.Id)){
            if(c.Action==WorkAction.Edit){
                Project.Fields["title"]=c.Title.Trim();Project.Fields["startDate"]=c.Start;Project.Fields["endDate"]=c.End;Project.Fields["content"]=c.Content;
            }
            if(c.Action==WorkAction.Delete)Project.Fields["deleted"]="true";
        }
    }
}
