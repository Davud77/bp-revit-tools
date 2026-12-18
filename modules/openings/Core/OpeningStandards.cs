namespace BotPlus.Openings.Core;

public sealed record OpeningSize(double A,double B);
public sealed record PipeRow(string Id,string Title,int Count,int Page,OpeningSize Reference)
{
    public bool External=>Id is "heatIn" or "waterIn";
    public override string ToString()=>Title;
}

public sealed record OpeningStandards
{
    public bool UseDuctTable {get;init;}=true;
    public double RoundAddition {get;init;}=150;
    public double WidthAddition {get;init;}=150;
    public double HeightAddition {get;init;}=150;
    public double ConcreteLimit {get;init;}=300;
    public string PdfFolder {get;init;}="";
    public Dictionary<string,OpeningSize> Overrides {get;init;}=new();

    public static readonly IReadOnlyList<PipeRow> Pipes=new PipeRow[]
    {
        new("heat1","Отопление • стояк однотрубной системы",1,27,new(100,100)),
        new("heat2","Отопление • два стояка двухтрубной системы",2,27,new(150,100)),
        new("heatFeed","Отопление • подводка к прибору, сцепка",1,27,new(100,100)),
        new("heatMain","Отопление • главный стояк",1,27,new(200,200)),
        new("heatLine","Отопление • магистраль",1,27,new(250,300)),
        new("water1","Водопровод • один стояк",1,27,new(100,100)),
        new("water2","Водопровод • два стояка",2,27,new(200,100)),
        new("mix1s","1 стояк В + 1 стояк К Ø50",2,27,new(250,150)),
        new("mix1l","1 стояк В + 1 стояк К Ø100 или 150",2,27,new(350,200)),
        new("drainS","Канализация • стояк Ø50",1,27,new(150,150)),
        new("drainL","Канализация • стояк Ø100 или 150",1,27,new(200,200)),
        new("mix2s","2 стояка В + 1 стояк К Ø50 • проверить",3,27,new(200,150)),
        new("mix2l","2 стояка В + 1 стояк К Ø100 или 150",3,27,new(320,200)),
        new("mix3s","3 стояка В + 1 стояк К Ø50",4,27,new(450,150)),
        new("mix3l","3 стояка В + 1 стояк К Ø100 или 150",4,27,new(500,200)),
        new("feed1","Водопровод • одна подводка",1,27,new(100,100)),
        new("feed2","Водопровод • две подводки",2,27,new(100,200)),
        new("line","Подводка К или магистраль В",1,27,new(200,200)),
        new("collector","Канализация • коллектор",1,28,new(250,300)),
        new("heatIn","Вводы и выпуски • тепло, минимум",1,28,new(600,400)),
        new("waterIn","Вводы и выпуски • ВК, минимум",1,28,new(400,400))
    };

    public OpeningSize Size(PipeRow row)=>Overrides.GetValueOrDefault(row.Id,row.Reference);

    public void Validate()
    {
        if(!new[]{RoundAddition,WidthAddition,HeightAddition}.All(x=>double.IsFinite(x)&&x>=0&&x<=2000)
            ||!double.IsFinite(ConcreteLimit)||ConcreteLimit<1||ConcreteLimit>100000)
            throw new InvalidOperationException("Прибавки к полному размеру должны быть от 0 до 2000 мм, порог проверки ЖБ от 1 до 100000 мм.");
        if(Overrides==null||Overrides.Values.Any(s=>s==null||!new[]{s.A,s.B}.All(x=>double.IsFinite(x)&&x>=1&&x<=100000)))
            throw new InvalidOperationException("Размеры в таблице труб должны быть от 1 до 100000 мм.");
    }

    public CrossingOptions DuctOptions(CrossingOptions project,bool round,bool insulated,bool direct,out string source)
    {
        source=!UseDuctTable?"Общие зазоры • таблица отключена":insulated?"Общие зазоры • изолированный воздуховод":!direct?"Общие зазоры • наклонный проход":DuctSource(round);
        if(!UseDuctTable||insulated||!direct)return project;
        return project with{Clearance=(round?RoundAddition:WidthAddition)/2,
            ClearanceHeight=(round?RoundAddition:HeightAddition)/2,ClearanceDiameter=RoundAddition/2};
    }

    public string DuctSource(bool round)
    {
        bool custom=round?RoundAddition!=150:WidthAddition!=150||HeightAddition!=150;
        string delta=round?$"+{RoundAddition:g}":$"+{WidthAddition:g} / +{HeightAddition:g}";
        return $"{(custom?"Проект по СП 73.13330.2016":"СП 73.13330.2016")}, прил. А • {delta} мм";
    }

    // A single explicit selection is one passage. Never shrink the projected envelope.
    public HoleGeometry FitPipes(PipeRow row,IReadOnlyList<HoleGeometry> pipes,bool swap)
    {
        if(pipes.Count!=row.Count)throw new InvalidOperationException($"Для этой строки выберите труб: {row.Count}.");
        var envelope=CrossingGeometry.Union(pipes);
        var size=Size(row);
        var g=envelope with{Width=Math.Max(envelope.Width,swap?size.B:size.A),
            Height=Math.Max(envelope.Height,swap?size.A:size.B)};
        g.Validate();return g;
    }

    public List<HoleIssue> ConcreteChecks(IEnumerable<Hole> holes)=>holes
        .Where(h=>!h.Deleted&&!h.DeletionRequested&&Math.Max(h.Geometry.A,h.Geometry.B)>ConcreteLimit)
        .Select(h=>new HoleIssue(h.Key,"",h.LevelName,$"{h.Mark} • {h.Size} мм > {ConcreteLimit:g} мм. Если основа из монолитного ЖБ, проверить обрамление с КР. СП 430.1325800.2018, п. 7.13 (в СП > 300 мм).")).ToList();
}
