namespace NovusOrdo;

/// <summary>
/// Faction territory: each cell has an <see cref="HexCell.Owner"/> (0 = no one),
/// and every edge between cells of different owners gets a dashed border line.
///
/// The line runs along the true hex boundary, the middle of the blend strip
/// between two cells. That is the one line both cells agree on, so a border
/// stays continuous where it turns from one cell to the next. It is draped on
/// the finished terrain by probing the mesh's height (terraces, mountains and
/// curve subdivision are not pure functions of a cell's elevation) and drawn
/// depth-tested, so hills in front of it hide it.
///
/// Between a faction and no one the dashes are all the faction's colour;
/// between two factions they alternate between the two colours.
/// </summary>
public static class HexTerritory
{
    /// <summary>Faction colours, linear; faction N uses Colors[N - 1].</summary>
    public static readonly ColorF[] Colors =
    {
        new(0.06f, 0.22f, 0.90f, 1f), // the player (Economy.Player): blue, as in the UI mockup
        new(0.80f, 0.06f, 0.04f, 1f),
        new(0.95f, 0.70f, 0.02f, 1f),
        new(0.10f, 0.60f, 0.08f, 1f),
        new(0.45f, 0.08f, 0.65f, 1f),
        new(0.05f, 0.65f, 0.70f, 1f),
    };

    public static int MaxFactions => Colors.Length;

    private const float Lift = 0.2f;
    private static readonly ColorF Outline = new(0.02f, 0.02f, 0.02f, 1f);
    // Rim width as a multiple of the line's half-width.
    private const float OutlineScale = 1.7f;
    // Dashes centred on both corners and evenly between, so every edge has the
    // same pattern and the half-dashes at a hex corner join into one.
    private const int DashesPerEdge = 3;
    private const int StepsPerDash = 3;

    /// <summary>
    /// Owner of one half of a cell edge: <paramref name="slot"/> is
    /// direction * 2 + half, half 0 being the one at GetFirstCorner.
    ///
    /// A river flowing through a cell splits it at the midpoints of its two
    /// river edges into two banks, so a border can run along the river instead
    /// of around whole cells. A bank whose neighbours (across its full edges)
    /// all share one owner takes that owner; otherwise it keeps the cell's.
    /// Unless both banks would change: a river cell painted on its own keeps
    /// its owner rather than vanish.
    /// </summary>
    public static int OwnerAt(HexCell cell, int slot)
    {
        if (!cell.HasIncomingRiver || !cell.HasOutgoingRiver)
        {
            return cell.Owner;
        }
        (int first, int second) = Banks(cell);
        int start = (int)cell.IncomingRiver * 2 + 1;
        int end = (int)cell.OutgoingRiver * 2;
        return Mod(slot - start, 12) <= Mod(end - start, 12) ? first : second;
    }

    /// <summary>Owners of the bank clockwise from the incoming river, and of the other one.</summary>
    private static (int first, int second) Banks(HexCell cell)
    {
        int a = Unanimous(cell, cell.IncomingRiver, cell.OutgoingRiver);
        int b = Unanimous(cell, cell.OutgoingRiver, cell.IncomingRiver);
        if (a != -1 && a != cell.Owner && b != -1 && b != cell.Owner)
        {
            return (cell.Owner, cell.Owner);
        }
        return (a == -1 ? cell.Owner : a, b == -1 ? cell.Owner : b);
    }

    /// <summary>The owner every neighbour strictly between two directions shares, or -1.</summary>
    private static int Unanimous(HexCell cell, HexDirection from, HexDirection to)
    {
        int owner = -1;
        for (int d = ((int)from + 1) % 6; d != (int)to; d = (d + 1) % 6)
        {
            HexCell n = cell.GetNeighbor((HexDirection)d);
            if (n == null)
            {
                continue;
            }
            if (owner == -1)
            {
                owner = n.Owner;
            }
            else if (owner != n.Owner)
            {
                return -1;
            }
        }
        return owner;
    }

    private static int Mod(int a, int m) => ((a % m) + m) % m;

    /// <summary>Rebuild the border lines of <paramref name="cells"/> into <paramref name="batch"/>.</summary>
    public static void Build(IReadOnlyList<HexCell> cells, HexGrid grid, OverlayBatch batch)
    {
        batch.Clear();
        foreach (HexCell cell in cells)
        {
            if (cell == null)
            {
                continue;
            }
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                for (int h = 0; h < 2; h++)
                {
                    int owner = OwnerAt(cell, (int)d * 2 + h);
                    // The neighbour sees the same half from the other end.
                    int other = neighbor == null ? 0 : OwnerAt(neighbor, (int)d.Opposite() * 2 + 1 - h);
                    // Each half once: by its owned side, or by the lower index when both are owned.
                    if (owner == other || owner == 0 || (other != 0 && neighbor.Index < cell.Index))
                    {
                        continue;
                    }
                    AddEdge(cell, neighbor, d, h, owner, other, grid, batch);
                }
            }
            if (cell.HasIncomingRiver && cell.HasOutgoingRiver)
            {
                (int first, int second) = Banks(cell);
                if (first != second)
                {
                    AddRiver(cell, first != 0 ? first : second, first != 0 ? second : 0, grid, batch);
                }
            }
        }
    }

    private static void AddEdge(
        HexCell cell, HexCell neighbor, HexDirection d, int half, int owner, int other, HexGrid grid, OverlayBatch batch)
    {
        float water = float.MinValue;
        if (cell.IsUnderwater)
        {
            water = cell.WaterSurfaceY;
        }
        if (neighbor != null && neighbor.IsUnderwater)
        {
            water = Mathf.Max(water, neighbor.WaterSurfaceY);
        }
        AddDashes(
            cell.Position + HexMetrics.GetFirstCorner(d), cell.Position + HexMetrics.GetSecondCorner(d),
            half * 0.5f, half * 0.5f + 0.5f, owner, other,
            (p, _) => Mathf.Max(grid.GroundHeight(p) ?? cell.Position.Y, water) + Lift, batch);
    }

    /// <summary>
    /// The border down the middle of a river: from where it enters, through
    /// the bend the channel takes in this cell, to where it leaves. Held on the
    /// water surface, which slopes across the blend strip to the neighbour's.
    /// </summary>
    private static void AddRiver(HexCell cell, int owner, int other, HexGrid grid, OverlayBatch batch)
    {
        HexDirection i = cell.IncomingRiver, o = cell.OutgoingRiver;
        Vector3 center = cell.Position;
        // Same bend points as HexGridChunk.TriangulateWithRiver.
        Vector3 bend = Mod(o - i, 6) switch
        {
            1 => center + HexMetrics.GetSecondSolidCorner(i) / 3f,
            5 => center + HexMetrics.GetFirstSolidCorner(i) / 3f,
            2 => center + HexMetrics.GetSolidEdgeMiddle(i.Next()) * (0.25f * HexMetrics.InnerToOuter),
            4 => center + HexMetrics.GetSolidEdgeMiddle(i.Previous()) * (0.25f * HexMetrics.InnerToOuter),
            _ => center,
        };
        float surface = cell.RiverSurfaceY;
        foreach (HexDirection d in new[] { i, o })
        {
            Vector3 mid = center + (HexMetrics.GetFirstCorner(d) + HexMetrics.GetSecondCorner(d)) * 0.5f;
            HexCell n = cell.GetNeighbor(d);
            float atEdge = n == null ? surface : (surface + (n.IsUnderwater ? n.WaterSurfaceY : n.RiverSurfaceY)) * 0.5f;
            AddDashes(mid, bend, 0f, 1f, owner, other, (p, t) =>
                Mathf.Max(grid.GroundHeight(p) ?? surface, Mathf.Lerp(atEdge, surface, Mathf.Min(1f, t / HexMetrics.BlendFactor))) + Lift,
                batch);
        }
    }

    /// <summary>
    /// Dashes along from-to, clipped to [clipFrom, clipTo] of it. Ends that sit
    /// on a path corner (t = 0 or 1) get a round cap, so the half-dashes two
    /// segments leave at a shared corner join into one bent dash instead of a
    /// notched chevron.
    /// </summary>
    private static void AddDashes(
        Vector3 from, Vector3 to, float clipFrom, float clipTo, int owner, int other,
        Func<Vector3, float, float> height, OverlayBatch batch)
    {
        Vector3 along = to - from;
        Vector3 side3 = Vector3.Normalize(new Vector3(along.Z, 0f, -along.X));
        var side = new Vector2(side3.X, side3.Z);

        // Only the centre line is placed here. The width is applied by the
        // overlay shader from each vertex's side direction, so the line keeps
        // a readable on-screen thickness at any zoom (see Renderer).
        Vector3 Point(float t)
        {
            Vector3 p = HexMetrics.Perturb(from + along * t);
            p.Y = height(p, t);
            return p;
        }

        const float half = 0.25f / DashesPerEdge;
        var line = new List<Vector3>(StepsPerDash + 1);
        for (int k = 0; k <= DashesPerEdge; k++)
        {
            float t0 = Mathf.Max(clipFrom, (float)k / DashesPerEdge - half);
            float t1 = Mathf.Min(clipTo, (float)k / DashesPerEdge + half);
            if (t1 <= t0)
            {
                continue;
            }
            line.Clear();
            for (int s = 0; s <= StepsPerDash; s++)
            {
                line.Add(Point(Mathf.Lerp(t0, t1, (float)s / StepsPerDash)));
            }
            ColorF color = Colors[(other == 0 || k % 2 == 0 ? owner : other) - 1];
            // A dark rim under the colour is what keeps red on sand or blue on
            // water legible. Rims go to the batch's under-layer, drawn first,
            // so one dash's rim never cuts across a neighbouring dash's fill.
            foreach ((ColorF c, float w, bool under) in new[] { (Outline, OutlineScale, true), (color, 1f, false) })
            {
                for (int s = 1; s < line.Count; s++)
                {
                    batch.AddWideQuad(line[s - 1], line[s], side * w, c, under);
                }
                if (t0 == 0f)
                {
                    batch.AddWideDisc(line[0], w, c, under);
                }
                if (t1 == 1f)
                {
                    batch.AddWideDisc(line[^1], w, c, under);
                }
            }
        }
    }
}
