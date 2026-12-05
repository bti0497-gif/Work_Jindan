using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Jindan.Contracts;

public static class DiagnosticLog
{
    public const string App = "host";
    public static string? TestRoot => Environment.GetEnvironmentVariable("JINDAN_TEST_DIAGNOSTICS");
    public static string DirectoryPath => TestRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deojon", "Jindan", "diagnostics");
    public static Guid RunId { get; private set; } = Guid.NewGuid();
    private static readonly object Gate = new();
    private static readonly Queue<object> Recent = new(200);
    private static readonly HashSet<string> Events = Words("ai.connect ai.request app.start app.exit app.failure module.version environment exception process.exit document.open document.save document.import document.export cloud.call page.select item.select editor.command worker.run work.cancel task.list task.create task.edit task.delete project.edit project.delete process.list process.create process.edit process.delete process.complete project.file.export project.file.import project.window project.list project.create project.selected login.window login.submit login.success modules.loaded module.load module.open drive.connect drive.list drive.upload drive.create drive.rename drive.move drive.copy drive.edit drive.update drive.trash drive.restore drive.download board.save board.delete board.comment member.list member.save member.activate member.password board.connect board.list board.comments cloud.disconnect studio.open update.check update.download update.apply update.verify update.rollback upload recovery");
    private static readonly HashSet<string> Modules = Words("host studio projects processes photos files tasks board members dashboard report-studio editor worker updater cloud login runtime");
    private static readonly HashSet<string> Phases = Words("start success failure cancelled info");
    private static readonly HashSet<string> Codes = Words("AI_CHANNEL_MISSING AI_NEGOTIATION AI_CAPABILITY AI_CLI_MISSING AI_CHECK_TIMEOUT AI_CLI_EXECUTION AI_QUOTA AI_RATE_LIMIT AI_LOGIN AI_UNSUPPORTED AI_UNAVAILABLE AI_MODEL_UNAVAILABLE AI_EXECUTION WORK_INPUT_INVALID WORK_DATE_INVALID WORK_BATCH_LIMIT WORK_PROJECT_SCOPE WORK_FORBIDDEN WORK_CONFLICT WORK_PENDING WORK_SAVE_FAILED PROJECT_NOT_AVAILABLE IO_FAILURE INVALID_DATA ACCESS_DENIED CANCELLED EXCEPTION TIMEOUT WEBVIEW_PROCESS_EXIT EMPTY_CELL_PATH WEBVIEW_RUNTIME SVG_IMAGE_DECODE EDITOR_RENDER EDITOR_OPEN EDITOR_COMMAND ENGINE_ERROR WORKER_CRASH INVALID_PROTOCOL INVALID_RESULT_FILE BINDING_MISMATCH REANALYSIS_REQUIRED OCR_FAILED OCR_UNAVAILABLE PREVIEW_LIMIT FILE_SIZE_LIMIT FILE_HASH_MISMATCH INVALID_PATH UNSUPPORTED_FORMAT ACKNOWLEDGEMENT_REQUIRED STALE_RESULT LOCAL_OPERATION_FAILED CLOUD_SIGN_IN_REQUIRED CLOUD_ACCESS_DENIED CLOUD_RETRY_LATER CLOUD_REQUEST_REJECTED CLOUD_SIZE_LIMIT CLOUD_LIST_LIMIT CLOUD_PAGE_INVALID CLOUD_REQUEST_FAILED FIREBASE_SIGN_IN_REQUIRED FIREBASE_MEMBER_DISABLED FIREBASE_PROJECT_REQUIRED FIREBASE_LOGIN_REQUIRED FIREBASE_RESPONSE_INVALID BOARD_MENU_INVALID BOARD_SCHEMA_INVALID BOARD_SELECTION_REQUIRED GOOGLE_DESKTOP_CLIENT_REQUIRED GOOGLE_AUTH_CANCELLED GOOGLE_SIGN_IN_REQUIRED CLOUD_TOKEN_INVALID DRIVE_INVALID_NAME DRIVE_NAME_TAKEN DRIVE_PROTECTED DRIVE_MOVE_INVALID DRIVE_WRITE_SCOPE DRIVE_CONFLICT DRIVE_VERSION_UNKNOWN DRIVE_UPLOAD_FAILED DRIVE_ROOT_INVALID DRIVE_FOLDER_SCOPE DRIVE_INCOMPLETE_SEARCH DRIVE_SELECTION_REQUIRED DRIVE_EXPORT_NOT_SUPPORTED DRIVE_DOWNLOAD_DENIED DOCUMENT_VERSION_MISMATCH");
    private static readonly HashSet<string> Numbers = Words("page pages items bytes zoom processExitCode memoryBytes availableBytes totalMemoryBytes dpi revision httpStatus observations prepareMs sourceMs draftMs pixelMs witnessMs confirmed discarded proposed adopted correctionNeeded diskHits");
    private static readonly HashSet<string> Labels = Words("harness.review tab3.edit measurement.map harnessOutcome restore-base restore-fit restore-publish restore-total base-figures fit-figures fit-role-figures fit-frame-figures fit-profile-figures fit-sheet fit-margins fit-furniture fit-objects fit-typography fit-final cli.hash cli.version cli.verify cli.loginStatus RequestFrame RequestBinding RequestScope RequestEvidence RequestAttachments AttachmentFrame AttachmentLength AttachmentFormat AttachmentDimensions AttachmentHash AttachmentDecode InputEnd Authorization CliVerify CliSchema CliInput CliStart CliStartup CliEventFormat CliEventOrder CliToolItem CliModelError CliExit CliAnswer AnswerContract ResultWrite CliCleanup user studio host unknown processTerminated userClosedWindow hostRequested parentPipeClosed unhandledException sessionCancelled userCancel duplicateRequest appShutdown workerCancelled BrowserProcessExited RenderProcessExited RenderProcessUnresponsive FrameRenderProcessExited UtilityProcessExited SandboxHelperProcessExited GpuProcessExited PpapiPluginProcessExited PpapiBrokerProcessExited UnknownProcessExited Unexpected Unresponsive Terminated Crashed LaunchFailed OutOfMemory ProfileDeleted Unknown Normal Worker Studio paragraph table picture save verify store export activeSegment Application Dispatcher AppDomain TaskScheduler installed development analyze restore recover preview specification locate inspectMaterial edit convert Editing Comparison Analysis Work Worker EditorInitialization EditorOpen EditorRender EditorCommand EditorSave applyAiDraft fillTableData replacePicture applyRoleStylePortfolio highlight focus focusPicture history replaceTextByAddress formatText table image aiDraft select report render command");
    private static readonly HashSet<string> Components=Words("ReportStudio.App ReportStudio.Authoring ReportStudio.Analysis ReportStudio.Contracts ReportStudio.Documents ReportStudio.Editor.Contracts ReportStudio.Editor.Wpf ReportStudio.Inspector ReportStudio.Launch ReportStudio.Outline ReportStudio.Preview ReportStudio.Workspace Jindan.Contracts Jindan.Core Jindan.Infrastructure Jindan.Report.Adapter Jindan.Desktop Jindan.Desktop.Contracts Jindan.ModuleHost Jindan.Update Jindan.Update.Tool Jindan.Startup Jindan.Startup.Server Jindan.Wpf.Desktop Jindan.Wpf.Shared Jindan.Wpf.Projects Jindan.Wpf.Login Jindan.Modules.Projects Jindan.Modules.Photos Jindan.Modules.ReportStudio Jindan.Modules.Processes Jindan.Modules.Members Jindan.Modules.Files Jindan.Modules.Tasks Jindan.Modules.Board Jindan.Modules.Dashboard");
    private static readonly HashSet<string> Operations = Words("operation reason initiator kind install stage");
    private static HashSet<string> Words(string s) => new(s.Split(' '),StringComparer.Ordinal);
    private static string? directory;
    private static FileStream? stream;
    private static DateOnly day;
    private static long seq;
    private static bool closed;
    private static bool watchingModules;
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Version? InstalledWebViewVersion()
    {
        // Evergreen registers its product version even if the editor has not been opened yet.
        const string product = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach (var hive in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
        {
            try
            {
                using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Registry32);
                using var registration = root.OpenSubKey(product);
                if (Version.TryParse(registration?.GetValue("pv") as string, out var version) && version.Major > 0)
                    return version;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Caught("runtime", error);
            }
        }
        return null;
    }
    private static void ModuleLoaded(Assembly a)
    {
        var name=a.GetName().Name;
        if(name==null || !(name.StartsWith("Jindan.",StringComparison.Ordinal)||name.StartsWith("ReportStudio.",StringComparison.Ordinal)))return;
        var module=name.Split('.').Last().ToLowerInvariant();
        Write(Modules.Contains(module)?module:App,"module.version","info",assembly:a,ctx:new(){["component"]=name});
    }
    private static readonly Dictionary<(string,string,string,int),int> Repeats = new();
    public static void Start(Guid? runId = null, string? localDirectory = null)
    {
        lock(Gate)
        {
            stream?.Dispose(); stream=null; closed=false; seq=0; Recent.Clear(); Repeats.Clear();
            RunId=runId is { } id && id!=Guid.Empty?id:Guid.NewGuid();
            directory=localDirectory??DirectoryPath;
            Write("host","app.start","start");
            if(!watchingModules){watchingModules=true;AppDomain.CurrentDomain.AssemblyLoad+=(_,e)=>ModuleLoaded(e.LoadedAssembly);}
            foreach(var a in AppDomain.CurrentDomain.GetAssemblies())ModuleLoaded(a);
            var mem=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};
            if(OperatingSystem.IsWindows())GlobalMemoryStatusEx(ref mem);
            Write("runtime","environment","info",ctx:new(){["webview"]=OperatingSystem.IsWindows() ? InstalledWebViewVersion() : null,["windows"]=Environment.OSVersion.Version,["dotnet"]=Environment.Version,
                ["dpi"]=OperatingSystem.IsWindowsVersionAtLeast(10,0,14393)?(int)GetDpiForSystem():96,["totalMemoryBytes"]=(long)mem.Total,["availableBytes"]=(long)mem.Available,["memoryBytes"]=Environment.WorkingSet,
                ["install"]=AppContext.BaseDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?"installed":"development"});
        }
    }
    public static void Unhandled(string origin, Exception error, bool terminating)
    {
        Write(App, terminating ? "app.failure" : "exception", "failure", "EXCEPTION", error,
            new() { ["operation"] = origin, ["memoryBytes"] = Environment.WorkingSet });
    }

    public static void Close()
    {
        lock(Gate){if(closed)return; Write("host","app.exit","info");closed=true;stream?.Dispose();stream=null;}
    }
    public static void Write(string module,string name,string phase,string? code=null,Exception? error=null,
        Dictionary<string,object?>? ctx=null,long elapsedMs=0,Assembly? assembly=null)
    {
        lock(Gate)
        {
            if(closed || directory == null)return;
            try
            {
                var now=DateTimeOffset.Now;
                module=Modules.Contains(module)?module:"other"; name=Events.Contains(name)?name:"other";
                phase=Phases.Contains(phase)?phase:"other";
                code=code==null?null:Codes.Contains(code)?code:"other";
                assembly??=typeof(DiagnosticLog).Assembly;
                var context=new Dictionary<string,object?>();
                if(ctx!=null)foreach(var (k,v) in ctx)
                {
                    if(v==null)continue;
                    if(Numbers.Contains(k) && v is int or long)context[k]=v;
                    else if(k=="moduleId")context[k]=v is string moduleId && Modules.Contains(moduleId)?moduleId:"other";
                    else if(k=="component")context[k]=v is string c && Components.Contains(c)?c:"other";
                    else if(Operations.Contains(k))context[k]=v is string label && Labels.Contains(label)?label:"other";
                    else if(k is "sourceSha256" or "draftSha256" && v is string hash && hash.Length==64 && hash.All(char.IsAsciiHexDigit))context[k]=hash.ToLowerInvariant();
                    else if(k is "windows" or "dotnet" or "webview" or "beforeVersion" or "afterVersion" && v is Version version)context[k]=version.ToString();
                    else if(v!=null)context["other"]=1;
                }
                var site=error==null?null:new StackTrace(error,true).GetFrames().Take(5).Select(f=>
                {
                    var m=f.GetMethod();
                    return new {method=m?.DeclaringType?.Name+"."+m?.Name,line=f.GetFileLineNumber()};
                }).ToArray();
                var err=error==null?null:new {type=error.GetType().Name,hresult=error.HResult,site};
                IOException? retentionError = null;
                var date=DateOnly.FromDateTime(now.Date);
                if(stream==null||day!=date||stream.Length>=2*1024*1024)
                {
                    stream?.Dispose();stream=null;day=date;directory??=DirectoryPath;DiagnosticWriteBoundary.Check(directory);Directory.CreateDirectory(directory);
                    retentionError = Prune(directory, now);
                    stream=new FileStream(Path.Combine(directory,$"{now:yyyy-MM-dd}_{App}_{RunId:N}_{Guid.NewGuid():N}.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                    Repeats.Clear();
                }
                var key=(module,name,code+":"+site?.FirstOrDefault()?.method,error?.HResult??0);
                int repeat=1;
                if(phase=="failure" && name!="process.exit"){
                    repeat=Repeats.GetValueOrDefault(key)+1;Repeats[key]=repeat;
                }
                long index=++seq;
                var entry=new {time=now,seq=index,module,@event=name,phase,code,ctx=context};
                var row=new {schema="jindan-diag/1",time=now,app=App,runId=RunId,seq=index,module,
                    appVersion=Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
                    moduleVersion=assembly.GetName().Version?.ToString(),@event=name,phase,elapsedMs,code,
                    error=repeat==1?err:null,repeat,ctx=context,
                    flow=(phase=="failure"||name is "process.exit" or "app.exit")&&repeat==1?Recent.ToArray():null};
                var bytes=JsonSerializer.SerializeToUtf8Bytes(row);stream.Write(bytes);stream.WriteByte(10);stream.Flush();
                if(Recent.Count==200)Recent.Dequeue();Recent.Enqueue(entry);
                if (retentionError != null)
                    Write("runtime", "exception", "failure", "IO_FAILURE", retentionError);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {Trace.TraceWarning("Diagnostic storage unavailable ({0})",ex.HResult);}
        }
    }
    // Recheck the envelope before either background transmission or manual ZIP export.
    public static bool IsTransferable(JsonElement row)
    {
        static bool Keys(JsonElement element,string keys) => element.ValueKind==JsonValueKind.Object &&
            element.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()==element.EnumerateObject().Count() &&
            element.EnumerateObject().All(p=>keys.Split(' ').Contains(p.Name,StringComparer.Ordinal));
        static bool Symbol(JsonElement v) => v.ValueKind==JsonValueKind.String && v.GetString() is {Length:>0 and <=256} s &&
            s.All(c=>char.IsAsciiLetterOrDigit(c)||"._+<>|\u0060-".Contains(c));
        static bool Fields(JsonElement c)
        {
            if(c.ValueKind!=JsonValueKind.Object || c.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()!=c.EnumerateObject().Count())return false;
            foreach(var p in c.EnumerateObject()){
                if(Numbers.Contains(p.Name)||p.Name=="other"){if(p.Value.ValueKind!=JsonValueKind.Number||!p.Value.TryGetInt64(out _))return false;}
                else if(p.Name=="moduleId"){if(p.Value.GetString()!="other"&&!Modules.Contains(p.Value.GetString()!))return false;}
                else if(p.Name=="component"){if(p.Value.GetString()!="other"&&!Components.Contains(p.Value.GetString()!))return false;}
                else if(Operations.Contains(p.Name)){if(p.Value.GetString() is not {} s || s!="other"&&!Labels.Contains(s))return false;}
                else if(p.Name is "sourceSha256" or "draftSha256"){if(p.Value.GetString() is not {Length:64} sha||!sha.All(char.IsAsciiHexDigit))return false;}
                else if(p.Name is "windows" or "dotnet" or "webview" or "beforeVersion" or "afterVersion"){if(!Version.TryParse(p.Value.GetString(),out _))return false;}
                else return false;
            }
            return true;
        }
        static bool Event(JsonElement e) => e.GetProperty("time").TryGetDateTimeOffset(out _) && e.GetProperty("seq").TryGetInt64(out _) &&
            (Modules.Contains(e.GetProperty("module").GetString()!)||e.GetProperty("module").GetString()=="other") &&
            (Events.Contains(e.GetProperty("event").GetString()!)||e.GetProperty("event").GetString()=="other") &&
            (Phases.Contains(e.GetProperty("phase").GetString()!)||e.GetProperty("phase").GetString()=="other") &&
            (e.GetProperty("code").GetString() is null or "other" || Codes.Contains(e.GetProperty("code").GetString()!)) && Fields(e.GetProperty("ctx"));
        if(!Keys(row,"schema time app runId seq module appVersion moduleVersion event phase elapsedMs code error repeat ctx flow") ||
            row.GetProperty("schema").GetString()!="jindan-diag/1"||row.GetProperty("app").GetString() is not ("host" or "studio")||
            !row.GetProperty("runId").TryGetGuid(out _)||!Event(row)||!row.GetProperty("elapsedMs").TryGetInt64(out _)||
            !row.GetProperty("repeat").TryGetInt32(out _)||!Version.TryParse(row.GetProperty("moduleVersion").GetString(),out _)||
            !Version.TryParse(row.GetProperty("appVersion").GetString(),out _))return false;
        var error=row.GetProperty("error");var flow=row.GetProperty("flow");
        return (error.ValueKind==JsonValueKind.Null || Keys(error,"type hresult site") && Symbol(error.GetProperty("type")) &&
            error.GetProperty("hresult").TryGetInt32(out _) && error.GetProperty("site").GetArrayLength()<=5 &&
            error.GetProperty("site").EnumerateArray().All(f=>Keys(f,"method line")&&Symbol(f.GetProperty("method"))&&f.GetProperty("line").TryGetInt32(out _))) &&
            (flow.ValueKind==JsonValueKind.Null||flow.GetArrayLength()<=200 && flow.EnumerateArray().All(e=>Keys(e,"time seq module event phase code ctx")&&Event(e)));
    }

    private static IOException? Prune(string folder,DateTimeOffset now)
    {
        IOException? firstError = null;
        var files=new DirectoryInfo(folder).EnumerateFiles("????-??-??_*_*.jsonl")
            .Where(f=>System.Text.RegularExpressions.Regex.IsMatch(f.Name,@"^\d{4}-\d{2}-\d{2}_(host|studio)_[0-9a-f]{32}_[0-9a-f]{32}\.jsonl$"))
            .OrderBy(f=>f.LastWriteTimeUtc).ToArray();
        long total=files.Sum(f=>f.Length);
        foreach(var f in files){
            if(now.UtcDateTime-f.LastWriteTimeUtc<=TimeSpan.FromDays(30)&&total<50L*1024*1024-2*1024*1024)break;
            try{long length=f.Length;f.Delete();total-=length;}
            catch(IOException ex) { firstError ??= ex; }
        }
        return firstError;
    }
    public sealed class Operation : IDisposable
    {
        private readonly string module;
        private readonly string name;
        private readonly Assembly assembly;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private Exception? failure;

        public Operation(string module, string name, Assembly assembly)
        {
            this.module = module;
            this.name = name;
            this.assembly = assembly;
            Write(module, name, "start", assembly: assembly);
        }

        public void Failed(Exception error) => failure = error;

        public void Dispose()
        {
            var phase = failure is OperationCanceledException ? "cancelled" : failure == null ? "success" : "failure";
            Write(module, name, phase, failure == null ? null : FailureCode(failure), failure,
                elapsedMs: timer.ElapsedMilliseconds, assembly: assembly);
        }
    }

    private static string FailureCode(Exception error) => error switch
    {
        OperationCanceledException => "CANCELLED",
        InvalidDataException => "INVALID_DATA",
        UnauthorizedAccessException => "ACCESS_DENIED",
        IOException => "IO_FAILURE",
        TimeoutException => "TIMEOUT",
        _ => "EXCEPTION"
    };

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static void Caught(string module,Exception error,Assembly? assembly=null)
    {
        assembly ??= Assembly.GetCallingAssembly();
        var code=FailureCode(error);
        Write(module,"exception",error is OperationCanceledException?"cancelled":"failure",code,error,assembly:assembly);
    }
}
