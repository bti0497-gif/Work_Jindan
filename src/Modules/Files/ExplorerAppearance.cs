using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Jindan.Contracts.Drive;
using W=System.Windows.Controls;
using SW=System.Windows;
using M=System.Windows.Media;

namespace Jindan.Modules.Files;

internal sealed class ExplorerAppearance : IValueConverter
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ShellInfo {
        public IntPtr Icon; public int Index; public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Display;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string Type;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path,uint attributes,out ShellInfo info,uint size,uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
    static readonly Dictionary<(bool,string,bool), (BitmapSource? Icon,string Type)> icons=[];
    internal static (BitmapSource? Icon,string Type) Description(DriveEntry entry,bool opened=false){
        var ext=Path.GetExtension(entry.Name).ToLowerInvariant();
        if(ext.Length>24 || ext.Any(c=> !char.IsLetterOrDigit(c) && c!='.')) ext="";
        var key=(entry.IsFolder,entry.IsFolder?"":ext,opened);
        if(icons.TryGetValue(key,out var found))return found;
        SHGetFileInfo("item"+key.Item2,entry.IsFolder?16u:128u,out var info,(uint)Marshal.SizeOf<ShellInfo>(),0x100u|0x400u|0x10u|(opened?2u:0u));
        BitmapSource? image=null;
        if(info.Icon!=IntPtr.Zero)try{image=Imaging.CreateBitmapSourceFromHIcon(info.Icon,SW.Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());image.Freeze();}finally{DestroyIcon(info.Icon);}
        return icons[key]=(image,string.IsNullOrWhiteSpace(info.Type)?(entry.IsFolder?"폴더":"파일"):info.Type);
    }
    public object? Convert(object value,Type target,object parameter,CultureInfo culture){
        if(value is bool expanded)return Description(new DriveEntry("folder","folder",DriveEntry.FolderMime),expanded).Icon;
        if(value is not DriveEntry e)return null;
        return parameter switch{
            "image"=>Description(e).Icon,"type"=>Description(e).Type,
            "size"=>e.IsFolder?"":$"{e.Size:N0} B",
            "date"=>e.ModifiedTime is {} t && t!=DateTimeOffset.UnixEpoch?t.ToLocalTime().ToString("yyyy-MM-dd HH:mm"):"",
            _=>e.Name
        };
    }
    public object ConvertBack(object value,Type type,object p,CultureInfo c)=>throw new NotSupportedException();
    internal static System.Windows.Data.Binding Field(string field)=>new("."){Converter=new ExplorerAppearance(),ConverterParameter=field};
    internal static SW.DataTemplate FileTemplate(int edge,bool tile,bool textUnder){
        var panel=new SW.FrameworkElementFactory(typeof(W.StackPanel));
        panel.SetValue(W.StackPanel.OrientationProperty,textUnder?W.Orientation.Vertical:W.Orientation.Horizontal);
        if(tile)panel.SetValue(SW.FrameworkElement.WidthProperty,textUnder?(double)edge+62:182d);
        var image=new SW.FrameworkElementFactory(typeof(W.Image));
        image.SetValue(SW.FrameworkElement.WidthProperty,(double)edge);image.SetValue(SW.FrameworkElement.HeightProperty,(double)edge);
        image.SetBinding(W.Image.SourceProperty,Field("image"));
        var frame=new SW.FrameworkElementFactory(typeof(W.Grid));frame.AppendChild(image);
        if(textUnder){var preview=new SW.FrameworkElementFactory(typeof(W.Image),"Thumbnail");
            preview.SetValue(SW.FrameworkElement.HeightProperty,(double)edge);frame.AppendChild(preview);}
        panel.AppendChild(frame);
        var name=new SW.FrameworkElementFactory(typeof(W.TextBlock));
        name.SetValue(SW.FrameworkElement.MarginProperty,new SW.Thickness(5,2,2,2));
        name.SetValue(SW.FrameworkElement.VerticalAlignmentProperty,SW.VerticalAlignment.Center);
        if(textUnder)name.SetValue(W.TextBlock.TextAlignmentProperty,SW.TextAlignment.Center);
        name.SetValue(W.TextBlock.TextTrimmingProperty,SW.TextTrimming.CharacterEllipsis);
        name.SetBinding(W.TextBlock.TextProperty,new System.Windows.Data.Binding("Name"));
        panel.AppendChild(name);
        var state=new SW.FrameworkElementFactory(typeof(W.TextBlock));
        var parent=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(ProjectExplorer),1);
        var bindings=new MultiBinding{Converter=new ProjectExplorer.StatusConverter()};
        bindings.Bindings.Add(new System.Windows.Data.Binding("."));bindings.Bindings.Add(new System.Windows.Data.Binding{RelativeSource=parent});bindings.Bindings.Add(new System.Windows.Data.Binding("Tag"){RelativeSource=parent});
        state.SetValue(SW.FrameworkElement.MarginProperty,new SW.Thickness(5,0,0,0));state.SetValue(W.TextBlock.ForegroundProperty,M.Brushes.SteelBlue);state.SetBinding(W.TextBlock.TextProperty,bindings);panel.AppendChild(state);
        return new SW.DataTemplate{VisualTree=panel};
    }
}
