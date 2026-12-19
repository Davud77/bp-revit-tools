using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using BotPlus.RT;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        TagWindowChecks.Run();
        var owner=new UIFramework.MainWindow{ShowActivated=false,ShowInTaskbar=false,Left=100,Top=100,Width=650,Height=200};
        owner.Show();owner.UpdateLayout();
        var ui=new Autodesk.Revit.UI.UIApplication{MainWindowHandle=new WindowInteropHelper(owner).Handle};
        using(var strip=TagOptionsBar.Show(ui,true))
        {
            Pump();
            var window=app.Windows.Cast<Window>().Single(w=>w!=owner);
            var selector=((StackPanel)window.Content).Children.OfType<ComboBox>().Single();
            if(selector.SelectedIndex!=0||!window.IsVisible)throw new Exception("Scope strip did not open with family selected");
            selector.SelectedIndex=1;
            if(TagCopyOptions.Current!=TagCopyScope.Category)throw new Exception("Category change not applied immediately");
            selector.SelectedIndex=2;
            if(TagCopyOptions.Current!=TagCopyScope.All)throw new Exception("All change not applied immediately");
            var previous=window.Left;owner.Left+=40;Pump();
            if(Math.Abs(window.Left-previous-40)>1)throw new Exception("Scope strip did not follow owner movement");
            if(((StackPanel)window.Content).Children.OfType<Button>().Any()||((StackPanel)window.Content).Children.OfType<CheckBox>().Any())
                throw new Exception("Unexpected confirmation or selection controls");
        }
        if(app.Windows.Count!=1||owner.BarVisible)throw new Exception("Scope strip or temporary options bar left open");
        owner.ShowOptionBar(true);
        using(var strip=TagOptionsBar.Show(ui,false))
        {
            Pump();var window=app.Windows.Cast<Window>().Single(w=>w!=owner);
            if(((StackPanel)window.Content).Children.OfType<ComboBox>().Any())throw new Exception("Copy scope leaked into matching");
        }
        if(!owner.BarVisible)throw new Exception("Previously visible options bar was hidden");
        owner.Width=1260;
        owner.UpdateLayout();
        int requests=0;
        using(var strip=new SelectionBar(ui.MainWindowHandle, ()=>requests++))
        {
            var model=new SelectionFilters(Enumerable.Range(1,523).Select(id=>id%2==0
                ? new SelectionRow(id,"Трубы","Труба",["ADSK_Водопровод_В1"],["Ø25"])
                : new SelectionRow(id,"Воздуховоды","Воздуховод",["П1"],["400×200"])).ToArray());
            strip.Display(model,523);
            Pump();
            var window=app.Windows.Cast<Window>().Single(w=>w!=owner);
            var panel=(DockPanel)window.Content;
            var buttons=((Grid)panel.Children[2]).Children.OfType<Button>().ToArray();
            if(!window.IsVisible||buttons.Length!=4||window.Left<owner.Left+300||window.Left+window.Width>owner.Left+owner.Width)
                throw new Exception($"Wrong filter position {window.Left} {window.Width}");
            CheckBox[] Items()
            {
                Pump();
                if(strip.Dropdown is not { IsOpen:true, Child:Border { IsVisible:true, Child:ScrollViewer { Content:StackPanel list } } })
                    throw new Exception("Dropdown failed to display");
                return list.Children.OfType<CheckBox>().ToArray();
            }
            foreach(var button in buttons)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var boxes=Items();
                if(boxes.Length!=3 || boxes[1].ActualHeight<=0)throw new Exception("Missing options");
                foreach(var box in boxes.Skip(1))
                {
                    box.IsChecked=true;
                    box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    strip.Display(model,model.Result().Length);
                    if(!Items().Contains(box))throw new Exception("Menu closed during multiselect");
                }
                strip.Dropdown!.IsOpen=false;
            }
            if(requests!=8||model.Choices.Any(set=>set.Count!=2))throw new Exception("Multi-select failed");
            ((Button)panel.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(model.Active||requests!=9)throw new Exception("Filter reset failed");
            strip.Display(null,2000);
            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(strip.Dropdown?.IsOpen!=true || requests!=10)throw new Exception("No loading popup");
            strip.Loaded(model);
            if(Items().Length!=3)throw new Exception("Popup didn't refresh");
            strip.Clear();
            if(window.IsVisible)throw new Exception("Selection strip did not hide");
        }
        Console.WriteLine("PASS selection strip layout, all four visible dropdowns, multi-select, deferred loading and reset");
        CheckSum(owner);
        CopyChecks.Run(owner);
        owner.Close();app.Shutdown();
        Console.WriteLine("PASS options strip: immediate scope changes, owner movement, no confirmation controls, matching and cleanup");
    }
    static void CheckSum(Window owner)
    {
        string path=System.IO.Path.Combine(AppContext.BaseDirectory,"sum-test.json");
        System.IO.File.Delete(path);
        System.IO.File.WriteAllText(path,"""{"Digits":4,"Factor":1.25,"Selected":["ADSK_Масса","length"]}""");
        for(int i=0;i<100;i++)
        {
            var legacy=SumPreferences.Load(path);
            if(legacy.Digits!=4||legacy.Factor!=1.25||legacy.Selected?.SetEquals(["ADSK_Масса","length"])!=true)
                throw new Exception("Legacy settings lost");
            legacy.Save(path);
        }
        foreach(string damaged in new[]{"{bad", "null", """{"Digits":"three","Factor":{},"Selected":"bad"}"""})
        {
            System.IO.File.WriteAllText(path,damaged);
            if(SumPreferences.Load(path)!=new SumPreferences())throw new Exception("Invalid settings handling");
        }
        System.IO.File.Delete(path);
        var length=new ParameterTotal("length","Длина","м");
        length.Add(12.125);length.Add(2.4);
        var mass=new ParameterTotal("mass","ADSK_Масса (тип)","кг");
        mass.Add(2.25,3);
        var comment=new ParameterTotal("note","Комментарии","");
        comment.AddText("Один");comment.AddText("Другой");
        if(mass.Row(new()).Value!="6,75"||comment.Row(new()).Value!="Разные значения"||comment.Row(new()).Adjusted!="")
            throw new Exception("Type or text aggregation failed");
        var data=new[]{mass,length,comment};
        var window=new ParameterSumWindow(path,()=>true){Owner=owner,ShowActivated=false,Height=370};
        window.ShowTotals(data,3,0);
        window.Show();Pump();
        var panel=(DockPanel)((Border)window.Content).Child;
        var table=panel.Children.OfType<DataGrid>().Single();
        var actions=panel.Children.OfType<StackPanel>().Single();
        var controls=panel.Children.OfType<DockPanel>().Last();
        var field=controls.Children.OfType<StackPanel>().Single().Children.OfType<TextBox>().Single();
        field.Text="1,2";
        if(table.Items.Count!=3||((SumRow)table.Items[1]).Adjusted!="17,43")throw new Exception("Factor");
        Pump();
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(700,370,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render((UIElement)window.Content);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using(var stream=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,"sum-preview.png")))png.Save(stream);
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(actions.Children.OfType<Button>().Last());
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>
        {
            var dialog=window.OwnedWindows.Cast<Window>().Single();
            var body=(DockPanel)dialog.Content;
            var boxes=(StackPanel)body.Children.OfType<ScrollViewer>().Single().Content;
            var buttons=body.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
            Click(buttons[1]);
            var check=(CheckBox)boxes.Children[1];
            check.IsChecked=true;
            check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Click(buttons.Last());
        }));
        Click(controls.Children.OfType<Button>().Single());
        window.Close();
        var saved=SumPreferences.Load(path);
        if(saved.Digits!=2||saved.Factor!=1.2||saved.Selected?.SetEquals(["length"])!=true)
            throw new Exception("Settings did not persist");
        var restored=new ParameterSumWindow(path,()=>true){Owner=owner,ShowActivated=false};
        restored.ShowTotals(data,3,0);
        restored.Show();Pump();
        var grid=((DockPanel)((Border)restored.Content).Child).Children.OfType<DataGrid>().Single();
        if(grid.Items.Count!=1||((SumRow)grid.Items[0]).Value!="14,53")throw new Exception("Restored parameter list or rounding");
        restored.Close();
        System.IO.File.Delete(path);
        Console.WriteLine("PASS parameter sum window, selection, coefficients, aggregation, rounding and settings reload");
    }

    static void Pump()
    {
        var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);
    }
}

namespace Autodesk.Revit.UI
{
    public sealed class UIApplication { public IntPtr MainWindowHandle {get;init;} }
    public enum UITheme { Light,Dark }
    public static class UIThemeManager { public static UITheme CurrentTheme=>UITheme.Light; }
}
namespace UIFramework
{
    public sealed class MainWindow:Window
    {
        static MainWindow? current;
        readonly Border m_optionBar=new(){Height=25,VerticalAlignment=VerticalAlignment.Top,Visibility=Visibility.Collapsed};
        public MainWindow(){current=this;Content=m_optionBar;}
        public static MainWindow getMainWnd()=>current!;
        public bool BarVisible=>m_optionBar.Visibility==Visibility.Visible;
        public void ShowOptionBar(bool visible){m_optionBar.Visibility=visible?Visibility.Visible:Visibility.Collapsed;UpdateLayout();}
    }
}
