using System.Windows;
using System.Windows.Controls;
using BotPlus.Openings.Core;

namespace BotPlus.Openings;

internal sealed partial class ManagerWindow
{
    bool ChoosePipeRow(List<CrossingCandidate> selected,OpeningStandards rules,out PipeRow? row,out bool swap)
    {
        if(selected.Any(c=>!c.IsPipe||!c.CanCreate)||selected.Select(c=>(c.LinkId,c.HostId)).Distinct().Count()!=1)
            throw new InvalidOperationException("Для одного прохода выберите новые пересечения труб с одной и той же основой.");
        var choices=OpeningStandards.Pipes.Where(r=>r.Count==selected.Count).ToArray();
        if(choices.Length==0)throw new InvalidOperationException("В таблице нет такого числа труб. Уточните проектный узел.");
        var dialog=new Window{Owner=this,Title="Трубы • СП 73.13330.2016, п. 4.5, приложение А",Width=580,
            SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        BotPlusTheme.Apply(dialog);
        var panel=new StackPanel{Margin=new Thickness(18)};dialog.Content=panel;
        panel.Children.Add(new TextBlock{Text=$"Труб в одном прямоугольном проходе: {selected.Count}. Подтвердите назначение и диаметры по проекту. Первый размер в стене — ширина, в перекрытии — вдоль стены крепления.",TextWrapping=TextWrapping.Wrap});
        var list=new ComboBox{ItemsSource=choices,Margin=new Thickness(0,12,0,8)};
        var rotate=new CheckBox{Content="Поменять оси таблицы для перекрытия",Visibility=selected[0].Geometry.Orientation==HoleOrientation.Floor?Visibility.Visible:Visibility.Collapsed};
        var preview=new TextBlock{Margin=new Thickness(0,12,0,12),TextWrapping=TextWrapping.Wrap};
        var apply=Button("Создать одно задание",()=>dialog.DialogResult=true);apply.IsEnabled=false;
        void Update()
        {
            apply.IsEnabled=false;
            if(list.SelectedItem is not PipeRow item)return;
            try
            {
                var size=rules.Size(item);
                var g=rules.FitPipes(item,selected.Select(c=>c.Geometry).ToList(),rotate.IsChecked==true);
                preview.Text=$"СП 73, прил. А, PDF {item.Page} • {item.Reference.A} × {item.Reference.B} мм. Проект • {size.A} × {size.B} мм.\nИтог с учётом габарита труб и проектных зазоров • {g.Width:0.##} × {g.Height:0.##} мм.\nПроверьте гильзы и противопожарные манжеты."+
                    (item.External?"\nВводы и выпуски требуют проверки грунта, зазоров и герметизации. Для ВК см. СП 30, п. 8.8 и раздел 15.":"")+
                    (item.Id=="mix2s"?"\nПроверьте размер 200 × 150 мм. Для меньшего числа стояков таблица задаёт большую ширину.":"");
                apply.IsEnabled=true;
            }
            catch(InvalidOperationException error){preview.Text=error.Message;}
        }
        list.SelectionChanged+=(_,_)=>Update();rotate.Click+=(_,_)=>Update();
        panel.Children.Add(list);panel.Children.Add(rotate);panel.Children.Add(preview);
        var buttons=new WrapPanel();buttons.Children.Add(apply);buttons.Children.Add(Button("Отмена",()=>dialog.DialogResult=false));panel.Children.Add(buttons);
        bool accepted=dialog.ShowDialog()==true;
        row=list.SelectedItem as PipeRow;swap=rotate.IsChecked==true;
        return accepted&&row!=null;
    }
}
