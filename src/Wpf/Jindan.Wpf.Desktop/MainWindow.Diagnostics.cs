using System.IO;
using System.Windows;
using Microsoft.Win32;
using Jindan.Contracts;
using Jindan.Infrastructure;

namespace Jindan.Fluent.Desktop;

public partial class MainWindow
{
    private async void BundleDiagnostics(object sender,RoutedEventArgs e)
    {
        try{
            var transfer=new DiagnosticTransfer(DiagnosticLog.DirectoryPath);
            var files=await Task.Run(transfer.Closed);
            if(files.Count==0){MessageBox.Show(this,"묶을 수 있는 종료 로그가 없습니다.","진단 로그");return;}
            var list=new System.Windows.Controls.ListBox{ItemsSource=files.Select(f=>$"{f.Name}   {f.Size:N0} B")};
            var dialog=new Window{Owner=this,Title=$"진단 로그 묶음 · {files.Count}개",Width=650,Height=390,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            var panel=new System.Windows.Controls.DockPanel();
            var accept=new System.Windows.Controls.Button{Content="이 파일들로 묶음 만들기"};
            accept.Click+=(_,_)=>dialog.DialogResult=true;
            System.Windows.Controls.DockPanel.SetDock(accept,System.Windows.Controls.Dock.Bottom);panel.Children.Add(accept);panel.Children.Add(list);dialog.Content=panel;
            if(dialog.ShowDialog()!=true)return;
            var save=new SaveFileDialog{Filter="ZIP (*.zip)|*.zip",FileName=$"진단로그-{DateTime.Now:yyyyMMdd-HHmmss}.zip"};
            if(save.ShowDialog(this)==true)await Task.Run(()=>transfer.Bundle(save.FileName,files));
        }catch(Exception error){DiagnosticLog.Caught("host",error);MessageBox.Show(this,"묶음을 저장하지 못했습니다. 저장 위치와 진단 로그를 확인하세요.");}
    }
}
