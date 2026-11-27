using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using Jindan.Infrastructure.Drive;
using Jindan.Modules.Files;
using Microsoft.Win32.SafeHandles;
using ReportStudio.Launch;

namespace Jindan.Fluent.Desktop;

internal sealed class ReportSourceBridge(string root,IProjectWorkspace workspace,Func<bool> authorized)
{
    internal const long MaxBytes=512L*1024*1024;
    string Inbox=>Path.Combine(root,"drive-inbox");
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle,out uint pid);
    public void Prepare(){DriveBoundary.LocalPath(Inbox);Directory.CreateDirectory(Inbox);}
    public async Task Stage(IReadOnlyList<DriveEntry> files,CancellationToken ct){
        if(files.Count==0)return;
        if(!authorized() || !workspace.DriveConnected)throw new UnauthorizedAccessException();
        if(files.Any(e=>!ReportDrivePicker.Accepts(e)||e.Size<0) || files.Sum(e=>e.Size)>MaxBytes)throw new InvalidDataException("512MB");
        var key=Guid.NewGuid().ToString("N");var dir=Path.Combine(Inbox,key);DriveBoundary.LocalPath(dir);
        Directory.CreateDirectory(dir);long remaining=MaxBytes;var created=new List<string>();
        try{
            for(int i=0;i<files.Count;i++){
                ct.ThrowIfCancellationRequested();if(!authorized())throw new UnauthorizedAccessException();
                var entry=files[i];var name=ProjectFileNames.Validate(entry.Name);
                var folder=Path.Combine(dir,i.ToString());Directory.CreateDirectory(folder);
                var path=Path.Combine(folder,name);DriveBoundary.LocalPath(path);
                await using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);created.Add(path);
                await workspace.DownloadSourceAsync(entry.Id,stream,remaining,ct);remaining-=stream.Length;
                if(remaining<0 || stream.Length==0)throw new InvalidDataException();
            }
            if(!authorized())throw new UnauthorizedAccessException();
            using var ready=new FileStream(Path.Combine(Inbox,key+".ready"),FileMode.CreateNew);
        }catch{foreach(var path in created)File.Delete(path);throw;}
    }
    public async Task Serve(int child,Func<CancellationToken,IReadOnlyList<DriveEntry>> pick,CancellationToken ct){
        try{while(authorized() && !ct.IsCancellationRequested){
            using var pipe=new NamedPipeServerStream($"jindan-report-source-v1-{Environment.ProcessId}-{child}",PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(ct);
            if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid)||pid!=child)continue;
            try{
                if(await StudioProtocol.ReadAsync<string>(pipe,ct)!="pick" || !authorized())continue;
                if(!workspace.DriveConnected){await StudioProtocol.WriteAsync(pipe,"connect",ct);continue;}
                var chosen=pick(ct);await Stage(chosen,ct);await StudioProtocol.WriteAsync(pipe,"ok",ct);
            }catch(Exception error) when(!ct.IsCancellationRequested){
                DiagnosticLog.Caught("host",error);if(pipe.IsConnected)try{await StudioProtocol.WriteAsync(pipe,"failed",ct);}catch(IOException ex){DiagnosticLog.Caught("host",ex);}
            }
        }}catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }
}
