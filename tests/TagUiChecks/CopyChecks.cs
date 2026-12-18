using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using BotPlus.RT;

namespace Autodesk.Revit.DB
{
    internal sealed class Document {}
    internal sealed record ElementId(int Value);
    internal sealed record Category(ElementId Id,string Name);
    internal sealed record Element(ElementId Id,Category Category);
}

namespace BotPlus.RT
{
    internal sealed record CopySource(Document Document,string Label)
    {
        public string Details => Label;
    }
    internal static class ElementCopy
    {
        internal static Element[] Collect(Document doc) => [new(new(12),new(new(10),"Стены"))];
    }
}

internal static class CopyChecks
{
    internal static void Run(Window owner)
    {
        var active=new Document();
        var link=new CopySource(new Document(),"Корпус А · ID 123");
        var target=new CopySource(active,"Водоснабжение (текущий)");
        var handle=new WindowInteropHelper(owner).Handle;
        var dialog=new CopyWindow(handle,"Копировать из связи",[link],[target],active,true);
        if(!dialog.Monitor||new CopyWindow(handle,"Копировать из проекта",[link],[target],active,false).Monitor)
            throw new Exception("Wrong monitor default");
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>
        {
            var window=Application.Current.Windows.Cast<Window>().Single(w=>w!=owner);
            var panel=(DockPanel)window.Content;
            var boxes=((Grid)panel.Children[0]).Children.OfType<StackPanel>().Select(s=>s.Children.OfType<ComboBox>().Single()).ToArray();
            if(!Equals(boxes[0].SelectionBoxItem,link.Label)||!Equals(boxes[1].SelectionBoxItem,target.Label))
                throw new Exception("Document caption mismatch");
            var check=panel.Children.OfType<CheckBox>().Single();
            if(check.IsChecked!=true || dialog.Source!=link || dialog.Destination!=target)throw new Exception("Initial link");
            check.IsChecked=false;
            if(dialog.Monitor||panel.Children.OfType<ListBox>().Single().Items.Count!=1)throw new Exception("Manual copy unavailable");
            window.DialogResult=false;
        }));
        dialog.Show();
        Console.WriteLine("PASS link captions, destination, monitor default and switching to ordinary copy");
    }
}
