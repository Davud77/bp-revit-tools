using Autodesk.Revit.DB;

namespace HeatLossViewer.Mep;

/// <summary>Keep the selected assembly rigid and let Revit reshape the adjoining MEP segments.</summary>
internal sealed class PipeBranch
{
    readonly record struct Port(ElementId Owner, int Id)
    {
        public Port(Connector c) : this(c.Owner.Id, c.Id) { }
        public Connector Resolve(Document doc) => Mep.Find(doc.GetElement(Owner)
            ?? throw new InvalidOperationException($"Revit удалил элемент {Owner}."), Id);
    }

    readonly Dictionary<Port, HashSet<Port>> expected = new();
    readonly Dictionary<Port, Transform> fixedEnds = new();
    readonly Port source, target;
    internal HashSet<ElementId> MovingIds { get; }

    internal PipeBranch(Document doc, Connector from, Connector to)
    {
        source = new(from);
        target = new(to);
        (bool, bool, IEnumerable<ElementId>) Read(ElementId id)
        {
            var element = doc.GetElement(id);
            var ports = Mep.Connectors(element);
            bool inline = ports.Count == 2 && (element.Category?.Id.Value is
                (long)BuiltInCategory.OST_PipeAccessory or (long)BuiltInCategory.OST_PipeFitting or
                (long)BuiltInCategory.OST_DuctAccessory or (long)BuiltInCategory.OST_DuctFitting or
                (long)BuiltInCategory.OST_CableTrayFitting or (long)BuiltInCategory.OST_ConduitFitting);
            return (inline, inline || element is MEPCurve && ports.Count == 2,
                ports.SelectMany(Mep.Neighbors).Select(n => n.Owner.Id));
        }

        var run = MepGeometry.PipeRun(source.Owner, target.Owner, Read);
        MovingIds = run.Moving;
        Mep.EnsureEditable(doc, MovingIds);
        foreach (var id in run.Watched)
        {
            var element = doc.GetElement(id);
            var ports = Mep.Connectors(element);
            bool stationary = id == target.Owner || (!MovingIds.Contains(id) &&
                (element.Pinned || element.Category?.Id.Value == (long)BuiltInCategory.OST_MechanicalEquipment));
            foreach (var c in ports)
            {
                var key = new Port(c);
                expected[key] = Mep.Neighbors(c).Select(n => new Port(n)).ToHashSet();
                if (stationary && c.ConnectorType == ConnectorType.End)
                    fixedEnds[key] = c.CoordinateSystem;
            }
        }
        expected[source].Add(target);
        expected[target].Add(source);
    }

    internal void Verify(Document doc)
    {
        foreach (var (port, peers) in expected)
        {
            var current = port.Resolve(doc);
            if (fixedEnds.TryGetValue(port, out var original) && !current.CoordinateSystem.AlmostEqual(original))
                throw new InvalidOperationException($"При соединении сместился неподвижный элемент {port.Owner}. Операция отменена.");
            if (!peers.SetEquals(Mep.Neighbors(current).Select(n => new Port(n))))
                throw new InvalidOperationException($"Не удалось сохранить соединения элемента {port.Owner}, коннектор {port.Id}. Операция отменена.");
        }
        var a = source.Resolve(doc);
        var b = target.Resolve(doc);
        if (a.Origin.DistanceTo(b.Origin) > 1e-6 ||
            !a.CoordinateSystem.BasisZ.IsAlmostEqualTo(-b.CoordinateSystem.BasisZ, MepGeometry.AngleTolerance))
            throw new InvalidOperationException("Revit не совместил оси и центры выбранных коннекторов. Операция отменена.");
    }
}
