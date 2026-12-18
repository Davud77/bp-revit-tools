using System.Windows;
using System.Windows.Controls;
using BotPlus.Openings.Core;

namespace BotPlus.Openings;

internal sealed partial class ManagerWindow
{
    readonly Button filterButton=new(){Content="Фильтры…",Margin=new Thickness(8,3,0,3),Padding=new Thickness(12,4,12,4)};
    readonly Dictionary<string,Func<Hole,string>> fields=new()
    {
        ["Раздел"]=h=>h.Discipline,["Задание"]=h=>h.Assignment,["Уровень"]=h=>h.LevelName,
        ["Тип отверстия"]=h=>h.ShapeText,["Размер, мм"]=h=>h.Size,["Основа"]=h=>h.OrientationText,
        ["Вырез"]=h=>h.CutStatus,["Шахта"]=h=>h.ShaftText
    };
    readonly Dictionary<string,string> filters=new();
    bool MatchesFilters(Hole h)=>filters.All(f=>fields[f.Key](h)==f.Value);

    void ChooseFilters()
    {
        var dialog=new Window{Title="Фильтры отверстий",Owner=this,Width=410,SizeToContent=SizeToContent.Height,
            MaxHeight=SystemParameters.WorkArea.Height-40,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        BotPlusTheme.Apply(dialog);
        var panel=new StackPanel{Margin=new Thickness(16)};
        dialog.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var boxes=new Dictionary<string,ComboBox>();
        foreach(var (name,get) in fields)
        {
            var values=data.Holes.Select(get).Distinct().Order().ToList();
            if(filters.TryGetValue(name,out var previous)&&!values.Contains(previous))values.Add(previous);
            var box=new ComboBox{Margin=new Thickness(0,3,0,9),MaxDropDownHeight=280,ItemsSource=values.Select(v=>v==""?"(Пусто)":v).Prepend("Все").ToList(),
                SelectedIndex=previous==null?0:values.IndexOf(previous)+1,Tag=values};
            boxes.Add(name,box);panel.Children.Add(Caption(name));panel.Children.Add(box);
        }
        var buttons=new WrapPanel();panel.Children.Add(buttons);
        buttons.Children.Add(Button("Применить",()=>dialog.DialogResult=true));
        buttons.Children.Add(Button("Сбросить",()=>{foreach(var box in boxes.Values)box.SelectedIndex=0;}));
        buttons.Children.Add(Button("Отмена",()=>dialog.DialogResult=false));
        if(dialog.ShowDialog()!=true)return;
        filters.Clear();
        foreach(var (name,box) in boxes)if(box.SelectedIndex>0)filters[name]=((List<string>)box.Tag)[box.SelectedIndex-1];
        filterButton.Content=filters.Count==0?"Фильтры…":$"Фильтры ({filters.Count})…";
        Filter();SetStatus($"Показано отверстий: {table.Items.Count}.");
    }
}
