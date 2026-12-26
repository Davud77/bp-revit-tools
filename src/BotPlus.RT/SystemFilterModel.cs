using System.Text.RegularExpressions;

namespace BotPlus.RT;

// A document can have different managed wrappers on two Revit callbacks.
// Record equality uses Document.Equals, unlike tuple != which compares wrapper references.
internal readonly record struct FilterViewKey<TDocument>(TDocument Doc, long Id) where TDocument : class;

internal readonly record struct SystemKey(string Type, string Name)
{
    internal static string SortKey(string text) => Regex.Replace(text, "[0-9]+", m => m.Value.PadLeft(16,'0'));
}

internal sealed record SystemMember(long Id, SystemKey[] Keys, bool Equipment, bool Insulation, bool Hidden=false);

internal sealed class SystemFilterModel(List<SystemMember> members)
{
    internal readonly List<SystemMember> Members = members;
    internal readonly SystemKey[] Keys = members.SelectMany(x => x.Keys).Distinct()
        .OrderBy(x => SystemKey.SortKey(x.Type)).ThenBy(x => SystemKey.SortKey(x.Name)).ToArray();

    internal readonly HashSet<SystemKey> Baseline = members.Where(m=>!m.Hidden).SelectMany(m=>m.Keys).ToHashSet();
    internal readonly HashSet<SystemKey> HiddenKeys = members.Where(m=>m.Hidden).SelectMany(m=>m.Keys).ToHashSet();
    internal HashSet<SystemKey> Checked = members.Where(m=>!m.Hidden).SelectMany(m=>m.Keys).ToHashSet();
    // A visible branch or shared AHU is not permission to unhide every member of that system.
    internal HashSet<SystemKey> Restore = [];
    internal bool Partial(SystemKey key) => Checked.Contains(key) && HiddenKeys.Contains(key) && !Restore.Contains(key);
    internal bool? Selection(SystemKey[] keys) => keys.Any(Partial) ? null : State(keys,Checked);
    internal void Set(SystemKey key,bool value)
    {
        if (value) Checked.Add(key); else Checked.Remove(key);
        if (value && HiddenKeys.Contains(key)) Restore.Add(key); else Restore.Remove(key);
    }
    internal SystemFilterModel WithChoices(SystemFilterModel previous)
    {
        var result=Copy();
        // Newly visible systems discovered on refresh must not be hidden by an unrelated restore.
        result.Checked=[..previous.Checked.Intersect(Keys),..Baseline.Except(previous.Keys)];
        result.Restore=[..previous.Restore.Intersect(HiddenKeys)];
        result.FitSectionBox=previous.FitSectionBox;
        result.Equipment=previous.Equipment; result.Insulation=previous.Insulation;
        result.Unassigned=previous.Unassigned; result.Background=previous.Background;
        return result;
    }
    internal bool FitSectionBox;
    internal bool Equipment = true, Insulation = true, Unassigned = true, Background = true;
    internal SystemFilterModel Copy()
    {
        var copy = (SystemFilterModel)MemberwiseClone();
        copy.Checked = [..Checked];
        copy.Restore = [..Restore];
        return copy;
    }
    internal bool Visible(SystemMember m) =>
        (!m.Hidden || m.Keys.Any(Restore.Contains)) &&
        (Equipment || !m.Equipment) && (Insulation || !m.Insulation) &&
        (m.Keys.Length == 0 ? Unassigned : m.Keys.Any(Checked.Contains));

    internal SystemFilterModel WithoutPendingRestore()
    {
        var copy=Copy();
        copy.Checked.RemoveWhere(key=>!Baseline.Contains(key));
        copy.Restore.Clear();
        return copy;
    }

    internal void Reset()
    {
        FitSectionBox=false;
        Checked = [..Baseline]; Restore.Clear();
        Equipment = Insulation = Unassigned = Background = true;
    }

    internal static bool? State(IEnumerable<SystemKey> keys, HashSet<SystemKey> selected)
    {
        bool any = false, missing = false;
        foreach (var k in keys)
        {
            if (selected.Contains(k)) any = true;
            else missing = true;
            if (any && missing) return null;
        }
        return any;
    }
}

// Coordinates are measured in the section box's local frame.
internal sealed class FilterExtents
{
    readonly double[] min=[double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity];
    readonly double[] max=[double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity];

    internal void Include(double x,double y,double z)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return;
        min[0]=Math.Min(min[0],x); min[1]=Math.Min(min[1],y); min[2]=Math.Min(min[2],z);
        max[0]=Math.Max(max[0],x); max[1]=Math.Max(max[1],y); max[2]=Math.Max(max[2],z);
    }

    internal (double Min,double Max)? Axis(int axis,double margin,
        double limitMin=double.NegativeInfinity,double limitMax=double.PositiveInfinity)
    {
        var lo=Math.Max(limitMin,min[axis]-margin);
        var hi=Math.Min(limitMax,max[axis]+margin);
        return hi-lo>1e-7 ? (lo,hi) : null;
    }
}
