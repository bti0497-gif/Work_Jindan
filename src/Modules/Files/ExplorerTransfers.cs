using System.Diagnostics;
using System.IO.Compression;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using SW=System.Windows;

namespace Jindan.Modules.Files;

public sealed partial class ProjectExplorer
{
    readonly SemaphoreSlim transfers=new(1);
    CancellationTokenSource? activeTransfer;
    int pendingTransfers;
    async Task Queue(Func<CancellationToken,Task> operation){
        cancelTransfer.Visibility=SW.Visibility.Visible;pendingTransfers++; transfer.Text=$"전송 대기 {pendingTransfers}건";
        try{
            await transfers.WaitAsync(lifetime.Token);
            try{
                using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                activeTransfer=op;await operation(op.Token);
            }finally{activeTransfer=null;transfers.Release();}
        }finally{pendingTransfers--;if(pendingTransfers==0)cancelTransfer.Visibility=SW.Visibility.Collapsed;transfer.Text=pendingTransfers==0?"":$"전송 대기 {pendingTransfers}건";}
    }
    Task PickUpload(){
        var picker=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Title="올릴 파일 선택"};
        return picker.ShowDialog(Owner)==true?Upload(picker.FileNames,Folder):Task.CompletedTask;
    }
    Task Upload(string[] paths,string? folder)=>Queue(async ct=>{
        int done=0;
        try{
            var preferences=PhotoSettings();
            bool organize=false;var dates=new Dictionary<string,(DateOnly Day,bool Fallback)>();
            if(IsPhotoFolder(folder,preferences) && paths.Any(PhotoOrganization.Image)){
                foreach(var path in paths.Where(PhotoOrganization.Image))dates[path]=PhotoOrganization.LocalDate(path);
                var answer=SW.MessageBox.Show(Owner,$"날짜별로 정리해서 올릴까요? 수정일을 사용하는 사진 {dates.Values.Count(v=>v.Fallback)}장입니다.\n예: 날짜별 폴더  /  아니요: 현재 폴더","사진 올리기",SW.MessageBoxButton.YesNoCancel,SW.MessageBoxImage.Question,preferences.SortUploads?SW.MessageBoxResult.Yes:SW.MessageBoxResult.No);
                if(answer==SW.MessageBoxResult.Cancel)return;
                organize=answer==SW.MessageBoxResult.Yes;SavePhotoSettings(preferences with{SortUploads=organize});
            }
            var destinations=new Dictionary<DateOnly,string>();
            var occupied=new Dictionary<string,HashSet<string>>();
            foreach(var path in paths){
                ct.ThrowIfCancellationRequested();
                var target=folder;
                if(organize && dates.TryGetValue(path,out var date)){
                    if(!destinations.TryGetValue(date.Day,out target))destinations[date.Day]=target=await DateFolder(folder,date.Day,ct);
                }
                if(!occupied.TryGetValue(target??"",out var names))
                    occupied[target??""]=names=(await workspace.RefreshFilesAsync(target,ct)).Select(f=>f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var name=Path.GetFileName(path);
                while(true){
                    var available=ProjectFileNames.Available(name,names);
                    if(name!=available && SW.MessageBox.Show(Owner,$"같은 이름이 있습니다. ‘{available}’로 올릴까요?","중복 파일",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)break;
                    await using var input=File.OpenRead(path);
                    var length=input.Length;
                    void Show(long sent)=>transfer.Text=$"올리기 {done+1}/{paths.Length}  ·  {sent:N0} / {length:N0} 바이트";
                    try{
                        Show(0);await workspace.Writes.UploadAsync(target,available,input,new InlineProgress(Show,Dispatcher),ct);
                        names.Add(available);done++;break;
                    }catch(Jindan.Contracts.Cloud.CloudConnectionException error) when(error.Message=="DRIVE_NAME_TAKEN"){
                        // Another writer created the candidate after the initial listing.
                        names.Add(available);
                    }
                }
            }
        }finally{
            if(!lifetime.IsCancellationRequested){
                var node=FindNode(root,folder);
                if(folder==Folder)await Refresh();
                else if(node!=null)SyncTree(node,await workspace.RefreshFilesAsync(folder,lifetime.Token));
            }
            notice.Text=$"{done}개 파일을 올렸습니다.";
        }
    });
    sealed class InlineProgress(Action<long> update,System.Windows.Threading.Dispatcher dispatcher):IProgress<long>{
        public void Report(long value){if(dispatcher.CheckAccess())update(value);else dispatcher.BeginInvoke(()=>update(value));}
    }
    Task PickDownload(){
        var items=Selected();if(items.Length==0)return Task.CompletedTask;
        bool zip=items.Length!=1 || items[0].IsFolder;
        var name=items.Length>1?"선택한 파일.zip":DownloadName(items[0])+(zip?".zip":"");
        var picker=new Microsoft.Win32.SaveFileDialog{FileName=name,OverwritePrompt=true};
        return picker.ShowDialog(Owner)==true?Queue(ct=>DownloadTo(items,picker.FileName,ct)):Task.CompletedTask;
    }
    static string DownloadName(DriveEntry file){
        var name=string.Concat(file.Name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim().TrimEnd('.');
        if(name.Length>180)name=name[..180].TrimEnd('.');
        if(name.Length==0 || System.Text.RegularExpressions.Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            name="_"+name;
        if(ProjectFileNames.Export(file.MimeType) is {} export && !name.EndsWith(export.Extension,StringComparison.OrdinalIgnoreCase))name+=export.Extension;
        return name;
    }
    async Task DownloadTo(DriveEntry[] items,string path,CancellationToken ct){
        var temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".part");
        long bytes=0;int files=0;transfer.Text="다운로드 준비 중…";
        void Log(string phase,string? code=null)=>DiagnosticLog.Write("files","drive.download",phase,code,ctx:new(){["items"]=items.Length,["bytes"]=bytes},assembly:typeof(ProjectExplorer).Assembly);
        async Task Copy(DriveEntry file,Stream output){
            using var meter=new CountedOutput(output,n=>{bytes+=n;transfer.Text=$"다운로드 {files+1}번째 파일  ·  {bytes:N0} 바이트";});
            await workspace.DownloadAsync(file.Id,meter,ct);files++;
        }
        Log("start");
        try{
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                if(items.Length==1 && !items[0].IsFolder)await Copy(items[0],output);
                else{
                    using var archive=new ZipArchive(output,ZipArchiveMode.Create,true);
                    async Task AddFolder(IEnumerable<DriveEntry> children,string prefix,HashSet<string> parents){
                        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach(var file in children){
                            ct.ThrowIfCancellationRequested();
                            var name=ProjectFileNames.Available(DownloadName(file),used);used.Add(name);
                            var entry=prefix+name;
                            if(file.IsFolder){
                                if(!parents.Add(file.Id))throw new InvalidDataException();
                                archive.CreateEntry(entry+"/");
                                await AddFolder(await workspace.FilesAsync(file.Id,ct),entry+"/",parents);parents.Remove(file.Id);
                            }else{
                                using var content=archive.CreateEntry(entry,CompressionLevel.Fastest).Open();await Copy(file,content);
                            }
                        }
                    }
                    await AddFolder(items,"",[]);
                }
            }
            ct.ThrowIfCancellationRequested();File.Move(temp,path,true);Log("success");notice.Text=$"{files}개 파일을 저장했습니다.";
        }catch(OperationCanceledException){Log("cancelled","CANCELLED");throw;}
        catch(Exception e){Log("failure",e is Jindan.Contracts.Cloud.CloudConnectionException?e.Message:"IO_FAILURE");throw;}
        finally{File.Delete(temp);}
    }
    // The transport writes on a worker thread. Coalesce byte counters before notifying WPF.
    sealed class CountedOutput(Stream output,Action<long> progress):Stream{
        readonly SynchronizationContext? context=SynchronizationContext.Current;
        long pending;long last=Environment.TickCount64;
        void Count(int n,bool flush=false){
            pending+=n;
            if(!flush && Environment.TickCount64-last<120)return;
            long delta=pending;pending=0;last=Environment.TickCount64;
            if(delta==0)return;
            if(context!=null)context.Send(_=>progress(delta),null);else progress(delta);
        }
        public override void Write(byte[] b,int offset,int count){output.Write(b,offset,count);Count(count);}
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken ct=default){await output.WriteAsync(b,ct).ConfigureAwait(false);Count(b.Length);}
        protected override void Dispose(bool disposing){if(disposing)Count(0,true);base.Dispose(disposing);}
        public override bool CanRead=>false;public override bool CanSeek=>false;public override bool CanWrite=>true;
        public override void Flush()=>output.Flush();public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override int Read(byte[] b,int o,int n)=>throw new NotSupportedException();public override long Seek(long n,SeekOrigin o)=>throw new NotSupportedException();
        public override void SetLength(long n)=>throw new NotSupportedException();
    }
    static readonly HashSet<string> Documents=new(".pdf .hwpx .hwp .docx .xlsx .pptx .doc .xls .ppt .txt .csv .png .jpg .jpeg .gif .bmp .tif .tiff .mp4 .mp3 .zip".Split(' '),StringComparer.OrdinalIgnoreCase);
    Task LocalOpen(DriveEntry file)=>working!=null?EditFile(file):OpenTemporary(file);
    Task OpenTemporary(DriveEntry file)=>Queue(async ct=>{
        var dir=Directory.CreateTempSubdirectory("Jindan-Open-");
        var path=Path.Combine(dir.FullName,DownloadName(file));
        await DownloadTo([file],path,ct);
        // Mark the file as internet-origin before handing it to its registered application.
        await File.WriteAllTextAsync(path+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",ct);
        LaunchLocal(path);
    });
    static void LaunchLocal(string path){
        if(Documents.Contains(Path.GetExtension(path)))Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
        else{
            var openWith=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenWith.exe"));
            openWith.ArgumentList.Add(path);Process.Start(openWith);
        }
    }
}
