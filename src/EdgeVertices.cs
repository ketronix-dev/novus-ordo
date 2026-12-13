
namespace NovusOrdo;

/// <summary>
/// Eleven vertices along a cell edge, clockwise. Water spans V2 to V4
/// over the bed at V3. Three intermediate vertices shape each bank.
/// </summary>
public struct EdgeVertices
{
    public Vector3 V1, VA, VA2, VA3, V2, V3, V4, VB3, VB2, VB, V5;
    public float Channel; // Wetness at V2..V4, fading to zero across a mouth.

    public EdgeVertices(Vector3 corner1, Vector3 corner2, float channelWidth = 1f)
    {
        float b = 0.5f - (0.5f - HexMetrics.BankInset) * channelWidth;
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
    public void CarveStreamBed(HexCell cell, float channelWidth)
    {
        if (channelWidth < 1f) this = new EdgeVertices(V1, V5, channelWidth);
        // The water ends at V2/V4. Bury its edges in the bank, even after
        // the terrain's curved subdivision rounds the lip.
        float shoulder = cell.IsMountainSpring ? cell.Position.Y : cell.RiverSurfaceY + 0.18f;
        Channel = cell.IsMountainSpring ? 0f : 1f;
        V3.Y = cell.StreamBedY;
        V2.Y = shoulder;
        V4.Y = shoulder;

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
        result.Channel = Mathf.Lerp(a.Channel, b.Channel, step * HexMetrics.HorizontalTerraceStepSize);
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
