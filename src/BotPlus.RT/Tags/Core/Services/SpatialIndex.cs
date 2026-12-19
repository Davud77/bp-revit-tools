using BotPlus.RT.Tags.Core.Geometry;

namespace BotPlus.RT.Tags.Core.Services;

/// <summary>Append-only view index. Queries preserve insertion order for deterministic tie breaks.</summary>
internal sealed class SpatialIndex<T>
{
    private const double CellFeet = 8;
    private const int MaxCells = 256;
    private readonly Dictionary<(int X, int Y), List<int>> _cells = new();
    private readonly List<int> _large = new();
    private readonly List<T> _items = new();
    private readonly List<int> _seen = new();
    private readonly List<int> _hits = new();
    private int _stamp;
    public IReadOnlyList<T> Items => _items;

    private static int Cell(double x) => (int)Math.Clamp(Math.Floor(x / CellFeet), -1e9, 1e9);

    private static bool GetRange(Rect2D bounds, out int x0, out int x1, out int y0, out int y1)
    {
        x0 = Cell(bounds.MinX);
        x1 = Cell(bounds.MaxX);
        y0 = Cell(bounds.MinY);
        y1 = Cell(bounds.MaxY);
        return (long)(x1 - x0 + 1) * (y1 - y0 + 1) <= MaxCells;
    }

    public void Add(T item, Rect2D bounds)
    {
        var id = _items.Count;
        _items.Add(item);
        _seen.Add(0);
        if (!GetRange(bounds, out var x0, out var x1, out var y0, out var y1))
        {
            _large.Add(id);
            return;
        }

        for (var x = x0; x <= x1; x++)
        for (var y = y0; y <= y1; y++)
        {
            if (!_cells.TryGetValue((x, y), out var bucket))
                _cells[(x, y)] = bucket = new();
            bucket.Add(id);
        }
    }

    // One resolver per view, queried sequentially. Reuse scratch space between candidates.
    public IEnumerable<T> Query(Rect2D bounds)
    {
        if (_items.Count < 32 || !GetRange(bounds, out var x0, out var x1, out var y0, out var y1))
            return _items;

        if (++_stamp == int.MaxValue)
        {
            _stamp = 1;
            for (var i = 0; i < _seen.Count; i++) _seen[i] = 0;
        }
        _hits.Clear();
        _hits.AddRange(_large);
        for (var x = x0; x <= x1; x++)
        for (var y = y0; y <= y1; y++)
        {
            if (!_cells.TryGetValue((x, y), out var bucket)) continue;
            foreach (var id in bucket)
            {
                if (_seen[id] == _stamp) continue;
                _seen[id] = _stamp;
                _hits.Add(id);
            }
        }
        _hits.Sort();
        return _hits.Select(id => _items[id]);
    }
}
