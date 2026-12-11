
namespace NovusOrdo;

/// <summary>
/// Marks the cell under the cursor: a translucent wash over the whole hex, ringed
/// by a bright band on its boundary.
///
/// Both are built from the same perturbed positions the terrain is triangulated
/// from, so the mark sits on the ground and follows the cell's real, irregular
/// shape rather than hovering above it as a flat billboard.
///
/// Two things about it are deliberate and were previously wrong.
///
/// It traces the *whole* hexagon, from GetFirstCorner rather than
/// GetFirstSolidCorner. The solid corners describe only the flat core of a cell;
/// the ring outside them is the blend into its neighbours, and it belongs to this
/// cell just as much. Outlining the core drew a hex noticeably smaller than the
/// one the cursor had picked, and it shrank further whenever SolidFactor was
/// tuned -- the mark has to describe the cell, not the current triangulation of
/// it.
///
/// It also ignores the depth buffer. A hill or a peak standing between the camera
/// and the marked cell used to swallow the mark, which is exactly when knowing
/// what is selected matters most. Drawing it over everything costs the illusion
/// that it lies on the ground, and buys never losing it.
/// </summary>
public sealed class HexCellOutline
{
    public float Thickness = 0.055f;

    public float Lift = 0.1f;

    public ColorF LineColor = new(1f, 0.95f, 0.6f);

    public float FillAlpha = 0.13f;

    public int EdgeSegments = 4;

    public float HaloScale = 2.4f;

    // A dark halo under the bright band. A single pale line is legible over
    // grass and water and all but disappears over sand, which is most of this
    // map's coastline -- and a selection that vanishes on some terrain is
    // worse than one that is merely subtle everywhere. Backing it with dark
    // makes the contrast the mark's own, instead of borrowing it from
    // whatever happens to lie underneath.
    private static readonly ColorF HaloColor = new(0.05f, 0.04f, 0.03f, 0.55f);

    private readonly List<Vector3> _inner = new(), _outer = new(), _haloInner = new(), _haloOuter = new();

    /// <summary>
    /// Append the mark for <paramref name="cell"/> to the overlay: fill first,
    /// then halo, then band, so the ring stays crisp where they overlap. The
    /// overlay is drawn without depth testing -- see the class note: terrain
    /// must never hide the selection.
    /// </summary>
    public void Build(HexCell cell, OverlayBatch overlay)
    {
        Vector3 center = cell.Position;
        _shiftX = cell.Chunk?.OffsetX ?? 0f; // the cell's column may sit a map width away on a wrapping map
        int segments = Mathf.Max(1, EdgeSegments);

        // Walk the full boundary once, sampling both edges of the band at every
        // step, so the two rings stay in lockstep and the quads never twist.
        _inner.Clear();
        _outer.Clear();
        _haloInner.Clear();
        _haloOuter.Clear();
        float halo = Thickness * Mathf.Max(1f, HaloScale);
        for (int d = 0; d < 6; d++)
        {
            Vector3 c1 = HexMetrics.GetFirstCorner((HexDirection)d);
            Vector3 c2 = HexMetrics.GetSecondCorner((HexDirection)d);
            for (int s = 0; s < segments; s++)
            {
                Vector3 corner = c1.Lerp(c2, (float)s / segments);
                _inner.Add(Perturbed(center + corner * (1f - Thickness)));
                _outer.Add(Perturbed(center + corner * (1f + Thickness)));
                _haloInner.Add(Perturbed(center + corner * (1f - halo)));
                _haloOuter.Add(Perturbed(center + corner * (1f + halo)));
            }
        }

        ColorF fill = LineColor;
        fill.A = FillAlpha;
        AddFan(overlay, Perturbed(center), _haloInner, fill);
        AddRing(overlay, _haloInner, _haloOuter, HaloColor);
        AddRing(overlay, _inner, _outer, LineColor);
    }

    private static void AddRing(OverlayBatch overlay, List<Vector3> inner, List<Vector3> outer, ColorF color)
    {
        int count = inner.Count;
        for (int i = 0; i < count; i++)
        {
            int j = (i + 1) % count;   // wraps, which is what closes the ring
            overlay.AddTriangle(inner[i], outer[i], inner[j], color);
            overlay.AddTriangle(inner[j], outer[i], outer[j], color);
        }
    }

    private static void AddFan(OverlayBatch overlay, Vector3 center, List<Vector3> ring, ColorF color)
    {
        for (int i = 0; i < ring.Count; i++)
        {
            overlay.AddTriangle(center, ring[(i + 1) % ring.Count], ring[i], color);
        }
    }

    private float _shiftX;

    // Where the terrain mesh puts this point (HexMesh.Place: relief and mountain rise on the
    // perturbed spot), lifted a touch, then moved with the cell's wrapping column.
    private Vector3 Perturbed(Vector3 position)
    {
        Vector3 p = HexMetrics.Perturb(position);
        p.Y += HexMetrics.GroundRelief(p) + HexMetrics.MountainRise(p) + Lift;
        p.X += _shiftX;
        return p;
    }
}
