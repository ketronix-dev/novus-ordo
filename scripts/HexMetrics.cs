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
}
