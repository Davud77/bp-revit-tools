using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BotPlus.Openings.Core;

namespace BotPlus.Openings;

internal sealed partial class ManagerWindow
{
    void ConfigureCells()
    {
        foreach(var column in table.Columns)column.IsReadOnly=true;
        foreach(var path in new[]{nameof(Hole.ShapeText),nameof(Hole.Size)})
        {
            var old=table.Columns.Single(c=>c.SortMemberPath==path);
            table.Columns[table.Columns.IndexOf(old)]=new GeometryColumn(this,path==nameof(Hole.ShapeText))
            {
                Header=old.Header,SortMemberPath=path,MinWidth=path==nameof(Hole.Size)?130:145,
                ClipboardContentBinding=new Binding(path){Mode=BindingMode.OneWay}
            };
        }
        table.IsReadOnly=false;
        table.RowHeight=26;
        table.BeginningEdit+=(_,e)=>
        {
            if(e.Row.Item is Hole h&&(h.Imported||h.Deleted||h.DeletionRequested||h.GeometryUnresolved))
            {
                e.Cancel=true;
                SetStatus(h.Imported?"Измените задание в исходной модели.":"Проверьте состояние задания. Изменения в модели подтвердите через «Изменить → Положение и размеры».");
            }
        };
    }

    sealed class GeometryColumn(ManagerWindow owner,bool shape):DataGridColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell,object dataItem)
        {
            var panel=new Grid{Background=Brushes.Transparent,ToolTip=shape
                ?"Двойной щелчок или F2 — выбор формы. Потяните квадрат вниз для копирования формы."
                :"Двойной щелчок или F2 — Ø820 или 1000 × 700. Потяните квадрат вниз для копирования размера вместе с формой."};
            var label=new TextBlock{Margin=new Thickness(4,2,18,2),VerticalAlignment=VerticalAlignment.Center};
            label.SetBinding(TextBlock.TextProperty,new Binding(SortMemberPath));
            panel.Children.Add(label);
            if(shape)panel.Children.Add(new TextBlock{Text="▾",Margin=new Thickness(0,0,12,0),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center});
            var handle=new Border{Width=10,Height=10,Cursor=Cursors.Cross,VerticalAlignment=VerticalAlignment.Bottom,
                HorizontalAlignment=HorizontalAlignment.Right,ToolTip="Протянуть вниз",Focusable=false};
            handle.SetResourceReference(Border.BackgroundProperty,"BP.Accent");
            handle.SetBinding(UIElement.VisibilityProperty,new Binding("IsSelected"){Source=cell,Converter=new BooleanToVisibilityConverter()});
            handle.PreviewMouseLeftButtonDown+=(_,e)=>{e.Handled=true;owner.StartFill((Hole)cell.DataContext,shape);};
            panel.Children.Add(handle);
            return panel;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell,object dataItem)
        {
            var h=(Hole)dataItem;
            if(!shape)return new TextBox{Text=h.Size,MinWidth=110};
            var list=new ComboBox{ItemsSource=new[]{"Круглое","Прямоугольное"},SelectedIndex=h.Geometry.Shape==HoleShape.Round?0:1};
            list.DropDownClosed+=(_,_)=>list.Dispatcher.InvokeAsync(()=>
            {
                if(cell.IsEditing&&list.IsLoaded&&list.IsVisible)owner.table.CommitEdit(DataGridEditingUnit.Row,true);
            });
            return list;
        }

        protected override object PrepareCellForEdit(FrameworkElement element,RoutedEventArgs args)
        {
            element.Focus();
            if(element is TextBox box)
            {
                box.SelectAll();
                if(args is TextCompositionEventArgs input&&input.Text.Length>0){box.Text=input.Text;box.CaretIndex=box.Text.Length;}
                return box.Text;
            }
            var combo=(ComboBox)element;combo.IsDropDownOpen=true;
            return combo.SelectedIndex;
        }

        protected override bool CommitCellEdit(FrameworkElement element)
        {
            var h=(Hole)element.DataContext;
            try
            {
                if(element is TextBox box&&box.Text.Trim()==h.Size)return true;
                var g=element is ComboBox list
                    ? HoleDimensions.ConvertShape(h.Geometry,list.SelectedIndex==0?HoleShape.Round:HoleShape.Rectangle)
                    : HoleDimensions.Parse(h.Geometry,((TextBox)element).Text);
                if(g!=h.Geometry)owner.ApplyCells([(h,g)]);
                return true;
            }
            catch(InvalidOperationException error)
            {
                owner.SetStatus(error.Message);element.ToolTip=error.Message;
                element.Focus();return false;
            }
        }
    }

    void StartFill(Hole source,bool shape)
    {
        var rows=table.Items.Cast<Hole>().ToList();
        int start=rows.IndexOf(source),end=start;
        if(start<0||!table.CaptureMouse())return;
        table.Cursor=Cursors.Cross;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(85)};
        void Track()
        {
            var point=Mouse.GetPosition(table);
            if(point.Y>table.ActualHeight-12&&end<rows.Count-1)
            {
                table.ScrollIntoView(rows[end+1]);
                table.UpdateLayout();
            }
            int next=start;
            // At the bottom edge the cursor can be over the horizontal scroll bar.
            double x=Math.Clamp(point.X,1,Math.Max(1,table.ActualWidth-20));
            double y=Math.Min(point.Y,table.ActualHeight-2);
            for(int i=0;i<=20&&y-i>0;i+=4)
            {
                if(table.InputHitTest(new Point(x,y-i)) is DependencyObject hit&&
                    ItemsControl.ContainerFromElement(table,hit) is DataGridRow row)
                {
                    next=Math.Max(start,row.GetIndex());break;
                }
            }
            if(next==end||next>=rows.Count)return;
            while(end<next)table.SelectedItems.Add(rows[++end]);
            while(end>next)table.SelectedItems.Remove(rows[end--]);
            SetStatus($"Заполнение вниз • {end-start} строк. Esc — отменить.");
        }
        void Escape(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Escape){e.Handled=true;Finish(true);}
        }
        void Release(object sender,MouseButtonEventArgs e){e.Handled=true;Finish(false);}
        void Lost(object sender,MouseEventArgs e)=>Finish(true);
        void Finish(bool canceled)
        {
            timer.Stop();PreviewKeyDown-=Escape;table.PreviewMouseLeftButtonUp-=Release;
            table.LostMouseCapture-=Lost;table.ClearValue(CursorProperty);
            if(table.IsMouseCaptured)table.ReleaseMouseCapture();
            if(canceled||!table.Items.Cast<Hole>().SequenceEqual(rows))
            {SetStatus("Заполнение отменено.");return;}
            Track();
            FillRows(rows,start,end,shape);
        }
        table.PreviewMouseLeftButtonUp+=Release;table.LostMouseCapture+=Lost;PreviewKeyDown+=Escape;
        table.SelectedItems.Clear();table.SelectedItems.Add(source);
        timer.Tick+=(_,_)=>Track();timer.Start();
    }

    void FillRows(IReadOnlyList<Hole> rows,int start,int end,bool shape)
    {
        var source=rows[start];
        var changes=rows.Skip(start+1).Take(end-start).Select(h=>(h,g:shape
                ?HoleDimensions.ConvertShape(h.Geometry,source.Geometry.Shape)
                :HoleDimensions.CopySize(h.Geometry,source.Geometry))).Where(x=>x.g!=x.h.Geometry).ToList();
        ApplyCells(changes);
    }

    void ApplyCells(List<(Hole Original,HoleGeometry Geometry)> changes)
    {
        if(changes.Count==0){SetStatus("Нет изменений.");return;}
        controller.Request((_,registry)=>
        {
            HoleController.RequireProject(registry);
            var current=registry.Holes.ToDictionary(h=>h.Key);
            var actor=HoleStore.Actor(registry);
            var changed=new List<Hole>();
            int resets=0,cuts=0;
            foreach(var (before,g) in changes)
            {
                if(!current.TryGetValue(before.Key,out var h)||h.Revision!=before.Revision||h.Geometry!=before.Geometry||h.GeometryUnresolved)
                    throw new InvalidOperationException($"Задание {before.Mark} изменилось. Обновите реестр и проверьте геометрию.");
                bool approved=h.Approvals.Count>0;
                try{HoleWorkflow.Change(h,actor,g,registry.Project!.ToleranceFor(h.Geometry),"Правка в реестре отверстий");}
                catch(InvalidOperationException error){throw new InvalidOperationException($"{h.Mark}: {error.Message}",error);}
                if(approved&&h.Approvals.Count==0)resets++;
                if(h.CutIds.Count>0)cuts++;
                changed.Add(h);
            }
            if(resets>0||cuts>0)
            {
                string warning=$"Изменится заданий: {changed.Count}. Снятие согласований: {resets}.";
                if(cuts>0)warning+=$"\nСуществующие вырезы ({cuts}) нужно обновить через «Вырезы» после согласования.";
                if(MessageBox.Show(this,warning+"\nПродолжить?","Изменение отверстий",MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes){SetStatus("Изменения отменены.");return;}
            }
            controller.Save(registry,changed,"Правка в реестре");
            SetStatus($"Изменено отверстий: {changed.Count}.");
        });
    }
}
