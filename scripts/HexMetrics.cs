using Godot;

namespace NovusOrdo;

/// <summary>
/// Static geometric constants shared by all hex cells.
/// Hexagons are pointy-top, laid out on the XZ plane (Y is up).
/// </summary>
public static class HexMetrics
{
    public const float OuterRadius = 10f;

    // Inner radius = outer radius * sqrt(3)/2.
    public const float InnerRadius = OuterRadius * 0.866025404f;

    /// <summary>
    /// The six corners of a hexagon relative to its center, clockwise from the
    /// top (+Z). The first corner is duplicated at the end so triangulation can
    /// safely index corner[i + 1] without wrapping logic.
    /// </summary>
    public static readonly Vector3[] Corners =
    {
        new Vector3(0f, 0f, OuterRadius),
        new Vector3(InnerRadius, 0f, 0.5f * OuterRadius),
        new Vector3(InnerRadius, 0f, -0.5f * OuterRadius),
        new Vector3(0f, 0f, -OuterRadius),
        new Vector3(-InnerRadius, 0f, -0.5f * OuterRadius),
        new Vector3(-InnerRadius, 0f, 0.5f * OuterRadius),
        new Vector3(0f, 0f, OuterRadius),
    };
}
