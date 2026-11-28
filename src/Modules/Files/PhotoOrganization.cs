using System.Globalization;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using static Jindan.Fluent.Shared.ProjectPanels;
using SW=System.Windows;
using W=System.Windows.Controls;

namespace Jindan.Modules.Files;

internal static class PhotoOrganization
{
    internal static bool Image(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".heic" or ".png";
    internal static (DateOnly Day,bool Fallback) LocalDate(string path){
        using var stream=File.OpenRead(path);
        return ReadOriginalDate(stream) is {} date?(date,false):(DateOnly.FromDateTime(File.GetLastWriteTime(path)),true);
    }
    internal static DateOnly? ReadOriginalDate(Stream stream){
        if(PhotoContainerDate.Read(stream) is {} embedded)return embedded;
        try{
            var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            if(decoder.Frames[0].Metadata is BitmapMetadata metadata){
                foreach(var query in new[]{"/app1/ifd/exif/{ushort=36867}","/ifd/exif/{ushort=36867}","/eXIf/ifd/exif/{ushort=36867}"}){
                    if(metadata.ContainsQuery(query) && metadata.GetQuery(query) is string text &&
                        DateTime.TryParseExact(text.TrimEnd('\0'),"yyyy:MM:dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                        return DateOnly.FromDateTime(date);
                }

            }
        }catch(Exception error) when(error is NotSupportedException or IOException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException){
            DiagnosticLog.Caught("files",error);
        }
        return null;
    }
    internal sealed record PlanRow(DriveEntry File,DateOnly? Day,string Basis){
        public string Destination=>Day?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)??"날짜 확인 필요";
    }
    internal static PlanRow[] Plan(IEnumerable<DriveEntry> files)=>files.Where(f=>!f.IsFolder && Image(f.Name)).Select(f=>
        new PlanRow(f,f.CaptureDate??(f.ModifiedTime is {} m && m!=DateTimeOffset.UnixEpoch?DateOnly.FromDateTime(m.LocalDateTime):null),f.CaptureDate.HasValue?"촬영일":"수정일 대체")).ToArray();
}

public sealed partial class ProjectExplorer
{
    internal sealed record PhotoPreferences(string? Folder=null,bool Designated=false,bool SortUploads=true);
    internal sealed record PhotoMove(string File,string? Original,string Target);
    string PhotoStatePath(string file)=>Path.Combine(workspace.WorkCacheDirectory??throw new InvalidOperationException(),"photo-settings",file);
    T ReadPhotoState<T>(string name,T fallback){
        var path=PhotoStatePath(name);return File.Exists(path)?JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))??throw new InvalidDataException():fallback;
    }
    void WritePhotoState<T>(string name,T value){
        var path=PhotoStatePath(name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+Guid.NewGuid().ToString("N");
        try{using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,value);stream.Flush(true);}File.Move(tmp,path,true);}
        finally{File.Delete(tmp);}
    }
    PhotoPreferences PhotoSettings()=>workspace.WorkCacheDirectory==null?new():ReadPhotoState("preferences.json",new PhotoPreferences());
    void SavePhotoSettings(PhotoPreferences prefs)=>WritePhotoState("preferences.json",prefs);
    bool IsPhotoFolder(string? folder,PhotoPreferences prefs)=>prefs.Designated?folder==prefs.Folder:
        folder!=null && FindNode(root,folder)?.Header is string title && title.Replace(" ","") is "사진" or "현장사진" or "작업사진";
    Task SetPhotoFolder(){
        if(!workspace.DriveConnected || current==null)return Task.CompletedTask;
        SavePhotoSettings(PhotoSettings() with{Folder=Folder,Designated=true});notice.Text="현재 폴더를 작업 사진 폴더로 지정했습니다.";return Task.CompletedTask;
    }
    async Task<string> DateFolder(string? folder,DateOnly date,CancellationToken ct){
        var name=date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        async Task<string?> Find(){
            var matches=(await workspace.RefreshFilesAsync(folder,ct)).Where(f=>f.Name==name).ToArray();
            if(matches.Length==0)return null;
            if(matches.Length!=1||!matches[0].IsFolder)throw new InvalidDataException();
            return matches[0].Id;
        }
        if(await Find() is {} existing)return existing;
        try{await workspace.Writes.CreateFolderAsync(folder,name,ct);}
        catch(Jindan.Contracts.Cloud.CloudConnectionException error) when(error.Message=="DRIVE_NAME_TAKEN"){DiagnosticLog.Caught("files",error);}
        return await Find()??throw new InvalidDataException();
    }
    bool? ChooseUploadLayout(Dictionary<string,(DateOnly Day,bool Fallback)> dates,bool preferred){
        var panel=new W.DockPanel{Margin=new(12),Background=SW.Media.Brushes.White};Theme(panel);
        var dialog=new SW.Window{Title="사진 올리기",Owner=Owner,Content=panel,Width=535,Height=340,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        var foot=new W.WrapPanel();W.DockPanel.SetDock(foot,W.Dock.Bottom);panel.Children.Add(foot);
        var organize=new W.RadioButton{Content="날짜별로 정리해서 올리기",IsChecked=preferred,VerticalAlignment=SW.VerticalAlignment.Center,Margin=new(4)};
        var direct=new W.RadioButton{Content="그대로 올리기",IsChecked=!preferred,VerticalAlignment=SW.VerticalAlignment.Center,Margin=new(4)};
        foot.Children.Add(organize);foot.Children.Add(direct);foot.Children.Add(Action("올리기","WorkspaceAction",(_,_)=>dialog.DialogResult=true));
        var view=new W.GridView();
        foreach(var (title,key,width) in new[]{("파일","Name",220),("날짜","Day",112),("기준","Basis",95)})
            view.Columns.Add(new W.GridViewColumn{Header=title,Width=width,DisplayMemberBinding=new SW.Data.Binding(key)});
        panel.Children.Add(new W.ListView{View=view,ItemsSource=dates.Select(p=>new{Name=Path.GetFileName(p.Key),Day=p.Value.Day.ToString("yyyy-MM-dd"),Basis=p.Value.Fallback?"수정일 대체":"촬영일"}).ToArray()});
        return dialog.ShowDialog()==true?organize.IsChecked==true:null;
    }
    async Task OrganizePhotos(){
        var folder=Folder;
        if(!IsPhotoFolder(folder,PhotoSettings())){notice.Text="작업 사진 폴더를 먼저 선택하세요.";return;}
        var files=await workspace.RefreshFilesAsync(folder,lifetime.Token);
        var photos=new List<DriveEntry>();
        foreach(var file in files.Where(f=>!f.IsFolder && PhotoOrganization.Image(f.Name))){
            var date=file.CaptureDate;
            if(!date.HasValue){
                // Drive does not always index image metadata (e.g. a recently uploaded HEIC).
                using var bytes=new FileStream(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
                await workspace.DownloadAsync(file.Id,bytes,lifetime.Token);bytes.Position=0;
                date=PhotoOrganization.ReadOriginalDate(bytes);
            }
            photos.Add(file with{CaptureDate=date});
        }
        var plan=PhotoOrganization.Plan(photos);
        if(plan.Length==0){notice.Text="현재 폴더에 정리할 사진이 없습니다.";return;}
        var view=new W.GridView();
        foreach(var (title,field,width) in new[]{("현재 파일","File.Name",225),("옮길 폴더","Destination",135),("날짜 기준","Basis",110)})
            view.Columns.Add(new W.GridViewColumn{Header=title,Width=width,DisplayMemberBinding=new SW.Data.Binding(field)});
        var panel=new W.DockPanel{Margin=new(12),Background=SW.Media.Brushes.White};Theme(panel);var listView=new W.ListView{ItemsSource=plan,View=view};
        var dialog=new SW.Window{Owner=Owner,Title="사진 정리 계획",Width=565,Height=360,Content=panel,WindowStartupLocation=SW.WindowStartupLocation.CenterOwner};
        var apply=Action("확인 후 이동","WorkspaceAction",(_,_)=>dialog.DialogResult=true);W.DockPanel.SetDock(apply,W.Dock.Bottom);
        panel.Children.Add(apply);panel.Children.Add(listView);
        if(dialog.ShowDialog()!=true)return;
        await Queue(async ct=>{
            var journal=ReadPhotoState("moves.json",new List<PhotoMove>());
            foreach(var row in plan){
                if(row.Day is not {} day)continue;
                var target=await DateFolder(folder,day,ct);
                if(!(await workspace.RefreshFilesAsync(folder,ct)).Any(f=>f.Id==row.File.Id))continue;
                journal.Add(new(row.File.Id,folder,target));WritePhotoState("moves.json",journal);
                await workspace.Writes.MoveAsync(row.File.Id,target,ct);
            }
            await Refresh();notice.Text="날짜별 정리를 마쳤습니다.";
        });
    }
    Task UndoPhotoMoves()=>Queue(async ct=>{
        var moves=ReadPhotoState("moves.json",new List<PhotoMove>());
        if(moves.Count==0){notice.Text="되돌릴 사진 이동이 없습니다.";return;}
        if(SW.MessageBox.Show(Owner,$"기록된 사진 이동 {moves.Count}건을 확인하고 원래 폴더로 되돌릴까요?","사진 정리 되돌리기",SW.MessageBoxButton.YesNo)!=SW.MessageBoxResult.Yes)return;
        await UndoPhotoJournal(moves,ct);await Refresh();
    });
    internal async Task UndoPhotoJournal(List<PhotoMove> moves,CancellationToken ct){
        foreach(var move in moves.AsEnumerable().Reverse().ToArray()){
            if((await workspace.Editing.InspectAsync(move.File,ct)).Parent==move.Target)
                await workspace.Writes.MoveAsync(move.File,move.Original,ct);
            else if(!(await workspace.RefreshFilesAsync(move.Original,ct)).Any(f=>f.Id==move.File))continue;
            moves.Remove(move);WritePhotoState("moves.json",moves);
        }
        notice.Text=moves.Count==0?"원래 위치로 되돌렸습니다.":$"위치가 달라진 사진 {moves.Count}건은 확인이 필요합니다.";
    }
}
