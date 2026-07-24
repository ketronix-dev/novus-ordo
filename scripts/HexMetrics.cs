using Godot;

namespace NovusOrdo;

/// <summary>
/// Static geometric constants shared by all hex cells. Hexagons are pointy-top,
/// laid out on the XZ plane (Y is up). A solid inner region keeps each cell's
/// core a flat color, while the outer ring blends into neighbors.
/// </summary>
public static class HexMetrics
{
    public const float OuterRadius = 10f;

    // Inner radius = outer radius * sqrt(3)/2.
    public const float InnerRadius = OuterRadius * 0.866025404f;

    // Fraction of the hexagon that stays a solid color; the rest is a blend ring.
    public const float SolidFactor = 0.75f;
    public const float BlendFactor = 1f - SolidFactor;

    // Vertical size of one elevation level.
    public const float ElevationStep = 5f;

    // Terracing: each slope is split into flat terraces separated by short risers.
    public const int TerracesPerSlope = 2;
    public const int TerraceSteps = TerracesPerSlope * 2 + 1;
    public const float HorizontalTerraceStepSize = 1f / TerraceSteps;
    public const float VerticalTerraceStepSize = 1f / (TerracesPerSlope + 1);

    // The six corners relative to the cell center, clockwise from the top (+Z).
    // The first corner is duplicated so corner[i + 1] never goes out of bounds.
    private static readonly Vector3[] Corners =
    {
        new Vector3(0f, 0f, OuterRadius),
        new Vector3(InnerRadius, 0f, 0.5f * OuterRadius),
        new Vector3(InnerRadius, 0f, -0.5f * OuterRadius),
        new Vector3(0f, 0f, -OuterRadius),
        new Vector3(-InnerRadius, 0f, -0.5f * OuterRadius),
        new Vector3(-InnerRadius, 0f, 0.5f * OuterRadius),
        new Vector3(0f, 0f, OuterRadius),
    };

    public static Vector3 GetFirstCorner(HexDirection direction)
    {
        return Corners[(int)direction];
    }

    public static Vector3 GetSecondCorner(HexDirection direction)
    {
        return Corners[(int)direction + 1];
    }

    public static Vector3 GetFirstSolidCorner(HexDirection direction)
    {
        return Corners[(int)direction] * SolidFactor;
    }

    public static Vector3 GetSecondSolidCorner(HexDirection direction)
    {
        return Corners[(int)direction + 1] * SolidFactor;
    }

    /// <summary>
    /// Offset from a cell's solid corner across the blend region to the shared
    /// edge with its neighbor (a full bridge reaches the neighbor's solid edge).
    /// </summary>
    public static Vector3 GetBridge(HexDirection direction)
    {
        return (Corners[(int)direction] + Corners[(int)direction + 1]) * BlendFactor;
    }

    /// <summary>
    /// Interpolate along a terraced slope. The vertical component only advances
    /// on odd steps, producing flat terraces separated by risers.
    /// </summary>
    public static Vector3 TerraceLerp(Vector3 a, Vector3 b, int step)
    {
        float h = step * HorizontalTerraceStepSize;
        a.X += (b.X - a.X) * h;
        a.Z += (b.Z - a.Z) * h;
        float v = ((step + 1) / 2) * VerticalTerraceStepSize;
        a.Y += (b.Y - a.Y) * v;
        return a;
    }

    public static Color TerraceLerp(Color a, Color b, int step)
    {
        float h = step * HorizontalTerraceStepSize;
        return a.Lerp(b, h);
    }

    public static HexEdgeType GetEdgeType(int elevation1, int elevation2)
    {
        if (elevation1 == elevation2)
        {
            return HexEdgeType.Flat;
        }
        int delta = elevation2 - elevation1;
        if (delta == 1 || delta == -1)
        {
            return HexEdgeType.Slope;
        }
        return HexEdgeType.Cliff;
    }
}
