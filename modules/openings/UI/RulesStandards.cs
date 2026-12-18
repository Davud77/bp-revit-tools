using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BotPlus.Openings.Core;
using Microsoft.Win32;

namespace BotPlus.Openings;

internal sealed partial class RulesWindow
{
    readonly TextBox roundAdd=Box(),addA=Box(),addB=Box(),limit=Box(),folder=new(){MinWidth=420};
    readonly CheckBox useTable=new(){Content="СП 73 • прямые проходы воздуховодов без изоляции"};
    readonly Dictionary<PipeRow,(TextBox A,TextBox B)> inputs=new();
    const string Sp73="SP-73.13330.2016.pdf";
    const string Sp30="sp_30.13330.2020_vnutrennij_vodoprovod_i_kanalizaciya_zdanij_snip_2.04.01-85.pdf";
    static string DefaultFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","New Folder With Items");

    void OpenPage(string file,int page)
    {
        try
        {
            string path=Path.GetFullPath(Path.Combine(folder.Text.Trim(),file));
            if(!File.Exists(path))throw new IOException("Укажите папку исходных PDF на вкладке «Источники». Не найден "+file);
            string edge=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Microsoft","Edge","Application","msedge.exe");
            if(File.Exists(edge))
            {
                var start=new ProcessStartInfo(edge){UseShellExecute=false};
                start.ArgumentList.Add(new Uri(path).AbsoluteUri+"#page="+page);
                Process.Start(start);
            }
            else Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
        }
        catch(Exception error){MessageBox.Show(this,error.Message,"Источник правила");}
    }

    void BuildStandards(TabControl tabs)
    {
        StackPanel Page(string name)
        {
            var panel=new StackPanel{Margin=new Thickness(12)};
            tabs.Items.Add(new TabItem{Header=name,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
            return panel;
        }
        Button Link(string label,string file,int page)
        {
            var button=new Button{Content=$"{label}  ↗  PDF {page}",Margin=new Thickness(0,5,6,3),Padding=new Thickness(8,4,8,4),HorizontalAlignment=HorizontalAlignment.Left};
            button.Click+=(_,_)=>OpenPage(file,page);return button;
        }
        void Note(StackPanel panel,string text)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,9)});
        var duct=Page("Воздуховоды и ЖБ");
        duct.Children.Add(useTable);
        Note(duct,"Прибавка в мм ко всему размеру. В таблице +150 мм означает 75 мм с каждой стороны. Затем действуют проектный минимум и округление вверх. Для изоляции и наклонных проходов действуют проектные зазоры.");
        void Field(string name,TextBox box)
        {
            var row=new WrapPanel();row.Children.Add(new TextBlock{Text=name,Width=385,VerticalAlignment=VerticalAlignment.Center});
            row.Children.Add(box);duct.Children.Add(row);
        }
        Field("Круглый воздуховод • прибавка к D (в СП 150)",roundAdd);
        Field("Прямоугольный • прибавка по ширине (в СП 150)",addA);
        Field("Прямоугольный • прибавка по высоте (в СП 150)",addB);
        duct.Children.Add(Link("СП 73.13330.2016 • п. 4.3, подготовка проходов",Sp73,5));
        duct.Children.Add(Link("СП 73.13330.2016 • приложение А, вентиляция",Sp73,28));
        Note(duct,"Изменённые прибавки считаются проектными. Если рабочая документация задаёт свои размеры, отключите таблицу и проверьте проектные зазоры.");
        Field("Проверка ЖБ • размер больше, мм (в СП 300)",limit);
        duct.Children.Add(Link("СП 430.1325800.2018 • п. 7.13","4293730490.pdf",36));
        Note(duct,"На вкладке «Проверки» можно отобрать отверстия по большей стороне или диаметру. Принадлежность основы к монолитному ЖБ и обрамление подтверждает КР. Для отверстий до 300 мм тоже есть требования к арматуре.");
        var pipes=Page("Трубы • прил. А");
        Note(pipes,"Для команды «Трубы по СП…». Выберите назначение вручную. Размеры в мм. Первый размер в стене — ширина, в перекрытии — вдоль стены крепления. В — водопровод, К — канализация. Изменения не заменяют исходные значения в столбце СП.");
        pipes.Children.Add(Link("СП 73.13330.2016 • п. 4.5, приоритет рабочей документации",Sp73,6));
        Note(pipes,"Назначение                                                Размеры проекта                     СП • страница");
        foreach(var row in OpeningStandards.Pipes)
        {
            var line=new WrapPanel();
            line.Children.Add(new TextBlock{Text=row.Title,Width=300,VerticalAlignment=VerticalAlignment.Center});
            var a=Box();var b=Box();a.Width=b.Width=65;
            inputs.Add(row,(a,b));line.Children.Add(a);line.Children.Add(b);
            line.Children.Add(Link($"{row.Reference.A} × {row.Reference.B}",Sp73,row.Page));pipes.Children.Add(line);
        }
        var refs=Page("Источники");
        var location=new WrapPanel();location.Children.Add(folder);
        var choose=new Button{Content="Папка PDF…",Margin=new Thickness(8,0,0,0)};
        choose.Click+=(_,_)=>{var picker=new OpenFolderDialog();if(picker.ShowDialog(this)==true)folder.Text=picker.FolderName;};
        location.Children.Add(choose);refs.Children.Add(location);
        Note(refs,"Номер после PDF — страница файла. В Edge открывается нужная страница. В другом просмотрщике перейдите к ней вручную. Редакции соответствуют выбранным файлам.");
        void Source(string label,string file,int page,string hint)
        {refs.Children.Add(Link(label,file,page));Note(refs,hint);}
        Source("ГОСТ 34059–2017 • табл. А.1, прим. 1, 2","nhqug12djwqokgrsvzw39a3oaygknkh8.pdf",21,"Проверить направление размеров и габариты противопожарных муфт.");
        Source("ГОСТ Р 59501–2021 • табл. А.1, прим. 1, 2","75149.pdf",22,"Справочная таблица. Размеры труб на предыдущей странице.");
        Source("СП 73.13330.2016 • п. 6.5.10",Sp73,20,"Для прохода воздуховода из полимерной плёнки проверить металлическую вставку.");
        Source("СП 73.13330.2016 • п. 6.1.14",Sp73,15,"Негорючая гильза, свободное перемещение трубы. Выступ над полом относится к гильзе.");
        Source("СП 30.13330.2020 • п. 11.5",Sp30,29,"Для водопровода +5–10 мм относится к внутреннему диаметру гильзы. Проверьте материал по СП 73 и проекту.");
        Source("СП 30.13330.2020 • п. 18.10, подп. б–д",Sp30,53,"Проверить заделку канализационного стояка и ограничения прокладки в автостоянках по применимой редакции.");
        Source("СП 30.13330.2020 • примечание к п. 18.10",Sp30,54,"Проверить звукоизоляционный кожух и фактический наружный габарит.");
        Source("СП 30.13330.2020 • п. 24.5",Sp30,70,"Для жилых и административных зданий проверить отсылку к п. 18.10.");
        Source("СП 30.13330.2020 • п. 18.37",Sp30,59,"Для выпусков водоотведения и водостоков см. также п. 8.8.");
        Source("СП 30.13330.2020 • п. 8.8",Sp30,21,"Для наружной стены подвала и фундамента нужны данные о грунте и узле ввода. Не применять общий размер без проверки.");
        Source("СП 30.13330.2020 • пп. 15.1.8, 15.2.3",Sp30,44,"Просадочные грунты и сейсмика требуют отдельных решений.");
        Source("СП 30.13330.2020 • п. 15.3.15",Sp30,46,"Для подрабатываемых территорий нужна расчётная деформация.");
        Source("СП 60.13330.2020 • п. 14.8","СП 60.13330.2020.pdf",76,"Проверить заделку и огнестойкость узла трубопровода.");
        Source("СП 60.13330.2020 • п. 14.24","СП 60.13330.2020.pdf",79,"Проверить гильзу и выступ над полом. Для полимерного дренажа в противопожарном перекрытии проверить манжету.");
        Source("СП 7.13130.2013 • п. 6.23","SP7131302013.pdf",16,"Для транзитных воздуховодов проверить огнестойкость, уплотнение и исключения для шахт.");
    }

    void LoadStandards(OpeningStandards s)
    {
        useTable.IsChecked=s.UseDuctTable;roundAdd.Text=s.RoundAddition.ToString();
        addA.Text=s.WidthAddition.ToString();addB.Text=s.HeightAddition.ToString();limit.Text=s.ConcreteLimit.ToString();
        folder.Text=string.IsNullOrWhiteSpace(s.PdfFolder)?DefaultFolder:s.PdfFolder;
        foreach(var (row,boxes) in inputs)
        {
            var size=s.Size(row);boxes.A.Text=size.A.ToString();boxes.B.Text=size.B.ToString();
        }
    }

    OpeningStandards ReadStandards()
    {
        var result=new OpeningStandards{UseDuctTable=useTable.IsChecked==true,PdfFolder=folder.Text.Trim(),
            RoundAddition=Parse(roundAdd,"D"),WidthAddition=Parse(addA,"A"),HeightAddition=Parse(addB,"Б"),
            ConcreteLimit=Parse(limit,"Порог проверки ЖБ")};
        foreach(var (row,boxes) in inputs)
        {
            var size=new OpeningSize(Parse(boxes.A,row.Title),Parse(boxes.B,row.Title));
            if(size!=row.Reference)result.Overrides.Add(row.Id,size);
        }
        result.Validate();return result;
    }
}
