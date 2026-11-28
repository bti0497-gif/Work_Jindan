using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Jindan.Contracts;
using Jindan.Contracts.Drive;
using Microsoft.Win32;
namespace Jindan.Fluent.Shared;

public interface IProjectSection
{
    bool UsesProcessList => false;
    FrameworkElement Create(IProjectWorkspace workspace, IReadOnlyList<WorkRecord> processes, DateOnly today);
}

public static class ProjectPanels
{
    public static void Theme(FrameworkElement view) => view.Resources.MergedDictionaries.Add(new ResourceDictionary {
        Source=new Uri("/Jindan.Wpf.Shared;component/WorkspaceTheme.xaml",UriKind.Relative) });
    public static TextBlock Text(string text,int size=14) => new() { Text=text, FontSize=size, TextWrapping=TextWrapping.Wrap,
        Foreground=new SolidColorBrush(Color.FromRgb(30,49,65)), Margin=new Thickness(0,3,0,5) };
    public static Button Action(string caption,string style,RoutedEventHandler action)
    {
        var button=new Button {Content=caption}; button.SetResourceReference(FrameworkElement.StyleProperty,style);
        button.Click+=action; return button;
    }
    public static Border Card(UIElement content) => new() { Child=content, Background=Brushes.White, BorderBrush=Brushes.LightGray,
        BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(5), Padding=new Thickness(20,14,20,14), Margin=new Thickness(0,0,0,12) };

    public static async Task<bool> ConnectAsync(IProjectWorkspace workspace, Window owner,CancellationToken ct)
    {
        var host=new DirectoryInfo(AppContext.BaseDirectory);
        var root=host.Name=="host" && host.Parent?.Name=="modules" ? host.Parent.Parent!.FullName :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Deojon","Jindan");
        var path=Path.Combine(root,"config","project-drive.json");
        if(!File.Exists(path)){
            MessageBox.Show(owner,"설치 상태를 관리자에게 확인해 주세요.","드라이브 연결");return false;
        }
        await using var stream=File.OpenRead(path);
        if(stream.Length>64*1024)throw new InvalidDataException();
        using var json=await System.Text.Json.JsonDocument.ParseAsync(stream,cancellationToken:ct);
        var desktop=json.RootElement;
        await workspace.ConnectAsync(desktop.GetProperty("client_id").GetString()!,desktop.GetProperty("client_secret").GetString()!,ct);
        return true;
    }

    public static bool CanPreview(DriveEntry entry) => entry.Size is >0 and <= 16*1024*1024 &&
        entry.MimeType is "image/png" or "image/jpeg" or "image/bmp" or "image/tiff" or "image/gif";
    public static async Task<BitmapSource> ImageAsync(IProjectWorkspace workspace,DriveEntry entry,int edge,CancellationToken ct)
    {
        if(!CanPreview(entry)) throw new InvalidDataException();
        using var bytes=new MemoryStream();
        await workspace.DownloadAsync(entry.Id,bytes,ct);
        if(bytes.Length!=entry.Size) throw new InvalidDataException();
        bytes.Position=0;
        var frame=BitmapDecoder.Create(bytes,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        if((long)frame.PixelWidth*frame.PixelHeight>24_000_000) throw new InvalidDataException();
        bytes.Position=0;
        var image=new BitmapImage(); image.BeginInit();
        if(frame.PixelWidth>=frame.PixelHeight) image.DecodePixelWidth=Math.Min(edge,frame.PixelWidth);
        else image.DecodePixelHeight=Math.Min(edge,frame.PixelHeight);
        image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=bytes;image.EndInit();image.Freeze();return image;
    }
}
