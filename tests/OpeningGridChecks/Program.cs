using System.Windows;
using System.Windows.Controls;
using BotPlus.Openings.Core;

namespace BotPlus.Openings;

internal sealed class Registry
{
    internal HoleProject Project {get;}=new();
    internal List<Hole> Holes {get;}=[];
}

internal static class HoleStore
{
    internal static Actor Actor(Registry registry)=>new("test",Role.Admin);
}

internal sealed class HoleController
{
    internal Registry Registry=new();
    internal int Saves;
    internal void Request(Action<object,Registry> action)=>action(this,Registry);
    internal static void RequireProject(Registry registry){}
    internal void Save(Registry registry,List<Hole> changed,string title)=>Saves++;
}

internal sealed partial class ManagerWindow:Window
{
    readonly DataGrid table=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false};
    readonly HoleController controller=new();
    Registry data=>controller.Registry;
    void Filter(){}
    void SetStatus(string message)=>Console.WriteLine(message);
    static Button Button(string title,Action action)=>new(){Content=title};
    static TextBlock Caption(string text)=>new(){Text=text};
    [STAThread]
    static void Main()
    {
        var w=new ManagerWindow{Width=480,Height=200,ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        try{w.Run();}
        finally{w.Close();}
    }

    void Run()
    {
        RulesWindow.VerifyEditor();
        BotPlusTheme.Apply(this);
        Content=table;
        foreach(string path in new[]{"Mark","ShapeText","Size"})table.Columns.Add(new DataGridTextColumn{SortMemberPath=path,Header=path});
        ConfigureCells();
        var h=HoleWorkflow.Create(data.Project,HoleStore.Actor(data),new HoleGeometry(),"ОВ","1","Этаж 1",0);
        data.Holes.Add(h);table.ItemsSource=data.Holes;Show();UpdateLayout();
        FrameworkElement Edit(int i)
        {
            table.CurrentCell=new DataGridCellInfo(h,table.Columns[i]);
            if(!table.BeginEdit())throw new Exception("Cannot edit "+i);
            table.UpdateLayout();
            return table.Columns[i].GetCellContent(h);
        }
        if(!table.Columns[0].IsReadOnly)throw new Exception("Unlocked mark");
        ((TextBox)Edit(2)).Text="0";
        if(table.CommitEdit(DataGridEditingUnit.Row,true))throw new Exception("Invalid input accepted");
        table.CancelEdit(DataGridEditingUnit.Row);
        ((TextBox)Edit(2)).Text="710х460";
        if(!table.CommitEdit(DataGridEditingUnit.Row,true)||h.Geometry.Width!=710||controller.Saves!=1)throw new Exception("Size edit failed");
        ((ComboBox)Edit(1)).SelectedIndex=0;
        if(!table.CommitEdit(DataGridEditingUnit.Row,true)||h.Geometry.Shape!=HoleShape.Round||h.Geometry.Diameter!=710||controller.Saves!=2)
            throw new Exception("Shape edit failed");
        filters["Тип отверстия"]="Круглое";filters["Раздел"]="ОВ";
        if(!MatchesFilters(h))throw new Exception("Missing result");
        filters["Уровень"]="Этаж 2";
        if(MatchesFilters(h))throw new Exception("Unexpected result");
        Hole Add(string mark)
        {
            var row=HoleWorkflow.Create(data.Project,HoleStore.Actor(data),new HoleGeometry(),"ОВ","1","Этаж 1",0,mark);
            data.Holes.Add(row);return row;
        }
        var hidden=Add("1");var last=Add("2");var second=Add("3");
        FillRows([h,second,last],0,1,false);
        if(second.Geometry.Shape!=HoleShape.Round||second.Geometry.Diameter!=710||second.Geometry.Width!=300||last.Geometry.Shape!=HoleShape.Rectangle||hidden.Geometry.Shape!=HoleShape.Rectangle)
            throw new Exception("Fill ignored visible order");
        FillRows([h,second,last],0,2,true);
        if(last.Geometry.Shape!=HoleShape.Round||last.Geometry.Diameter!=300||hidden.Geometry.Shape!=HoleShape.Rectangle)
            throw new Exception("Shape fill overwrote size or hidden row");
        Console.WriteLine("PASS WPF registry edit, validation, cancel, shape, filters and visible range fill");
    }
}

internal sealed partial class RulesWindow
{
    internal static void VerifyEditor()
    {
        var settings=new OpeningStandards{WidthAddition=182,PdfFolder="Test"};
        settings.Overrides.Add("heat1",new(175,155));
        var w=new RulesWindow(new CrossingOptions{Standards=settings}){Opacity=0,ShowActivated=false};
        try
        {
            w.Show();w.UpdateLayout();
            if(w.ReadStandards().Overrides["heat1"]!=new OpeningSize(175,155)||w.inputs.Count!=21)throw new Exception("Rules editor load");
            w.addA.Text="180,5";w.inputs[OpeningStandards.Pipes[0]].B.Text="180";
            var changed=w.ReadStandards();
            if(changed.WidthAddition!=180.5||changed.Overrides["heat1"].B!=180||settings.Overrides["heat1"].B!=155)throw new Exception("Rule edit isolation");
            w.Load(new CrossingOptions());
            if(w.ReadStandards().Overrides.Count!=0||w.ReadStandards().WidthAddition!=150)throw new Exception("Rule reset");
            Console.WriteLine("PASS standards editor load, overrides and reset");
        }
        finally{w.Close();}
    }
}
