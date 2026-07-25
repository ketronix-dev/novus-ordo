using Godot;

namespace NovusOrdo;

/// <summary>
/// A decorative stone frame around the map, in the spirit of an old chart's
/// border. It sits slightly on top of the outermost cells, which hides the
/// ragged staggered edge of the hex grid, and rises just above the water so the
/// sea reads as being held in a basin while mountains still stand over it.
///
/// Purely cosmetic: no cell data, no fog, nothing else depends on it. A wrapping
/// map has no east/west edge to frame, so it is simply left empty in that case.
/// </summary>
public partial class HexMapBorder : Node3D
{
    /// <summary>Thickness of the rail, in world units (a cell is ~17 wide).</summary>
    [Export] public float RailWidth = 16f;

    /// <summary>Top of the rail. Default clears the default water surface (7.5).</summary>
    [Export] public float RailTop = 11f;

    /// <summary>Bottom of the rail. Default reaches below the lowest terrain (-6).</summary>
    [Export] public float RailBottom = -9f;

    /// <summary>
    /// Safety margin on top of the overlap computed from the grid metrics, in
    /// case a cell is perturbed further out than expected.
    /// </summary>
    [Export] public float ExtraOverlap = 1f;

    /// <summary>Extra height and girth of the corner posts.</summary>
    [Export] public float CornerBonus = 4f;

    /// <summary>Height of the raised lip running along the rail's inner edge.</summary>
    [Export] public float TrimRise = 2.5f;

    /// <summary>
    /// How far the lip stands proud of the rail's inner face. Must stay above
    /// zero: flush faces would be coplanar with the rail and z-fight, which
    /// shows up as flickering while the camera moves.
    /// </summary>
    [Export] public float TrimProud = 0.8f;

    private static StandardMaterial3D _railMaterial;
    private static StandardMaterial3D _postMaterial;
    private static StandardMaterial3D _trimMaterial;

    /// <summary>(Re)build the frame for a map of the given size. Pass wrapping to skip it.</summary>
    public void Build(int cellCountX, int cellCountZ, bool wrapping)
    {
        // Detach immediately rather than relying on QueueFree alone, which only
        // takes effect at the end of the frame: rebuilding twice in one frame
        // would otherwise leave the previous frame's parts in the scene.
        foreach (Node child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }

        if (wrapping || cellCountX <= 0 || cellCountZ <= 0)
        {
            return;
        }

        EnsureMaterials();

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
            new Vector3(midX, centerY, z0 - RailWidth * 0.5f), _railMaterial);
        AddBar(new Vector3(spanX + RailWidth * 2f, height, RailWidth),
            new Vector3(midX, centerY, z1 + RailWidth * 0.5f), _railMaterial);

        // East and west rails fill the remaining sides.
        AddBar(new Vector3(RailWidth, height, spanZ),
            new Vector3(x0 - RailWidth * 0.5f, centerY, midZ), _railMaterial);
        AddBar(new Vector3(RailWidth, height, spanZ),
            new Vector3(x1 + RailWidth * 0.5f, centerY, midZ), _railMaterial);

        // A raised lip along the inner edge gives the rail a stepped profile, so
        // it reads as moulding rather than as a plain wall.
        // The lip rests *on* the rail rather than inside it, and overhangs the
        // inner edge by TrimProud. Sharing no volume with the rail means no
        // coplanar faces, which is what caused flickering while the camera moved.
        float trimWidth = RailWidth * 0.34f;
        float trimY = RailTop + TrimRise * 0.5f;
        float trimOffset = trimWidth * 0.5f - TrimProud;

        // North and south lips run the full width and close the corners; the east
        // and west lips stop just short of them so the pieces butt instead of
        // interpenetrating.
        AddBar(new Vector3(spanX + trimWidth * 2f, TrimRise, trimWidth),
            new Vector3(midX, trimY, z0 - trimOffset), _trimMaterial);
        AddBar(new Vector3(spanX + trimWidth * 2f, TrimRise, trimWidth),
            new Vector3(midX, trimY, z1 + trimOffset), _trimMaterial);

        float sideTrimSpan = spanZ - TrimProud * 2f;
        AddBar(new Vector3(trimWidth, TrimRise, sideTrimSpan),
            new Vector3(x0 - trimOffset, trimY, midZ), _trimMaterial);
        AddBar(new Vector3(trimWidth, TrimRise, sideTrimSpan),
            new Vector3(x1 + trimOffset, trimY, midZ), _trimMaterial);

        // Corner posts: taller and thicker, so the frame reads as deliberate
        // rather than as four boxes that happen to meet.
        // Grown at both ends so neither the top nor the bottom face lines up with
        // the rails they intersect, again to avoid coplanar z-fighting.
        float postWidth = RailWidth * 1.45f;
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
            AddBar(new Vector3(postWidth, postHeight, postWidth), corner, _postMaterial);
        }
    }

    private void AddBar(Vector3 size, Vector3 position, StandardMaterial3D material)
    {
        AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = material,
            Position = position,
        });
    }

    private static void EnsureMaterials()
    {
        // Warm, aged-timber tones: they read as a deliberate frame and separate
        // cleanly from the neutral grey background.
        _railMaterial ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(0.27f, 0.19f, 0.13f),
            Roughness = 0.95f,
        };
        _postMaterial ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(0.20f, 0.14f, 0.10f),
            Roughness = 0.9f,
        };
        _trimMaterial ??= new StandardMaterial3D
        {
            AlbedoColor = new Color(0.46f, 0.35f, 0.22f),
            Roughness = 0.8f,
        };
    }
}
