
namespace NovusOrdo;

/// <summary>
/// The edge of the world: a broad, low shelf of deep water around the map,
/// closed by a slim gilt line where it meets the land.
///
/// It still does the one structural job the old frame did -- it laps over the
/// outermost cells, hiding the ragged staggered edge of the hex grid, and stands
/// a little above the water so the sea is held rather than spilling off into
/// nothing. What changed is what that reads as. Built tall (its top stood at 26,
/// three and a half times the water's own surface) and finished in near-black
/// obsidian, it was a wall: from the usual camera angle its top face filled the
/// border of the screen as a flat black band, and the map looked like something
/// sitting in a box.
///
/// Low and wide instead, in warm dark board, the same geometry reads as the
/// mount a chart is laid on -- and the brass line along its inner edge does the
/// framing on its own, the way the neat line of an engraved chart does. Corner
/// markers are small for the same reason: they should register as a
/// cartographer's flourish, not as four pillars.
///
/// It must not be coloured like water. Its top sits above the water surface by
/// necessity -- that is how it hides the ragged outer edge of the water mesh --
/// so a sea-coloured shelf reads as water standing a step higher than the sea
/// beside it, which looks like water in the wrong place rather than like a
/// border. See RailColor.
///
/// Purely cosmetic: no cell data, no fog, nothing else depends on it. A wrapping
/// map has no east/west edge to frame, so it is simply left empty in that case.
/// </summary>
public sealed class HexMapBorder
{
    /// <summary>
    /// Width of the shelf, in world units (a cell is ~17 wide). Must stay at or
    /// above the overlap computed in Build (~14) or the shelf stops short of the
    /// grid's visual extent and daylight shows between it and the terrain. Wide
    /// is the point: this is the open sea running out past the map, and a narrow
    /// version of it goes back to reading as a kerb.
    /// </summary>
    public float RailWidth = 34f;

    /// <summary>
    /// Top of the shelf. Only just clears the default water surface (7.5): high
    /// enough to hold the sea in and bury the ragged grid edge, low enough that
    /// coastal land stands over it as a headland instead of being walled off.
    /// </summary>
    public float RailTop = 9f;

    /// <summary>Bottom of the rail. Default reaches below the lowest terrain (-6).</summary>
    public float RailBottom = -12f;

    /// <summary>
    /// Safety margin on top of the overlap computed from the grid metrics, in
    /// case a cell is perturbed further out than expected.
    /// </summary>
    public float ExtraOverlap = 1f;

    /// <summary>Extra height and girth of the corner markers.</summary>
    public float CornerBonus = 1.6f;

    /// <summary>Height of the gilt line running along the shelf's inner edge.</summary>
    public float TrimRise = 0.7f;

    /// <summary>
    /// How far the lip stands proud of the rail's inner face. Must stay above
    /// zero: flush faces would be coplanar with the rail and z-fight, which
    /// shows up as flickering while the camera moves.
    /// </summary>
    public float TrimProud = 0.5f;

    private static readonly ColorF RailColor = new ColorF(0.74f, 0.70f, 0.63f).SrgbToLinear();
    private const float RailRoughness = 0.92f;
    private static readonly ColorF TrimColor = new ColorF(0.26f, 0.19f, 0.13f).SrgbToLinear();
    private const float TrimRoughness = 0.55f;

    private readonly HexMesh _mesh = new() { UseCellData = true, UseUv = true };

    /// <summary>The frame's geometry; empty when there is no frame (wrapping maps).</summary>
    public HexMesh Mesh => _mesh;

    public void Build(int cellCountX, int cellCountZ, bool wrapping)
    {
        _mesh.Clear();
        if (wrapping || cellCountX <= 0 || cellCountZ <= 0)
        {
            _mesh.Apply();
            return;
        }

        // Visual extent of the grid: cell centres plus half a cell all round.
        // Odd rows are shifted half a cell east, hence the extra 0.5.
        float minX = -HexMetrics.InnerRadius;
        float maxX = (cellCountX - 0.5f) * HexMetrics.InnerDiameter + HexMetrics.InnerRadius;
        float minZ = -HexMetrics.OuterRadius;
        float maxZ = (cellCountZ - 1) * (1.5f * HexMetrics.OuterRadius) + HexMetrics.OuterRadius;

        // The grid's outline is ragged in three separate ways, and the rail has to
        // reach past all of them or daylight shows between frame and terrain:
        //   - odd rows sit half a cell (one inner radius) further east, so the
        //     east and west edges alternate by that much;
        //   - the hexes are pointy-topped, so along the north and south edges the
        //     outline alternates between a tip and a shoulder, half an outer radius apart;
        //   - every vertex is randomly perturbed by up to CellPerturbStrength.
        float overlapX = HexMetrics.InnerRadius + HexMetrics.CellPerturbStrength + ExtraOverlap;
        float overlapZ = HexMetrics.OuterRadius * 0.5f + HexMetrics.CellPerturbStrength + ExtraOverlap;

        // Inner face of the frame, pulled in so the rail overlaps the edge cells.
        float x0 = minX + overlapX;
        float x1 = maxX - overlapX;
        float z0 = minZ + overlapZ;
        float z1 = maxZ - overlapZ;

        float height = RailTop - RailBottom;
        float centerY = (RailTop + RailBottom) * 0.5f;
        float midX = (x0 + x1) * 0.5f;
        float midZ = (z0 + z1) * 0.5f;
        float spanX = x1 - x0;
        float spanZ = z1 - z0;

        // North and south rails run the full width, overshooting by one rail width
        // at each end so the corners close without gaps.
        AddBar(new Vector3(spanX + RailWidth * 2f, height, RailWidth),
            new Vector3(midX, centerY, z0 - RailWidth * 0.5f), RailColor, RailRoughness);
        AddBar(new Vector3(spanX + RailWidth * 2f, height, RailWidth),
            new Vector3(midX, centerY, z1 + RailWidth * 0.5f), RailColor, RailRoughness);

        // East and west rails fill the remaining sides.
        AddBar(new Vector3(RailWidth, height, spanZ),
            new Vector3(x0 - RailWidth * 0.5f, centerY, midZ), RailColor, RailRoughness);
        AddBar(new Vector3(RailWidth, height, spanZ),
            new Vector3(x1 + RailWidth * 0.5f, centerY, midZ), RailColor, RailRoughness);

        // The gilt line along the inner edge. This is what actually frames the
        // map, so it is deliberately thin -- at a third of the shelf's width, as
        // it once was, it stopped being a line and became a second wall inside
        // the first.
        // The line rests *on* the shelf rather than inside it, and overhangs the
        // inner edge by TrimProud. Sharing no volume with the shelf means no
        // coplanar faces, which is what caused flickering while the camera moved.
        float trimWidth = RailWidth * 0.08f;
        float trimY = RailTop + TrimRise * 0.5f;
        float trimOffset = trimWidth * 0.5f - TrimProud;

        // North and south lips run the full width and close the corners; the east
        // and west lips stop just short of them so the pieces butt instead of
        // interpenetrating.
        AddBar(new Vector3(spanX + trimWidth * 2f, TrimRise, trimWidth),
            new Vector3(midX, trimY, z0 - trimOffset), TrimColor, TrimRoughness);
        AddBar(new Vector3(spanX + trimWidth * 2f, TrimRise, trimWidth),
            new Vector3(midX, trimY, z1 + trimOffset), TrimColor, TrimRoughness);

        float sideTrimSpan = spanZ - TrimProud * 2f;
        AddBar(new Vector3(trimWidth, TrimRise, sideTrimSpan),
            new Vector3(x0 - trimOffset, trimY, midZ), TrimColor, TrimRoughness);
        AddBar(new Vector3(trimWidth, TrimRise, sideTrimSpan),
            new Vector3(x1 + trimOffset, trimY, midZ), TrimColor, TrimRoughness);

        // Corner markers: just proud of the shelf, so the frame reads as
        // deliberate rather than as four slabs that happen to meet. Kept well
        // inside the shelf's width -- at 1.45x it they were bollards standing
        // clear of the border on every side.
        // Grown at both ends so neither the top nor the bottom face lines up with
        // the shelf they intersect, again to avoid coplanar z-fighting.
        float postWidth = RailWidth * 0.34f;
        float postHeight = height + CornerBonus + TrimProud;
        float postY = centerY + CornerBonus * 0.5f;
        foreach (Vector3 corner in new[]
        {
            new Vector3(x0 - RailWidth * 0.5f, postY, z0 - RailWidth * 0.5f),
            new Vector3(x1 + RailWidth * 0.5f, postY, z0 - RailWidth * 0.5f),
            new Vector3(x0 - RailWidth * 0.5f, postY, z1 + RailWidth * 0.5f),
            new Vector3(x1 + RailWidth * 0.5f, postY, z1 + RailWidth * 0.5f),
        })
        {
            AddBar(new Vector3(postWidth, postHeight, postWidth), corner, TrimColor, TrimRoughness);
        }
        _mesh.Apply();
    }

    private void AddBar(Vector3 size, Vector3 position, ColorF albedo, float roughness) =>
        LitGeometry.AddBox(_mesh, position, size, Vector3.UnitX, Vector3.UnitZ, albedo, roughness);
}
