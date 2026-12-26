using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Models;
using BotPlus.RT.Tags.Core.Services;

namespace BotPlus.RT.Tags.RevitApi;

internal static class CollectorNetwork
{
    internal static List<TagTargetGroup> Build(List<ExtractedRevitElement> batch, List<ElementDescriptor> matched,
        TaggingRule rule, ViewCoordinateFrame frame)
    {
        var eligible = matched.ToHashSet();
        var result = new List<TagTargetGroup>();
        foreach (var network in batch.Where(e => e.HostElement is Pipe).GroupBy(e => e.Descriptor.LinkInstanceId))
        {
            var pipes = network.ToDictionary(e => e.Descriptor.ElementId, e => e.Descriptor);
            var ports = new List<PipePort>();
            foreach (var item in network)
            {
                var pipe = (Pipe)item.HostElement!;
                var transform = item.LinkInstance?.GetTotalTransform() ?? Transform.Identity;
                foreach (var end in Ends(pipe.ConnectorManager))
                {
                    var terminal = !end.IsConnected;
                    var outlet = false;
                    var neighbors = new HashSet<long>();
                    var visited = new HashSet<long> { pipe.Id.Value };
                    var pending = new Queue<Connector>();
                    pending.Enqueue(end);
                    while (pending.TryDequeue(out var exit))
                    {
                        if (!exit.IsConnected) terminal = true;
                        foreach (Connector peer in exit.AllRefs)
                        {
                            if (peer.ConnectorType != ConnectorType.End || peer.Domain != Domain.DomainPiping ||
                                !visited.Add(peer.Owner.Id.Value)) continue;
                            if (peer.Owner is Pipe next)
                            {
                                neighbors.Add(next.Id.Value);
                                continue;
                            }
                            if (peer.Owner is FlexPipe)
                            {
                                terminal = true;
                                continue;
                            }
                            if (peer.Owner is not FamilyInstance fi) continue;
                            var name = fi.Symbol.FamilyName + " " + fi.Name;
                            var manager = fi.MEPModel?.ConnectorManager;
                            if (manager == null) continue;
                            var ends = Ends(manager).ToArray();
                            if (name.Contains("коллектор", StringComparison.OrdinalIgnoreCase) ||
                                name.Contains("manifold", StringComparison.OrdinalIgnoreCase))
                            {
                                // Exclude the larger supply connection on a distribution manifold.
                                outlet |= ends.Length >= 3 && CollectorBranches.IsOutlet(peer.Radius,
                                    ends.Where(c => c.IsConnected).Select(c => c.Radius));
                                continue;
                            }
                            if (fi.Category?.BuiltInCategory is not (BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_PipeAccessory) ||
                                ends.Length <= 1)
                            {
                                terminal = true;
                                continue;
                            }
                            foreach (var other in ends)
                                if (other.Id != peer.Id) pending.Enqueue(other);
                        }
                    }
                    if (outlet) terminal = false; // Side ports on the inlet assembly are not apartment ends.
                    var point = frame.ProjectToScreen(RevitConverters.ToVec3(transform.OfPoint(end.Origin)));
                    ports.Add(new PipePort(pipe.Id.Value, point, UnitConvert.FeetToMm(2 * end.Radius), outlet, terminal, neighbors.ToList()));
                }
            }
            result.AddRange(CollectorBranches.Select(ports, pipes, eligible, rule, frame));
        }
        return result;
    }

    private static IEnumerable<Connector> Ends(ConnectorManager manager) =>
        manager.Connectors.Cast<Connector>().Where(c => c.Domain == Domain.DomainPiping &&
            c.ConnectorType == ConnectorType.End && c.Shape == ConnectorProfileType.Round);
}
