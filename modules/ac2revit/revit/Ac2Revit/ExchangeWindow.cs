using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using BotPlus.Shared;
using Microsoft.Win32;

namespace Ac2Revit;

/// <summary>Modal UI with an asynchronous local worker; only the command uses Revit API.</summary>
internal sealed class ExchangeWindow : Window
{
    volatile bool restoringSelection;
    readonly TextBox port=new(){Text="19723",Width=82,VerticalContentAlignment=VerticalAlignment.Center};
    readonly Button connect=new(){Content="Подключиться",Padding=new Thickness(14,5,14,5)};
    readonly TextBlock source=new(){Text="Подключение к Archicad…",TextWrapping=TextWrapping.Wrap};
    readonly ComboBox translators=new(){MinHeight=30};
    readonly ComboBox exportMode=new(){MinHeight=30,SelectedIndex=0};
    readonly CheckBox prepareOnly=new(){IsChecked=true,Margin=new Thickness(0,8,0,6),
        Content="Быстрое продолжение — подготовить Revit без отдельной копии IFC по слоям"};
    readonly CheckBox zoneDetails=new(){IsChecked=false,Margin=new Thickness(0,6,0,4),
        Content="Подробные связи границ помещений (медленно, для проверки примыканий)"};
    readonly ComboBox assembly=new(){MinHeight=30};
    public AssemblyMode BuildMode=>Mode=="combined" && assembly.SelectedIndex==1?AssemblyMode.Frame:AssemblyMode.Full;
    readonly ComboBox layerCombinations=new(){MinHeight=30,IsEnabled=false};
    sealed record LayerCombinationOption(string Guid,string Name)
    {
        public override string ToString()=>Name;
    }
    readonly Dictionary<string,CheckBox> exportKinds=[];
    readonly WrapPanel categories=new(){Margin=new Thickness(0,6,0,6)};
    readonly CheckBox properties=new(){Content="Пользовательские свойства элементов (увеличивает время экспорта)",Margin=new Thickness(0,10,0,6)};
    readonly CheckBox gdl=new(){Content="Все GDL-параметры — отдельный архив (может занять несколько ГБ)",Margin=new Thickness(0,0,0,6),ToolTip="Полные параметры сохраняются в source/raw; JSON содержит ссылки с SHA-256. Для построения геометрии этот флажок не требуется."};
    readonly CheckBox newProject=new(){Content="Собрать в новом проекте Revit",IsChecked=true,Margin=new Thickness(0,6,0,6)};
    readonly TextBox template=new(){MinHeight=28,VerticalContentAlignment=VerticalAlignment.Center};
    readonly Button browse=new(){Content="Шаблон…",Padding=new Thickness(10,3,10,3)};
    readonly TextBox log=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(8),FontFamily=new FontFamily("Consolas")};
    readonly Button run=new(){MinWidth=190,Padding=new Thickness(14,8,14,8),IsEnabled=false};
    readonly Button cancel=new(){Content="Закрыть",MinWidth=90,Padding=new Thickness(14,8,14,8),Margin=new Thickness(8,0,0,0)};
    readonly ProgressBar progress=new(){Height=4,Margin=new Thickness(0,8,0,8)};
    JsonElement? connection;
    CancellationTokenSource? cancellation;
    bool busy;
    readonly bool build;
    readonly bool hasProject;
    string resumeSession;
    public string PipelinePath {get;private set;}="";
    public string ExportFolder {get;private set;}="";
    public bool ExportOnly {get;private set;}
    public string RelationWarning {get;private set;}="";
    string Mode=>exportMode.SelectedIndex switch{1=>"json",2=>"ifc",_=>"combined"};
    public bool CreateNewProject=>newProject.IsChecked==true;
    public string TemplatePath=>template.Text.Trim();
    readonly TextBox outputPath=new(){Margin=new Thickness(0,0,8,0),VerticalContentAlignment=VerticalAlignment.Center};
    string defaultOutput="";
    readonly Button outputBrowse=new(){Content="Обзор…",Padding=new Thickness(12,4,12,4)};
    public string OutputPath=>outputPath.Text.Trim();

    public ExchangeWindow(IntPtr owner,bool buildAfter,bool hasProject,string defaultTemplate,string resumeSession="")
    {
        build=buildAfter;this.hasProject=hasProject;this.resumeSession=resumeSession;
        Title="BotPlus Ac2Revit — "+(resumeSession.Length>0?"Продолжить сеанс":build?"Перенос модели":"Экспорт из Archicad");
        Width=850;Height=Math.Min(920,SystemParameters.WorkArea.Height-24);MinWidth=720;MinHeight=Math.Min(720,Height);WindowStartupLocation=WindowStartupLocation.CenterOwner;
        new WindowInteropHelper(this){Owner=owner};BotPlusTheme.Apply(this);log.SetResourceReference(BackgroundProperty,"BP.Input");
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        bottom.Children.Add(progress);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        bottom.Children.Add(buttons);buttons.Children.Add(run);buttons.Children.Add(cancel);
        run.Content=resumeSession.Length>0?(build?"Подготовить и собрать":"Продолжить экспорт"):build?"Экспортировать и собрать":"Экспортировать";
        var top=new StackPanel();var scroll=new ScrollViewer{Content=top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=Math.Max(280,Height-214)};DockPanel.SetDock(scroll,Dock.Top);root.Children.Add(scroll);
        top.Children.Add(new TextBlock{Text=resumeSession.Length>0?(build?"Сохранённые JSON + IFC → модель Revit":"Продолжение экспорта без сборки RVT"):build?"Открытый Archicad → JSON + IFC → модель Revit":"Экспорт из Archicad · JSON и IFC",FontSize=14,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,12)});
        var ports=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,12)};top.Children.Add(ports);
        ports.Children.Add(new TextBlock{Text="Tapir · 127.0.0.1 : ",VerticalAlignment=VerticalAlignment.Center});ports.Children.Add(port);
        connect.Margin=new Thickness(10,0,0,0);ports.Children.Add(connect);
        top.Children.Add(new Border{Padding=new Thickness(12),Child=source,Margin=new Thickness(0,0,0,12)}.Themed(Border.BackgroundProperty,"BP.Panel").Themed(Border.BorderBrushProperty,"BP.Border"));
        exportMode.Items.Add("JSON + IFC — комбинированный перенос");exportMode.Items.Add("Только JSON — параметры и нативные адаптеры");exportMode.Items.Add("Только IFC — сохранить файл для обмена");exportMode.SelectedIndex=0;
        top.Children.Add(exportMode);
        if(resumeSession.Length==0)
        {
            top.Children.Add(new TextBlock{Text="Комбинация слоёв Archicad",Margin=new Thickness(0,8,0,4)});
            layerCombinations.ToolTip="В экспорт попадут элементы на слоях, видимых в выбранной сохранённой комбинации.";
            top.Children.Add(layerCombinations);
            top.Children.Add(new TextBlock{Text="Для IFC включается выбранная комбинация на плане Archicad. Выгружаются видимые элементы всех этажей. Категории при этом влияют на JSON и сборку. Для автопереключения нужен сохранённый план с этой комбинацией.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,4)});
        }
        var scope=new Expander{Header="Элементы экспорта — по умолчанию все",Content=categories,IsExpanded=true,Margin=new Thickness(0,8,0,4)};top.Children.Add(scope);
        foreach(var (kind,label) in new[]{("Wall","Стены"),("Slab","Перекрытия"),("Door","Двери"),("Window","Окна"),("Zone","Помещения"),("Column","Колонны"),("Beam","Балки"),("Roof","Кровли"),("Mesh","Рельеф"),("Morph","Морфы"),("Stair","Лестницы"),("Railing","Ограждения"),("CurtainWall","Витражи"),("Object","Объекты"),("Shell","Оболочки"),("Skylight","Световые люки"),("Lamp","Светильники"),("Opening","Проёмы"),("Grid","Оси IFC"),("Dimension","Нативные размеры")})
        {var box=new CheckBox{Content=label,IsChecked=true,Margin=new Thickness(0,3,16,3),MinWidth=130};exportKinds[kind]=box;categories.Children.Add(box);}
        if(resumeSession.Length>0){exportMode.IsEnabled=false;scope.IsEnabled=false;using var saved=JsonDocument.Parse(File.ReadAllText(resumeSession));exportMode.SelectedIndex=saved.RootElement.S("exportMode") switch{"json"=>1,"ifc"=>2,_=>0};}
        top.Children.Add(new TextBlock{Text=resumeSession.Length>0?"Подготовка сохранённых JSON и IFC":"IFC-транслятор Archicad",Margin=new Thickness(0,0,0,5)});top.Children.Add(translators);
        if(resumeSession.Length>0)translators.Visibility=Visibility.Collapsed;
        top.Children.Add(new TextBlock{Text=resumeSession.Length>0?"При неполном чтении метаданные будут дозагружены после сверки модели. Если захват не завершён, откройте исходный PLN. Готовый IFC используется повторно.":"Отбор выполняется до чтения геометрии. Для привязки координат и проёмов могут понадобиться служебные стены. Во время экспорта не редактируйте Archicad.",TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,6,0,0)});
        if(resumeSession.Length==0)top.Children.Add(zoneDetails);
        else if(File.Exists(Path.Combine(Path.GetDirectoryName(resumeSession)!,"capture.json")))
        {
            using var state=JsonDocument.Parse(File.ReadAllText(resumeSession));
            if(!state.RootElement.B("preFilterIfc") && state.RootElement.TryGetProperty("layerCombination",out _))
                top.Children.Add(prepareOnly);
        }
        top.Children.Add(properties);
        top.Children.Add(gdl);
        if(resumeSession.Length>0){properties.Visibility=Visibility.Collapsed;gdl.Visibility=Visibility.Collapsed;}
        if(build)
        {
            top.Children.Add(new TextBlock{Text="Режим сборки",Margin=new Thickness(0,6,0,4)});
            assembly.Items.Add("Полная сборка — с выбором категорий");
            assembly.Items.Add("Быстрый каркас — новый RVT с вырезами под двери и окна");
            assembly.SelectedIndex=0;assembly.IsEnabled=Mode=="combined";top.Children.Add(assembly);
            top.Children.Add(new TextBlock{Text="Для второго этапа оставьте все нужные категории экспорта. Позже откройте RVT и нажмите «Донасытить модель». Сохраните папку сеанса.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)});
            assembly.SelectionChanged+=(_,_)=>{if(BuildMode==AssemblyMode.Frame)newProject.IsChecked=true;newProject.IsEnabled=!busy && hasProject && BuildMode!=AssemblyMode.Frame;};
            top.Children.Add(new TextBlock{Text="Файл импортируемой модели RVT",Margin=new Thickness(0,4,0,4)});
            outputPath.Text=defaultOutput=ExchangeServices.DefaultModelPath("");
            var destination=new DockPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(outputBrowse,Dock.Right);destination.Children.Add(outputBrowse);destination.Children.Add(outputPath);top.Children.Add(destination);
            outputBrowse.Click+=(_,_)=>{var dialog=new SaveFileDialog{Filter="Модель Revit|*.rvt",FileName=OutputPath,OverwritePrompt=false};if(dialog.ShowDialog(this)==true)outputPath.Text=dialog.FileName;};
            newProject.IsEnabled=hasProject;top.Children.Add(newProject);
            string preferred=ExchangeServices.ProjectTemplate(defaultTemplate);
            if(resumeSession.Length>0 && File.Exists(resumeSession))
            {
                using var saved=JsonDocument.Parse(File.ReadAllText(resumeSession));
                // An explicit empty choice means a metric project. Preserve it,
                // and let Export explain a missing template instead of silently
                // substituting a different one after the memory handoff.
                if(saved.RootElement.TryGetProperty("templatePath",out var selected))preferred=selected.GetString()??"";
                if(saved.RootElement.TryGetProperty("outputRvt",out var savedOutput))outputPath.Text=savedOutput.GetString()??outputPath.Text;
            }
            template.Text=preferred;
            var target=new DockPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(browse,Dock.Right);target.Children.Add(browse);target.Children.Add(template);top.Children.Add(target);
            top.Children.Add(new TextBlock{Text="Шаблон нового проекта: оставьте пустым для метрического проекта Revit. Для сопоставления штриховок используйте ваш архитектурный шаблон.",TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,0,0,8)});
        }
        top.Children.Add(new TextBlock{Text="Журнал выполнения",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,6)});
        root.Children.Add(log);
        connect.Click+=async(_,_)=>await Connect();
        run.Click+=async(_,_)=>await Export();
        cancel.Click+=(_,_)=>{
            if(!busy){Close();return;}
            if(restoringSelection){Log("Дождитесь окончания записи IFC и восстановления выделения в Archicad.");return;}
            cancellation?.Cancel();cancel.IsEnabled=false;
        };
        browse.Click+=(_,_)=>{var d=new OpenFileDialog{Filter="Шаблон Revit|*.rte",Title="Шаблон нового проекта"};if(d.ShowDialog(this)==true)template.Text=d.FileName;};
        newProject.Checked+=(_,_)=>{template.IsEnabled=true;browse.IsEnabled=true;outputPath.IsEnabled=true;outputBrowse.IsEnabled=true;};
        newProject.Unchecked+=(_,_)=>{template.IsEnabled=false;browse.IsEnabled=false;outputPath.IsEnabled=false;outputBrowse.IsEnabled=false;};
        port.TextChanged+=(_,_)=>{connection=null;run.IsEnabled=false;layerCombinations.IsEnabled=false;};
        Closing+=OnClosing;
        Loaded+=async(_,_)=>await Connect();
        void UpdateCategories()
        {
            bool byLayers=layerCombinations.SelectedItem is LayerCombinationOption layer && layer.Guid.Length>0;
            scope.Visibility=byLayers && Mode=="ifc"?Visibility.Collapsed:Visibility.Visible;
            scope.Header=byLayers?"Категории JSON и сборки":"Элементы экспорта — по умолчанию все";
        }
        layerCombinations.SelectionChanged+=(_,_)=>UpdateCategories();
        exportMode.SelectionChanged+=(_,_)=>{UpdateCategories();assembly.IsEnabled=!busy && Mode=="combined";if(Mode!="combined")assembly.SelectedIndex=0;zoneDetails.IsEnabled=!busy && Mode!="ifc";translators.IsEnabled=!busy && Mode!="json";properties.IsEnabled=!busy && Mode!="ifc";gdl.IsEnabled=properties.IsEnabled;run.Content=Mode=="ifc"?"Экспортировать IFC":build?"Экспортировать и собрать":"Экспортировать";};
    }
    void Log(string line)=>Dispatcher.BeginInvoke(new Action(()=>{log.AppendText(line+Environment.NewLine);log.ScrollToEnd();}));
    void SetBusy(bool value)
    {
        prepareOnly.IsEnabled=!value;
        if(!value)restoringSelection=false;
        busy=value;connect.IsEnabled=!value;port.IsEnabled=!value;translators.IsEnabled=!value && resumeSession.Length==0;properties.IsEnabled=!value;gdl.IsEnabled=!value;
        exportMode.IsEnabled=!value && resumeSession.Length==0;categories.IsEnabled=!value && resumeSession.Length==0;
        layerCombinations.IsEnabled=!value && connection!=null && resumeSession.Length==0 && layerCombinations.Items.Count>1;
        translators.IsEnabled=translators.IsEnabled && Mode!="json";properties.IsEnabled=properties.IsEnabled && Mode!="ifc";gdl.IsEnabled=properties.IsEnabled;
        run.IsEnabled=!value && connection!=null;newProject.IsEnabled=!value && hasProject && BuildMode!=AssemblyMode.Frame;
        zoneDetails.IsEnabled=!value && Mode!="ifc";
        assembly.IsEnabled=!value && Mode=="combined";
        template.IsEnabled=!value && newProject.IsChecked==true;browse.IsEnabled=template.IsEnabled;
        outputPath.IsEnabled=!value && newProject.IsChecked==true;outputBrowse.IsEnabled=outputPath.IsEnabled;
        cancel.IsEnabled=true;cancel.Content=value?"Остановить":"Закрыть";progress.IsIndeterminate=value;
    }
    async Task Connect()
    {
        if(busy)return;
        connection=null;translators.Items.Clear();layerCombinations.Items.Clear();layerCombinations.IsEnabled=false;
        if(!int.TryParse(port.Text,out int number)||number<1024||number>65535){source.Text="Введите правильный порт Tapir.";return;}
        SetBusy(true);source.Text="Чтение открытого проекта Archicad…";
        cancellation=new CancellationTokenSource();
        try
        {
            if(resumeSession.Length>0 && File.Exists(Path.Combine(Path.GetDirectoryName(resumeSession)!,"capture.json")))
            {
                using var saved=JsonDocument.Parse(File.ReadAllText(resumeSession));connection=saved.RootElement.Clone();
                var capturedProject=connection.Value.GetProperty("project");
                source.Text=capturedProject.S("projectName")+"\nСохранённый снимок JSON + IFC. Archicad можно закрыть; контрольные суммы будут проверены перед подготовкой.";
                if(connection.Value.TryGetProperty("layerCombination",out var capturedScope))source.Text+="\nКомбинация слоёв: "+capturedScope.S("name");
                Log("Автономное продолжение сохранённого захвата. Подключение к Archicad не требуется.");return;
            }
            string result=Path.Combine(ExchangeServices.Sessions,"connection.json");Directory.CreateDirectory(ExchangeServices.Sessions);
            await ExchangeServices.RunAsync("revit_session.py",["probe","--port",number.ToString(),"--result",result],Log,cancellation.Token);
            using var parsed=JsonDocument.Parse(File.ReadAllText(result));connection=parsed.RootElement.Clone();
            var info=connection.Value;var project=info.GetProperty("project");
            source.Text=project.S("projectName")+"\n"+project.S("projectPath")+"\nTapir: "+info.D("port")+" · окно: "+info.S("windowType");
            if(outputPath.Text==defaultOutput)outputPath.Text=defaultOutput=ExchangeServices.DefaultModelPath(project.S("projectName"));
            foreach(var t in info.GetProperty("translators").EnumerateArray())translators.Items.Add(t.S("name"));
            layerCombinations.Items.Add(new LayerCombinationOption("","Все слои"));
            if(info.TryGetProperty("layerCombinations",out var combinations))
                foreach(var combination in combinations.EnumerateArray())
                    if(combination.S("guid").Length>0)
                        layerCombinations.Items.Add(new LayerCombinationOption(combination.S("guid"),combination.S("name")));
            layerCombinations.SelectedIndex=0;
            if(info.S("activeLayerGuid").Length>0)
                foreach(LayerCombinationOption option in layerCombinations.Items)
                    if(string.Equals(option.Guid,info.S("activeLayerGuid"),StringComparison.OrdinalIgnoreCase))
                    {layerCombinations.SelectedItem=option;break;}
            if(info.S("layerCombinationsError").Length>0)Log("Список комбинаций слоёв недоступен: "+info.S("layerCombinationsError"));
            // Same preference as tools/revit_session.py choose_translator: exact geometry, then general export, then similar names.
            var available=translators.Items.Cast<string>().ToList();
            translators.SelectedItem=new[]{"Точный Экспорт Геометрии","Exact Geometry Export","Транслятор для Общего Экспорта","General Translator"}.FirstOrDefault(available.Contains)
                ??new[]{"точн","exact","общ","general"}.SelectMany(h=>available.Where(n=>n.Contains(h,StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
            if(translators.SelectedIndex<0 && translators.Items.Count>0)translators.SelectedIndex=0;
            Log("Подключено. Выберите формат и категории экспорта.");
            if(resumeSession.Length>0)Log("Восстановление и подготовка: "+resumeSession+". Готовый IFC используется повторно; отсутствующий экспортируется после проверки источника.");
        }
        catch(OperationCanceledException){source.Text="Подключение остановлено.";}
        catch(Exception ex){connection=null;source.Text="Archicad недоступен. Откройте сохранённый PLN с Tapir и проверьте порт.";Log(ex.Message);}
        finally{cancellation.Dispose();cancellation=null;SetBusy(false);}
    }
    async Task Export()
    {
        if(busy || connection==null)return;
        using var guard=new Mutex(false,@"Local\BotPlus.Ac2Revit.Export");
        try{if(!guard.WaitOne(0)){Log("Экспорт уже выполняется в другом окне BotPlus. Дождитесь завершения.");return;}}
        catch(AbandonedMutexException){ /* Previous process stopped. Ownership transferred to this thread. */ }
        try{await RunExport();}
        finally{guard.ReleaseMutex();}
    }
    async Task RunExport()
    {
        if(connection==null)return;
        if(resumeSession.Length==0 && Mode!="json" && translators.SelectedItem is not string){Log("Выберите IFC-транслятор.");return;}
        var selected=exportKinds.Where(p=>p.Value.IsChecked==true).Select(p=>p.Key).ToList();
        if(Mode=="ifc" && layerCombinations.SelectedItem is LayerCombinationOption layer && layer.Guid.Length>0)
            selected=exportKinds.Keys.ToList();
        if(resumeSession.Length==0 && Mode!="ifc" && selected.Contains("Mesh") && connection.Value.TryGetProperty("tapir",out var tapir)
            && Version.TryParse(tapir.S("version"),out var tapirVersion) && tapirVersion<new Version(1,8,0))
        {Log("Mesh → Топотело требует Tapir 1.8 или новее. Закройте Archicad, обновите Tapir установщиком BotPlus RT и откройте проект снова. Для переноса без рельефа можно снять флажок Mesh.");return;}
        if(resumeSession.Length==0 && selected.Count==0){Log("Выберите хотя бы одну категорию.");return;}
        if(BuildMode==AssemblyMode.Frame && !selected.Intersect(ImportSelection.FrameKinds).Any())
        {Log("Выберите категории каркаса.");return;}
        string translator=translators.SelectedItem as string??"";
        if(build && Mode!="ifc" && CreateNewProject && TemplatePath.Length>0 && !File.Exists(TemplatePath)){Log("Шаблон Revit не найден.");return;}
        if(build && CreateNewProject && Mode!="ifc")
        {
            try{if(string.IsNullOrWhiteSpace(OutputPath)||!Path.GetFullPath(OutputPath).EndsWith(".rvt",StringComparison.OrdinalIgnoreCase)||File.Exists(OutputPath))throw new IOException("Укажите новое имя RVT; существующий файл не перезаписывается.");}
            catch(Exception error){Log(error.Message);return;}
        }
        var info=connection.Value;
        string name=info.GetProperty("project").S("projectName","Archicad");
        string session=resumeSession.Length>0?Path.GetDirectoryName(resumeSession)!:ExchangeServices.NewSessionFolder(name);
        string sessions=ExchangeServices.SessionsFor(session);
        var args=new List<string>{"export","--port",((int)info.D("port")).ToString(),"--project-id",info.S("projectId"),
            "--project-path",info.GetProperty("project").S("projectPath"),"--translator",translator,"--output",session,"--assets",ExchangeServices.Assets};
        if(properties.IsChecked==true)args.Add("--properties");
        if(gdl.IsChecked==true)args.Add("--gdl");
        if(layerCombinations.SelectedItem is LayerCombinationOption combination && combination.Guid.Length>0)
            args.AddRange(["--layer-combination",combination.Guid]);
        if(zoneDetails.IsChecked==true)args.Add("--zone-relations");
        args.AddRange(["--mode",Mode,"--kinds"]);args.AddRange(selected);
        if(resumeSession.Length>0)args=["prepare","--session",resumeSession,"--port",((int)info.D("port")).ToString(),"--assets",ExchangeServices.Assets];
        if(resumeSession.Length>0 && prepareOnly.Parent!=null && prepareOnly.IsChecked==true)args.Add("--prepare-only");
        SetBusy(true);cancellation=new CancellationTokenSource();
        object sync=new();
        try
        {
            Directory.CreateDirectory(sessions);
            using var journal=new StreamWriter(Path.Combine(sessions,"export-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff")+".log"),false,System.Text.Encoding.UTF8){AutoFlush=true};
            Log((resumeSession.Length>0?"Продолжение сеанса: ":"Новый сеанс: ")+session);
            await ExchangeServices.RunAsync("revit_session.py",args,line=>{
                if(line.StartsWith("IFC: проверка выделения",StringComparison.Ordinal))restoringSelection=true;
                if(line.StartsWith("IFC: выделение восстановлено",StringComparison.Ordinal))restoringSelection=false;
                lock(sync)journal.WriteLine(line);Log(line);
            },cancellation.Token,sessions);
            using var state=JsonDocument.Parse(File.ReadAllText(Path.Combine(session,"session.json")));
            ExportFolder=Path.Combine(session,"export");
            if(state.RootElement.S("status")=="exported"){ExportOnly=true;DialogResult=true;return;}
            if(build && CreateNewProject)
            {
                var saved=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(session,"session.json")))!;
                saved["templatePath"]=TemplatePath;saved["outputRvt"]=OutputPath;File.WriteAllText(Path.Combine(session,"session.json"),saved.ToJsonString(Json.Options));
            }
            if(state.RootElement.S("status")=="captured")
            {
                resumeSession=Path.Combine(session,"session.json");connection=state.RootElement.Clone();run.Content="Продолжить подготовку";
                source.Text="Данные полностью захвачены. Для подготовки большой IFC-модели освободите память: закройте Archicad и ненужные модели Revit, затем нажмите «Продолжить подготовку».";
                Log("Сохранённый снимок: "+resumeSession+". Предыдущий готовый сеанс не изменён.");return;
            }
            if(state.RootElement.S("status")!="ready")throw new InvalidDataException("Сеанс ещё не готов к сборке.");
            string reportPath=Path.Combine(session,"source","export-report.json");
            if(File.Exists(reportPath))
            {
                using var report=JsonDocument.Parse(File.ReadAllText(reportPath));
                if(report.RootElement.TryGetProperty("relationCoverage",out var coverage))
                {
                    var gaps=coverage.EnumerateObject().Where(p=>p.Value.D("missing")>0)
                        .Select(p=>$"{ImportSelection.Label(p.Name)} — {p.Value.D("missing")}").ToArray();
                    if(gaps.Length>0)RelationWarning="Не все связи получены из Archicad. Проверьте границы помещений и привязки.\n"+
                        string.Join("\n",gaps)+"\n\nОтчёт: "+reportPath;
                }
            }
            PipelinePath=ExchangeServices.LastSession(sessions);
            if(!string.Equals(PipelinePath,Path.GetFullPath(state.RootElement.S("pipeline")),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Указатель последнего экспорта не совпал с текущим сеансом.");
            DialogResult=true;
        }
        catch(OperationCanceledException)
        {
            Log("Остановлен локальный обработчик. Неполный сеанс не опубликован для сборки. Уже запущенная операция Archicad может завершиться отдельно.");
            // Kill cannot execute the worker's exception handler. Mark its partial session explicitly.
            string statePath=Path.Combine(session,"session.json");
            if(resumeSession.Length==0 && File.Exists(statePath)){var node=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(statePath))!;if(node["status"]?.GetValue<string>()!="ready"){node["status"]="cancelled";File.WriteAllText(statePath,node.ToJsonString(Json.Options));}}
        }
        catch(Exception ex){if(!ex.Message.TrimStart().StartsWith("ОШИБКА:",StringComparison.Ordinal))Log(ex.Message);Log("Сеанс и диагностика: "+session);}
        finally{cancellation.Dispose();cancellation=null;SetBusy(false);}
    }
    void OnClosing(object? sender,CancelEventArgs e)
    {
        if(busy && DialogResult!=true){e.Cancel=true;Log("Операция выполняется. Чтобы остановить локальный обработчик, нажмите «Остановить».");}
    }
}
