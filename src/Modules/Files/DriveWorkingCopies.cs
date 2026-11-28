using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jindan.Contracts;
using Jindan.Contracts.Cloud;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;

namespace Jindan.Modules.Files;

internal enum ConflictChoice { Later,Separate,Latest,Overwrite }
internal sealed class DriveWorkingCopies(IProjectWorkspace workspace,Action<string,string> changed,Func<DriveEntry,DriveFileState,ConflictChoice> conflict,Action<string>? reopen=null) : IDisposable
{
    internal sealed record Journal(DriveEntry Entry,string Name,string Revision,string Parent,string SavedHash,DateTimeOffset LastUsed){public string? EditorMarker {get;init;} public string[] Published {get;init;}=[];}
    sealed class Copy(string dir,FileStream lease,Journal journal,FileSystemWatcher watcher):IDisposable{
        public Journal Record=journal;
        public readonly string Directory=dir;
        public string FilePath=>Path.Combine(Directory,"content",Record.Name);
        public DateTimeOffset Due=DateTimeOffset.MinValue;
        public string Status="편집 중";
        public void Dispose(){watcher.Dispose();lease.Dispose();}
    }
    readonly Dictionary<string,Copy> active=new();
    readonly SemaphoreSlim gate=new(1);
    readonly string marker=Guid.NewGuid().ToString("N");
    readonly object times=new();
    string Root=>workspace.WorkCacheDirectory??throw new InvalidOperationException();
    static string Key(string id)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    internal IReadOnlyList<string> PublishedRevisions(string id){
        if(active.TryGetValue(id,out var copy))return copy.Record.Published;
        var dir=Path.Combine(Root,Key(id));return File.Exists(Path.Combine(dir,"journal.json"))?Read(dir).Published:[];
    }
    internal string Status(string id)=>active.TryGetValue(id,out var c)?c.Status:"";
    static async Task<string> Hash(Stream file,CancellationToken ct){file.Position=0;var hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(file,ct));file.Position=0;return hash;}
    static FileStream Input(string path){DriveBoundary.LocalPath(path);return new(path,FileMode.Open,FileAccess.Read,FileShare.Read);}
    static async Task<FileStream> StableReader(Copy c,CancellationToken ct){
        try{return Input(c.FilePath);}
        catch(IOException){
            // Office can leave a writer handle open across saves. Upload an immutable, verified snapshot.
            DriveBoundary.LocalPath(c.FilePath);
            var temp=Path.Combine(c.Directory,Guid.NewGuid().ToString("N")+".part");
            var snapshot=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,81920,FileOptions.DeleteOnClose|FileOptions.Asynchronous);
            try{
                static FileStream Shared(string path)=>new(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                await using(var open=Shared(c.FilePath))await open.CopyToAsync(snapshot,ct);
                await using var verify=Shared(c.FilePath);
                if(await Hash(snapshot,ct)!=await Hash(verify,ct))throw new IOException("Unstable working copy.");
                return snapshot;
            }catch{await snapshot.DisposeAsync();throw;}
        }
    }
    void State(Copy c,string value){if(c.Status!=value){c.Status=value;changed(c.Record.Entry.Id,value);}}
    static void Save(string dir,Journal journal){
        var path=Path.Combine(dir,"journal.json");var temp=path+".next";
        using(var output=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(output,journal);output.Flush(true);}
        File.Move(temp,path,true);
    }
    static Journal Read(string dir){
        var record=JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(Path.Combine(dir,"journal.json")))??throw new InvalidDataException();
        if(Key(record.Entry.Id)!=Path.GetFileName(dir) || ProjectFileNames.Validate(record.Name)!=Path.GetFileName(record.Name) ||
           record.SavedHash.Length!=64)throw new InvalidDataException();
        DriveBoundary.LocalPath(Path.Combine(dir,"content",record.Name));return record;
    }
    Copy Watch(string dir,FileStream lease,Journal record){
        var watcher=new FileSystemWatcher(Path.Combine(dir,"content")){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size};
        var c=new Copy(dir,lease,record,watcher);
        void Touch(string? name){if(string.Equals(name,record.Name,StringComparison.OrdinalIgnoreCase))lock(times)c.Due=DateTimeOffset.UtcNow.AddMilliseconds(850);}
        watcher.Changed+=(_,e)=>Touch(e.Name);watcher.Created+=(_,e)=>Touch(e.Name);watcher.Deleted+=(_,e)=>Touch(e.Name);
        watcher.Renamed+=(_,e)=>{Touch(e.Name);Touch(e.OldName);};
        watcher.Error+=(_,_)=>Touch(record.Name);
        active.Add(record.Entry.Id,c);watcher.EnableRaisingEvents=true;changed(record.Entry.Id,"편집 중");return c;
    }
    async Task<(string Hash,DriveFileState State)> Fetch(DriveEntry entry,string temp,CancellationToken ct){
        var before=await workspace.Editing.InspectAsync(entry.Id,ct);
        await using var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        await workspace.DownloadAsync(entry.Id,output,ct);output.Flush(true);
        var after=await workspace.Editing.InspectAsync(entry.Id,ct);
        if(before.Revision!=after.Revision)throw new CloudConnectionException("DRIVE_CONFLICT");
        return(await Hash(output,ct),after);
    }
    public async Task<string> Open(DriveEntry entry,string safeName,Action<string> other,CancellationToken ct){
        await gate.WaitAsync(ct);
        try{
            if(active.TryGetValue(entry.Id,out var current))return current.FilePath;
            var dir=Path.Combine(Root,Key(entry.Id));DriveBoundary.LocalPath(dir);
            Directory.CreateDirectory(Path.Combine(dir,"content"));
            var lease=new FileStream(Path.Combine(dir,"lease"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            try{
                Journal? record=File.Exists(Path.Combine(dir,"journal.json"))?Read(dir):null;
                var remote=await workspace.Editing.InspectAsync(entry.Id,ct);
                // The per-file lease proves the previous process has released this journal.
                var sessionMarker=Guid.TryParseExact(record?.EditorMarker,"N",out var previousMarker)?previousMarker.ToString("N"):marker;
                if(remote.OtherEditor(sessionMarker,DateTimeOffset.UtcNow))other(remote.Editor);
                var local=Path.Combine(dir,"content",record?.Name??safeName);bool clean=false;
                if(record!=null){await using var input=Input(local);clean=await Hash(input,ct)==record.SavedHash;}
                if(record==null || clean && remote.Revision!=record.Revision){
                    var tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".part");
                    try{
                        var update=await Fetch(entry,tmp,ct);
                        // A still-open Office window may have saved while the remote version downloaded.
                        if(record!=null){using var check=Input(local);clean=await Hash(check,ct)==record.SavedHash;}
                        if(record==null || clean){
                            if(record==null)File.Move(tmp,local);
                            else{
                                var previous=Path.Combine(dir,"previous-"+Guid.NewGuid().ToString("N")+".bak");
                                File.Replace(tmp,local,previous);
                                bool matches;using(var backup=Input(previous))matches=await Hash(backup,ct)==record.SavedHash;
                                if(matches)File.Delete(previous);
                            }
                            File.WriteAllText(local+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
                            record=new(entry,Path.GetFileName(local),update.State.Revision,update.State.Parent,update.Hash,DateTimeOffset.UtcNow);Save(dir,record);
                        }
                    }finally{File.Delete(tmp);}
                }
                record=record! with{EditorMarker=sessionMarker,LastUsed=DateTimeOffset.UtcNow};Save(dir,record);
                await workspace.Editing.MarkAsync(entry.Id,sessionMarker,false,ct);
                var c=Watch(dir,lease,record!);if(!clean)lock(times)c.Due=DateTimeOffset.UtcNow;
                return c.FilePath;
            }catch{lease.Dispose();throw;}
        }finally{gate.Release();}
    }
    async Task<bool> Sync(Copy c,bool interactive,CancellationToken ct){
        try{
            // Hold a stable reader while comparing and uploading; rename-on-save and exclusive Office locks retry later.
            await using var content=await StableReader(c,ct);var hash=await Hash(content,ct);
            if(hash==c.Record.SavedHash){
                if(c.Status is "반영 대기" or "충돌" or "저장 반영 중")State(c,"편집 중");
                return true;
            }
            var id=c.Record.Entry.Id;var remote=await workspace.Editing.InspectAsync(id,ct);
            if(remote.Revision!=c.Record.Revision){
                if(remote.Md5.Length==32){
                    var digest=Convert.ToHexStringLower(await MD5.HashDataAsync(content,ct));content.Position=0;
                    if(string.Equals(digest,remote.Md5,StringComparison.OrdinalIgnoreCase)){
                        c.Record=c.Record with{SavedHash=hash,Revision=remote.Revision,LastUsed=DateTimeOffset.UtcNow};
                        Save(c.Directory,c.Record);State(c,"반영됨");return true;
                    }
                }
                State(c,"충돌");
                if(!interactive)return false;
                var choice=conflict(c.Record.Entry,remote);
                switch(choice){
                    case ConflictChoice.Later:return false;
                    case ConflictChoice.Separate:
                        var names=(await workspace.RefreshFilesAsync(remote.Parent,ct)).Select(e=>e.Name);
                        var name=ProjectFileNames.Available(c.Record.Name,names.Append(c.Record.Name));
                        await workspace.Writes.UploadAsync(remote.Parent,name,content,null,ct);
                        goto case ConflictChoice.Latest;
                    case ConflictChoice.Latest:
                        await content.DisposeAsync();
                        var tmp=Path.Combine(c.Directory,Guid.NewGuid().ToString("N")+".part");
                        try{
                            var fresh=await Fetch(c.Record.Entry,tmp,ct);
                            using(var verify=Input(c.FilePath)){if(await Hash(verify,ct)!=hash)return false;}
                            // Keep the discarded local version even if a desktop editor saves during the replacement.
                            File.Replace(tmp,c.FilePath,Path.Combine(c.Directory,"local-"+Guid.NewGuid().ToString("N")+".bak"));
                            c.Record=c.Record with{SavedHash=fresh.Hash,Revision=fresh.State.Revision,LastUsed=DateTimeOffset.UtcNow};
                            Save(c.Directory,c.Record);State(c,"반영됨");if(choice==ConflictChoice.Latest)reopen?.Invoke(c.FilePath);return true;
                        }finally{File.Delete(tmp);}
                }
            }
            State(c,"저장 반영 중");
            var result=await workspace.Editing.UpdateContentAsync(id,remote.Revision,content,ct);
            c.Record=c.Record with{SavedHash=hash,Revision=result.Revision,Published=[..c.Record.Published.TakeLast(199),result.Revision],LastUsed=DateTimeOffset.UtcNow};
            Save(c.Directory,c.Record);State(c,"반영됨");return true;
        }catch(CloudConnectionException e) when(e.Message=="DRIVE_CONFLICT"){State(c,"충돌");return false;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or CloudConnectionException or System.Net.Http.HttpRequestException or TimeoutException || e is OperationCanceledException && !ct.IsCancellationRequested){
            DiagnosticLog.Caught("files",e);State(c,"반영 대기");return false;
        }
    }
    public async Task<bool> Flush(bool force,bool interactive,CancellationToken ct){
        await gate.WaitAsync(ct);
        try{
            bool ok=true;
            foreach(var c in active.Values){
                lock(times){
                    if(!force && (c.Due==DateTimeOffset.MinValue || c.Due>DateTimeOffset.UtcNow))continue;
                    c.Due=DateTimeOffset.MinValue;
                }
                if(!await Sync(c,interactive,ct)){ok=false;if(c.Status!="충돌")lock(times)c.Due=DateTimeOffset.UtcNow.AddSeconds(5);}
            }
            return ok;
        }finally{gate.Release();}
    }
    IEnumerable<string> Directories()=>Directory.Exists(Root)?Directory.GetDirectories(Root).Where(p=>Path.GetFileName(p).Length==64 && File.Exists(Path.Combine(p,"journal.json"))):[];
    public async Task Recover(Func<DriveEntry,bool> accept,CancellationToken ct){
        foreach(var dir in Directories()){
            var r=Read(dir);if(active.ContainsKey(r.Entry.Id))continue;
            try{using var probe=new FileStream(Path.Combine(dir,"lease"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}catch(IOException){continue;}
            bool dirty;using(var input=Input(Path.Combine(dir,"content",r.Name)))dirty=await Hash(input,ct)!=r.SavedHash;
            if(dirty && accept(r.Entry)){await Open(r.Entry,r.Name,_=>{},ct);await Flush(true,true,ct);}
        }
    }
    public async Task<bool> Finish(string id,CancellationToken ct){
        await gate.WaitAsync(ct);
        try{
            if(!active.TryGetValue(id,out var copy))return true;
            if(!await Sync(copy,true,ct))return false;
            await workspace.Editing.MarkAsync(id,copy.Record.EditorMarker!,true,ct);active.Remove(id);copy.Dispose();changed(id,"");return true;
        }finally{gate.Release();}
    }
    public async Task<bool> Close(CancellationToken ct){
        if(!await Flush(true,true,ct))return false;
        foreach(var c in active.Values)await workspace.Editing.MarkAsync(c.Record.Entry.Id,c.Record.EditorMarker!,true,ct);
        return true;
    }
    public long CacheBytes()=>Directory.Exists(Root)?new DirectoryInfo(Root).EnumerateFiles("*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}).Sum(f=>f.Length):0;
    public async Task Clean(CancellationToken ct){
        foreach(var dir in Directories()){
            var r=Read(dir);if(active.ContainsKey(r.Entry.Id)||r.LastUsed>DateTimeOffset.UtcNow.AddDays(-14))continue;
            FileStream lease;
            try{lease=new FileStream(Path.Combine(dir,"lease"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){continue;} // An active editor in another process owns the cache.
            using var held=lease;
            var file=Path.Combine(dir,"content",r.Name);if(!File.Exists(file))continue;
            // Delete only the verified payload, never backup files, lock files or unrecognised contents.
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Delete)){
                if(await Hash(input,ct)!=r.SavedHash)continue;
                File.Delete(file);File.Delete(Path.Combine(dir,"journal.json"));
            }
        }
    }
    public bool HasOpen=>active.Count>0;
    public void Dispose(){foreach(var c in active.Values)c.Dispose();active.Clear();}
}
