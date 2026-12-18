using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Ac2Revit;

public partial class Launcher : Window
{
    [STAThread]
    public static void Main()
    {
        var app=new Application();
        app.Run(new Launcher());
    }

    public Launcher()
    {
        InitializeComponent();
        foreach(var item in TransferAction.All)
        {
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(new Image{Source=RibbonIcons.Make(item.Icon,16),Width=16,Height=16,Margin=new Thickness(0,0,7,0)});
            row.Children.Add(new TextBlock{Text=item.Label.Replace("\n"," "),FontSize=12,VerticalAlignment=VerticalAlignment.Center});
            var button=new Button{Content=row,Height=38,Margin=new Thickness(2),Padding=new Thickness(9,0,6,0),ToolTip=item.Hint,IsDefault=item.Id=="AcExport"};
            System.Windows.Automation.AutomationProperties.SetName(button,item.Label.Replace("\n"," "));
            button.Click+=async(_,_)=>await Invoke(item);
            (item.InRevit?Hosted:Standalone).Children.Add(button);
        }
    }

    readonly CancellationTokenSource lifetime=new();
    protected override void OnClosed(EventArgs e){lifetime.Cancel();base.OnClosed(e);}
    async Task Invoke(TransferAction action)
    {
        try
        {
            switch(action.Id)
            {
                case "AcExport": Run("");return;
                case "AcExchangeFolder": ExchangeServices.OpenFolder(ExchangeServices.Sessions);return;
                case "AcContinueSession":
                    var file=new OpenFileDialog{InitialDirectory=ExchangeServices.Sessions,Filter="Сохранённый сеанс Archicad|session.json"};
                    if(file.ShowDialog(this)==true)Run(file.FileName);
                    return;
            }
            Hosted.IsEnabled=false;
            using var self=Process.GetCurrentProcess();
            var hosts=Process.GetProcessesByName("Revit").Where(p=>p.SessionId==self.SessionId).ToArray();
            if(hosts.Length>1)throw new InvalidOperationException("Открыто несколько экземпляров Revit. Используйте ленту в нужном окне.");
            bool start=hosts.Length==0;
            if(start && action.NeedsDocument)throw new InvalidOperationException("Сначала откройте нужный проект в Revit 2026.");
            var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Autodesk","Revit 2026","Revit.exe");
            Status.Text=start?"Запуск Revit 2026…":"Подключение к Revit…";
            using var host=start?Process.Start(new ProcessStartInfo(exe){UseShellExecute=true})!:hosts[0];
            using var pipe=new NamedPipeClientStream(".",TransferAction.Pipe(host.Id),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(start?180000:4500,lifetime.Token);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(5000);
            byte[] data=[checked((byte)Array.IndexOf(TransferAction.All,action))];
            await pipe.WriteAsync(data,timeout.Token);
            if(await pipe.ReadAsync(data,timeout.Token)!=1 || data[0]!=1)throw new InvalidOperationException("Revit занят. Проверьте активное окно и повторите команду.");
            Status.Text="Продолжите в Revit 2026. Команда «"+action.Label.Replace("\n"," ")+"».";
            WindowState=WindowState.Minimized;
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception ex)
        {
            Status.Text="Команда не подтверждена.";
            MessageBox.Show(this,ex is TimeoutException?"Проверьте, что в Revit 2026 включён Ac2Revit той же версии и завершён запуск.":ex.Message,"BotPlus RT",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally{Hosted.IsEnabled=true;}
    }
    void Run(string session)
    {
        try
        {
            if(session.Length>0)session=ExchangeServices.CheckedPath(session);
            var dlg=new ExchangeWindow(new WindowInteropHelper(this).Handle,false,false,"",session);
            if(dlg.ShowDialog()!=true)return;
            var text=dlg.ExportOnly?"Файл IFC сохранён.":"Экспорт завершён. Для сборки откройте Revit и выберите готовую выгрузку.";
            if(dlg.RelationWarning.Length>0)text+="\n\n"+dlg.RelationWarning;
            if(MessageBox.Show(this,text+"\n\nОткрыть папку экспорта?","BotPlus RT",MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes)
                ExchangeServices.OpenFolder(dlg.ExportFolder);
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"BotPlus RT",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }
}
