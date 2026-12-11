using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Names written over the map in the resource view, on the zones it tints.
/// A zone is a connected patch of cells showing the same resource. A small
/// one gets one label at the member nearest its middle; a big one gets one per
/// block of <see cref="BlockSize"/>² cells it covers, so a forest across a
/// continent is named wherever the camera looks. Labels that would overlap an
/// already drawn one are skipped, bigger zones first, so zooming out thins
/// them instead of piling them up.
/// </summary>
public sealed class ResourceZoneLabels
{
    private const int BlockSize = 10;
    private const int FontSize = 15; // before Ui.Scale
    private const float Lift = 2f;   // world units above the ground

    private readonly record struct Label(int Type, int Cell, int ZoneSize);

    private readonly List<Label> _labels = new();
    private readonly List<Rectangle> _drawn = new();
    private readonly Vector2[] _textSize = new Vector2[HexResources.Types.Length];
    private int _measuredSize;
    private int _version = -1;
    private HexCellShaderData _builtFor;

    public void Draw(HexGrid grid, HexMapCamera camera)
    {
        HexCellShaderData data = grid.CellShaderData;
        if (!data.ResourceView)
        {
            return;
        }
        if (data.ResourceVersion != _version || data != _builtFor)
        {
            Build(grid);
            _version = data.ResourceVersion;
            _builtFor = data;
        }

        int size = (int)MathF.Round(FontSize * Ui.Scale);
        if (size != _measuredSize)
        {
            // Measuring is a native call with a string marshalled each time: once per kind, not per label per frame.
            for (int t = 0; t < _textSize.Length; t++)
            {
                _textSize[t] = Ui.Measure(HexResources.Types[t].Name, size);
            }
            _measuredSize = size;
        }
        _drawn.Clear();
        float width = Raylib.GetScreenWidth(), height = Raylib.GetScreenHeight();
        foreach (Label label in _labels)
        {
            HexCell cell = grid.GetCellByIndex(label.Cell);
            Vector3 p = cell.Position + new Vector3(cell.Chunk?.OffsetX ?? 0f, Lift, 0f);
            if (!camera.WorldToScreen(p, out Vector2 screen, out _))
            {
                continue;
            }
            ResourceType type = HexResources.Types[label.Type];
            Vector2 s = _textSize[label.Type];
            var r = new Rectangle(screen.X - s.X * 0.5f, screen.Y - s.Y * 0.5f, s.X, s.Y);
            if (r.X + r.Width < 0 || r.Y + r.Height < 0 || r.X > width || r.Y > height || Overlaps(Pad(r)))
            {
                continue;
            }
            _drawn.Add(r);
            // A dark plate instead of an outline: one draw instead of several text passes, which cost ~4 ms.
            Raylib.DrawRectangle((int)r.X - 4, (int)r.Y, (int)r.Width + 8, (int)r.Height, new Color(0, 0, 0, 150));
            Ui.Text(type.Name, new Vector2(r.X, r.Y), size, Lighten(type.Color));
        }
    }

    private bool Overlaps(Rectangle r)
    {
        foreach (Rectangle d in _drawn)
        {
            // Managed test: a native call per pair cost milliseconds with hundreds of labels.
            if (d.X < r.X + r.Width && r.X < d.X + d.Width && d.Y < r.Y + r.Height && r.Y < d.Y + d.Height)
            {
                return true;
            }
        }
        return false;
    }

    private static Rectangle Pad(Rectangle r) => new(r.X - 6, r.Y - 3, r.Width + 12, r.Height + 6);

    // Linear resource colour to sRGB, lifted toward white so dark kinds stay legible over the dark map.
    private static Color Lighten(ColorF c) => new ColorF(
        Mathf.Lerp(MathF.Pow(c.R, 1 / 2.2f), 1f, 0.35f),
        Mathf.Lerp(MathF.Pow(c.G, 1 / 2.2f), 1f, 0.35f),
        Mathf.Lerp(MathF.Pow(c.B, 1 / 2.2f), 1f, 0.35f)).ToRaylib();

    private void Build(HexGrid grid)
    {
        _labels.Clear();
        HexCellShaderData data = grid.CellShaderData;
        int countX = grid.CellCountXValue, count = countX * grid.CellCountZValue;
        var visited = new bool[count];
        var zone = new List<int>();
        var stack = new Stack<int>();
        var blocks = new Dictionary<int, List<int>>();
        for (int start = 0; start < count; start++)
        {
            int type = data.ShownResourceAt(start);
            if (type < 0 || visited[start])
            {
                continue;
            }
            zone.Clear();
            visited[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                zone.Add(i);
                HexCell cell = grid.GetCellByIndex(i);
                for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell n = cell.GetNeighbor(d);
                    if (n != null && !visited[n.Index] && data.ShownResourceAt(n.Index) == type)
                    {
                        visited[n.Index] = true;
                        stack.Push(n.Index);
                    }
                }
            }

            if (zone.Count <= BlockSize * BlockSize / 2)
            {
                _labels.Add(new Label(type, Middle(grid, zone), zone.Count));
                continue;
            }
            blocks.Clear();
            foreach (int i in zone)
            {
                int key = i / countX / BlockSize * 10000 + i % countX / BlockSize;
                if (!blocks.TryGetValue(key, out List<int> members))
                {
                    blocks[key] = members = new List<int>();
                }
                members.Add(i);
            }
            foreach (List<int> members in blocks.Values)
            {
                // A sliver of a zone clipped by a block corner isn't worth a label.
                if (members.Count >= BlockSize * BlockSize / 5)
                {
                    _labels.Add(new Label(type, Middle(grid, members), zone.Count));
                }
            }
        }
        _labels.Sort((a, b) => b.ZoneSize.CompareTo(a.ZoneSize));

    }

    // The member cell nearest the cells' mean position.
    // shortcut: a zone across a wrapping map's seam averages to the wrong side, labels still land on a member cell.
    private static int Middle(HexGrid grid, List<int> cells)
    {
        Vector3 mean = Vector3.Zero;
        foreach (int i in cells)
        {
            mean += grid.GetCellByIndex(i).Position;
        }
        mean /= cells.Count;
        int best = cells[0];
        float bestDistance = float.MaxValue;
        foreach (int i in cells)
        {
            Vector3 p = grid.GetCellByIndex(i).Position;
            float distance = (p.X - mean.X) * (p.X - mean.X) + (p.Z - mean.Z) * (p.Z - mean.Z);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }
}
