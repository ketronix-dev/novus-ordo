using Godot;

namespace NovusOrdo;

/// <summary>
/// Seven vertices along a cell edge, ordered clockwise: V1, VA, V2, V3, V4, VB,
/// V5. The middle vertex (V3) lets us carve a river channel down the center of
/// an edge.
///
/// VA and VB were added to give the riverbank a shape. With five points the
/// span from the bank top (V1) to the bed (V3) held exactly one intermediate
/// vertex, so each bank was two straight segments with a single crease, and no
/// choice of height for that crease produces a curve -- it only moves where the
/// crease sits. VA and VB are that missing degree of freedom.
///
/// They are named rather than numbered on purpose. Renumbering the run to
/// V1..V7 would have touched every one of the eighty-odd V-references across
/// the triangulation, and every one of those is a chance to transpose two
/// indices in a way that still compiles and quietly emits a folded triangle.
/// Inserting under new names leaves all existing references meaning exactly
/// what they meant before, and confines the change to the handful of places
/// that walk the edge in order.
///
/// The river's width is unaffected, which is the point of putting the new
/// points outboard of V2 and V4: the water quads span V2..V4 and never see
/// them. They subdivide the bank only.
/// </summary>
public struct EdgeVertices
{
    public Vector3 V1, VA, VA2, VA3, V2, V3, V4, VB3, VB2, VB, V5;

    public EdgeVertices(Vector3 corner1, Vector3 corner2)
    {
        const float b = HexMetrics.ChannelHalfWidth;
        V1 = corner1;
        VA = corner1.Lerp(corner2, b * 0.25f);
        VA2 = corner1.Lerp(corner2, b * 0.5f);
        VA3 = corner1.Lerp(corner2, b * 0.75f);
        V2 = corner1.Lerp(corner2, b);
        V3 = corner1.Lerp(corner2, 0.5f);
        V4 = corner1.Lerp(corner2, 1f - b);
        VB3 = corner1.Lerp(corner2, 1f - b * 0.75f);
        VB2 = corner1.Lerp(corner2, 1f - b * 0.5f);
        VB = corner1.Lerp(corner2, 1f - b * 0.25f);
        V5 = corner2;
    }

    public EdgeVertices(Vector3 corner1, Vector3 corner2, float outerStep)
    {
        V1 = corner1;
        VA = corner1.Lerp(corner2, outerStep * 0.25f);
        VA2 = corner1.Lerp(corner2, outerStep * 0.5f);
        VA3 = corner1.Lerp(corner2, outerStep * 0.75f);
        V2 = corner1.Lerp(corner2, outerStep);
        V3 = corner1.Lerp(corner2, 0.5f);
        V4 = corner1.Lerp(corner2, 1f - outerStep);
        VB3 = corner1.Lerp(corner2, 1f - outerStep * 0.75f);
        VB2 = corner1.Lerp(corner2, 1f - outerStep * 0.5f);
        VB = corner1.Lerp(corner2, 1f - outerStep * 0.25f);
        V5 = corner2;
    }

    /// <summary>
    /// Cut a river channel down the middle of this edge, easing the shoulders
    /// into it instead of dropping them straight off the bank.
    ///
    /// Every path that carves a channel must call this rather than assigning
    /// V3 itself. A cell's own edge and the matching edge on the far side of a
    /// connection are carved separately, and the quad strip between them joins
    /// V2 to V2 and V4 to V4 -- so a shoulder eased on one side and left square
    /// on the other would twist that strip and put a fold in the bank. One
    /// method, called from both, is what keeps the two in step.
    ///
    /// V1 and V5 are untouched by design: they sit on the cell's corners, shared
    /// with the neighbouring edges' fans, and moving them would tear the surface
    /// open along those seams.
    /// </summary>
    public void CarveStreamBed(float streamBedY, float surfaceY)
    {
        float shoulder = Mathf.Max(streamBedY + 0.3f, surfaceY - 0.25f);
        V3.Y = streamBedY;
        V2.Y = shoulder;
        V4.Y = shoulder;

        // The bank's shape. VA and VA2 sit at a third and two thirds along the
        // bank horizontally, and their heights come from a power law rather than
        // from tuned constants:
        //
        //     drop(s) = s ^ BankCurvePower
        //
        // with s measured from the bank top. A power above 1 leaves the top
        // nearly level and steepens towards the water -- concave, flattening
        // outward, which is the profile of a worn bank and the shape that was
        // asked for. Exactly 1 is a straight ramp.
        //
        // The reason there are two points per bank and not one is that the
        // proportions were already right with one: a single midpoint at the
        // quadratic's 0.25 puts the bank at 75% height halfway along, which is
        // what the target profile does. It still looked cut, because three
        // points describe two straight segments and no choice of height makes a
        // polyline of two segments read as a curve. The fix for that is more
        // points, not a better constant.
        VA.Y = Mathf.Lerp(V1.Y, V2.Y, HexMetrics.BankDrop(0.25f));
        VA2.Y = Mathf.Lerp(V1.Y, V2.Y, HexMetrics.BankDrop(0.5f));
        VA3.Y = Mathf.Lerp(V1.Y, V2.Y, HexMetrics.BankDrop(0.75f));
        VB.Y = Mathf.Lerp(V5.Y, V4.Y, HexMetrics.BankDrop(0.25f));
        VB2.Y = Mathf.Lerp(V5.Y, V4.Y, HexMetrics.BankDrop(0.5f));
        VB3.Y = Mathf.Lerp(V5.Y, V4.Y, HexMetrics.BankDrop(0.75f));
    }

    public static EdgeVertices TerraceLerp(EdgeVertices a, EdgeVertices b, int step)
    {
        EdgeVertices result;
        result.V1 = HexMetrics.TerraceLerp(a.V1, b.V1, step);
        result.VA = HexMetrics.TerraceLerp(a.VA, b.VA, step);
        result.VA2 = HexMetrics.TerraceLerp(a.VA2, b.VA2, step);
        result.VA3 = HexMetrics.TerraceLerp(a.VA3, b.VA3, step);
        result.V2 = HexMetrics.TerraceLerp(a.V2, b.V2, step);
        result.V3 = HexMetrics.TerraceLerp(a.V3, b.V3, step);
        result.V4 = HexMetrics.TerraceLerp(a.V4, b.V4, step);
        result.VB3 = HexMetrics.TerraceLerp(a.VB3, b.VB3, step);
        result.VB2 = HexMetrics.TerraceLerp(a.VB2, b.VB2, step);
        result.VB = HexMetrics.TerraceLerp(a.VB, b.VB, step);
        result.V5 = HexMetrics.TerraceLerp(a.V5, b.V5, step);
        return result;
    }
}
