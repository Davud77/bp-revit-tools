namespace Ac2Revit;

public sealed class DimensionWitness
{
    public string SourceGuid {get;set;}="";
    public Point Coordinate {get;set;}=new();
    public double DimensionValue {get;set;}
}
public sealed class SourceDimension
{
    public Point Direction {get;set;}=new();
    public Point LinePosition {get;set;}=new();
    public List<DimensionWitness> Witnesses {get;set;}=[];
    public bool FixedWitnesses {get;set;}
    public void Validate()
    {
        double norm=Math.Sqrt(Direction.X*Direction.X+Direction.Y*Direction.Y);
        if(!Direction.Finite||!LinePosition.Finite||norm<1e-9||Witnesses.Count<2||Witnesses.Count>500||Witnesses.Any(w=>!w.Coordinate.Finite||!double.IsFinite(w.DimensionValue) || (FixedWitnesses ? w.SourceGuid.Length!=0 : !Guid.TryParse(w.SourceGuid,out _))))
            throw new InvalidDataException("Нужна линейная размерная цепь с подтверждёнными фиксированными или ассоциативными опорами.");
        var positions=Witnesses.Select(w=>(w.Coordinate.X*Direction.X+w.Coordinate.Y*Direction.Y)/norm).ToArray();
        if(!FixedWitnesses)Array.Sort(positions);
        var lengths=positions.Zip(positions.Skip(1),(a,b)=>b-a).ToArray();
        if(lengths.Any(n=>n<1e-6))throw new InvalidDataException("Совпадающие или непоследовательные опоры размерной цепи.");
        if(FixedWitnesses && (Math.Abs(Witnesses[0].DimensionValue)>0.001 || lengths.Zip(Witnesses.Skip(1),(length,w)=>Math.Abs(length-w.DimensionValue)).Any(v=>v>0.001)))
            throw new InvalidDataException("Значения фиксированной цепи не совпадают с расстояниями между опорами.");
    }
}
