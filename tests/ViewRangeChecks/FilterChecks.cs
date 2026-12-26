using BotPlus.RT;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class FilterChecks
{
    static IEnumerable<T> Find<T>(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var c=VisualTreeHelper.GetChild(root,i);
            if(c is T t) yield return t;
            foreach(var child in Find<T>(c)) yield return child;
        }
    }
    static void Check(bool ok,string name) { if (!ok) throw new Exception(name); }
    internal static void Run(string[] args)
    {
        Check(FreeTextNames.Rank("BP_M_Свободный текст", FreeTextNames.Family)==2, "exact family");
        Check(FreeTextNames.Rank("ВР_М_свободный  текст ", FreeTextNames.Family)==1, "Cyrillic and whitespace");
        Check(FreeTextNames.Rank("BP_M_Свободный текст 2", FreeTextNames.Family)==0, "avoid duplicate");
        Check(FreeTextNames.Rank("BP_Комментарий_50", FreeTextNames.Type)==0, "different type");
        Check(FreeTextNames.Rank("вр_комментарий_20", FreeTextNames.Type)==1, "preferred type");
        Console.WriteLine("PASS free text family and type names");
        // Separate wrappers, identical document value. Exercise nullable equality as in Idling.
        FilterViewKey<string>? current=new(new string('A',3),23);
        var sessions=new Dictionary<FilterViewKey<string>,int> { [current.Value]=1 };
        for(int i=0;i<1000;i++)
        {
            var next=new FilterViewKey<string>(new string('A',3),23);
            Check(current==next && sessions.ContainsKey(next),"Filter closed on idle");
        }
        Check(current!=new FilterViewKey<string>("AAA",24) &&
              current!=new FilterViewKey<string>("BBB",23),"Different view or document");
        SystemKey a=new("ADSK_М_Подпор","ДП 5"), b=new("ADSK_М_Подпор","ДП 10"), c=new("ADSK_М_Приток","П1");
        var source=new SystemFilterModel([new(1,[b],false,false),new(2,[a],false,false),new(3,[a,c],true,false),
            new(4,[b],false,true),new(5,[],false,false),new(6,[c],false,false)]);
        var m=source.Copy();
        Check(m.Keys.SequenceEqual([a,b,c]),"Unique and natural sort");
        m.Checked.Remove(a);
        Check(m.Visible(m.Members[2]) && !m.Visible(m.Members[1]) && source.Checked.Contains(a),"Shared equipment and snapshot");
        m.Insulation=false;
        Check(!m.Visible(m.Members[3]),"Insulation");
        m.Insulation=true;
        Check(SystemLabelLayout.Anchor(-50,30,150,30,100,100)==(50,30,100),"Clipped anchor");
        Check(SystemLabelLayout.Anchor(-10,30,-5,30,100,100)==null,"Outside");
        List<(double,double,double,double)> used=[];
        var x=SystemLabelLayout.Place(200,100,90,25,600,400,used);
        Check(x!=SystemLabelLayout.Place(200,100,90,25,600,400,used),"Overlapping labels");
        var extents=new FilterExtents();
        Check(extents.Axis(0,1)==null,"No section box for empty selection");
        extents.Include(-3,4,0); extents.Include(8,-2,0);
        Check(extents.Axis(0,1)==(-4,9) && extents.Axis(1,1)==(-3,5) &&
            extents.Axis(2,1)==(-1,1),"Padded section box including flat geometry");
        Check(extents.Axis(0,1,-1,6)==(-1,6) && extents.Axis(1,1,7,10)==null,"Existing section limits");
        int writes=0, commits=0;
        var w=new SystemFilterWindow(m,()=>writes++,()=>writes++,()=>commits++) { ShowActivated=false, WindowStartupLocation=WindowStartupLocation.Manual, Left=-10000, Top=-10000 };
        w.Show(); w.UpdateLayout();
        const string fitName="Включить 3D-границы";
        Check(!Find<CheckBox>(w).Any(c=>Equals(c.Content,fitName)),"Plan must not offer 3D bounds");
        var group=Find<CheckBox>(w).First(v=>v.ToolTip as string==a.Type);
        Check(group.IsChecked==null,"Partial group");
        if(args.Length>0)
        {
            var image=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(w);
            var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(args[0],"system-filter.png")); encoder.Save(stream);
        }
        group.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(m.Checked.Count==3 && writes==1,"Group selection");
        Find<TextBox>(w).Single().Text="ДП 10";
        w.UpdateLayout();
        void Click(string name)=>Find<Button>(w).Single(v=>v.Content as string==name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("Скрыть все");
        Check(m.Checked.SetEquals([a,c]),"Filtered batch");
        w.Pick(b); w.LabelAction(b,true);
        Check(m.Checked.SetEquals([b]) && !m.Unassigned,"Isolate");
        w.LabelAction(b,false); Check(!m.Checked.Any(),"Hide from label");
        Check(commits==0,"Preview must not persist changes");
        var before=writes;
        Click("Применить");
        Check(commits==1 && writes==before,"Apply must commit instead of preview");
        Click("Сбросить фильтр");
        Check(commits==1,"Reset must not commit");
        Check(m.Checked.Count==3 && m.Unassigned && m.Background,"Reset");
        w.Reload(new SystemFilterModel([new(2,[a],false,false)]));
        w.UpdateLayout();
        Check(w.Model.Keys.SequenceEqual([a]) && w.Model.Checked.SetEquals([a]),"Updated view baseline");
        var hidden=new SystemFilterModel([new(2,[a],false,false),new(3,[b],false,false,true),
            new(4,[a],false,true,true),new(5,[c],false,false,true),new(6,[new SystemKey("ADSK_М_Приток","П2")],false,false)]);
        w.Reload(hidden.Copy());
        w.Discover=()=>w.ShowHidden(true,hidden);
        var originalWrites=writes;
        Click("Показать скрытые системы");
        w.UpdateLayout();
        Check(w.Revealing && w.Model.Partial(a) && w.Model.Checked.SetEquals(hidden.Baseline) &&
            !w.Model.Visible(hidden.Members[2]) && writes==originalWrites,"Reveal must preserve baseline");
        var hiddenBox=Find<CheckBox>(w).Single(x=>x.Content is TextBlock t && t.Text==b.Name);
        Check(hiddenBox.IsChecked==false && ((TextBlock)hiddenBox.Content).Foreground is SolidColorBrush paint &&
            (paint.Color==Colors.Orange || paint.Color==Colors.SaddleBrown),"Hidden row color");
        if(args.Length>0)
        {
            var image=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(w);
            var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(args[0],"system-reveal.png")); encoder.Save(stream);
        }
        hiddenBox.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(w.Model.Restore.SetEquals([b]) && w.Model.Visible(hidden.Members[1]) &&
            !w.Model.Visible(hidden.Members[2]) && !w.Model.Visible(hidden.Members[3]),"Selective restore");
        var session=w.Model.WithoutPendingRestore();
        Check(!session.Checked.Contains(b) && session.Restore.Count==0 && !session.Visible(hidden.Members[1]),
            "Pending restoration must not leak into a later session");
        var copy=w.Model.Copy();
        w.RestoreKey(a);
        Check(w.Model.Visible(hidden.Members[2]) && !copy.Visible(hidden.Members[2]),"Partial restore and snapshot");
        Click("Завершить показ скрытых систем");
        Check(!w.Revealing && w.Model.Restore.SetEquals([a,b]) && commits==1,"Exit is not commit");
        Click("Сбросить фильтр");
        Check(w.Model.Checked.SetEquals(hidden.Baseline) && w.Model.Restore.Count==0,"Reset respects hidden baseline");
        w.Close();
        int previews=0;
        var volume=source.Copy();
        var three=new SystemFilterWindow(volume,()=>previews++,()=>{},()=>{},is3D:true) {
            ShowActivated=false, WindowStartupLocation=WindowStartupLocation.Manual, Left=-10000, Top=-10000 };
        three.Show(); three.UpdateLayout();
        var fit=Find<CheckBox>(three).Single(c=>Equals(c.Content,fitName));
        Check(fit.IsChecked==false && !volume.FitSectionBox,"Default 3D boundaries");
        fit.IsChecked=true;
        fit.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(volume.FitSectionBox && previews==1 && hidden.WithChoices(volume).FitSectionBox,"3D bounds preview and reveal");
        if(args.Length>0)
        {
            three.UpdateLayout();
            var image=new RenderTargetBitmap((int)three.ActualWidth,(int)three.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(three);
            var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(args[0],"system-section.png")); encoder.Save(stream);
        }
        Find<Button>(three).Single(b=>Equals(b.Content,"Сбросить фильтр")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(fit.IsChecked==false && !volume.FitSectionBox,"Reset clears 3D preview");
        three.Close();
        Console.WriteLine("PASS 3D section option, margin, clipping and reset");
        Console.WriteLine("PASS systems: projection, groups, search, shared equipment, isolation, reset");
    }
}
