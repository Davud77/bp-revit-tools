using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var assembly=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        if(assembly.GetReferencedAssemblies().Any(a=>a.Name!.StartsWith("RevitAPI")))throw new Exception("Unexpected Revit dependency");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var main=(Window)Activator.CreateInstance(assembly.GetType("Ac2Revit.Launcher")!)!;
        var handle=new System.Windows.Interop.WindowInteropHelper(main).EnsureHandle();
        void Render(Window window,string name,int width,int height)
        {
            var content=(FrameworkElement)window.Content;
            content.Measure(new Size(width,height));
            content.Arrange(new Rect(0,0,width,height));
            content.UpdateLayout();
            var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            var bg=new DrawingVisual();
            using(var dc=bg.RenderOpen())dc.DrawRectangle(window.Background,null,new Rect(0,0,width,height));
            bmp.Render(bg);bmp.Render(content);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var file=File.Create(Path.Combine(args[1],name+".png"));encoder.Save(file);
        }
        Render(main,"launcher",576,258);
        var core=Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(assembly.Location)!,"BotPlus.Ac2Revit.Core.dll"));
        if(core.GetReferencedAssemblies().Any(a=>a.Name!.StartsWith("RevitAPI")) || assembly.GetType("Ac2Revit.ExchangeWindow")!=null)
            throw new Exception("Expected one shared export core without Revit dependencies");
        var window=core.GetType("Ac2Revit.ExchangeWindow")!;
        var export=(Window)Activator.CreateInstance(window,handle,false,false,"","")!;
        Render(export,"export",832,860);
        if(args.Length>2)
        {
            var resume=(Window)Activator.CreateInstance(window,handle,false,false,"",args[2])!;
            Render(resume,"resume",832,860);
            resume.Close();
        }
        export.Close();main.Close();
        Console.WriteLine("PASS standalone WPF launcher and exchange windows");
    }
}
