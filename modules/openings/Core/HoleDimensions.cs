using System.Globalization;

namespace BotPlus.Openings.Core;

internal static class HoleDimensions
{
    internal static HoleGeometry ConvertShape(HoleGeometry g,HoleShape shape)
    {
        if(g.Shape==shape)return g;
        return shape==HoleShape.Round
            ? g with{Shape=shape,Diameter=Math.Max(g.Width,g.Height)}
            : g with{Shape=shape,Width=g.Diameter,Height=g.Diameter};
    }

    internal static HoleGeometry CopySize(HoleGeometry target,HoleGeometry source)=>
        source.Shape==HoleShape.Round
            ? target with{Shape=source.Shape,Diameter=source.Diameter}
            : target with{Shape=source.Shape,Width=source.Width,Height=source.Height};

    internal static HoleGeometry Parse(HoleGeometry g,string text)
    {
        const string hint="Введите диаметр (Ø820 или 820) либо ширину × высоту (1000 × 700) в мм.";
        double Number(string part)
        {
            if(!double.TryParse(part.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n))
                throw new InvalidOperationException(hint);
            return n;
        }
        var value=text.Trim();
        bool diameter=value.Length>0&&"Øø⌀∅Фф".Contains(value[0]);
        if(diameter)value=value[1..];
        var parts=value.Split(new[]{'×','x','X','х','Х','*'});
        var result=parts.Length switch
        {
            1=>g with{Shape=HoleShape.Round,Diameter=Number(parts[0])},
            2 when !diameter=>g with{Shape=HoleShape.Rectangle,Width=Number(parts[0]),Height=Number(parts[1])},
            _=>throw new InvalidOperationException(hint)
        };
        result.Validate();
        return result;
    }
}
