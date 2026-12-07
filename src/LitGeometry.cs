namespace NovusOrdo;

/// <summary>
/// Builders for "lit" meshes: plain geometry whose material rides in the
/// vertex data -- linear albedo in the cell-weights slot, roughness in uv.x.
/// The target mesh must have UseCellData and UseUv set.
/// </summary>
public static class LitGeometry
{
    /// <summary>
    /// Append a box centred on <paramref name="center"/>. <paramref name="right"/>
    /// and <paramref name="back"/> are its local X and Z axes (unit length, or
    /// scaled to stretch the box); Y is always up.
    /// </summary>
    public static void AddBox(HexMesh mesh, Vector3 center, Vector3 size, Vector3 right, Vector3 back,
        ColorF albedo, float roughness)
    {
        Vector3 ex = right * (size.X * 0.5f);
        Vector3 ey = Vector3.UnitY * (size.Y * 0.5f);
        Vector3 ez = back * (size.Z * 0.5f);
        AddBoxFace(mesh, center, ex, ey, ez, albedo, roughness);
        AddBoxFace(mesh, center, -ex, ey, ez, albedo, roughness);
        AddBoxFace(mesh, center, ey, ez, ex, albedo, roughness);
        AddBoxFace(mesh, center, -ey, ez, ex, albedo, roughness);
        AddBoxFace(mesh, center, ez, ex, ey, albedo, roughness);
        AddBoxFace(mesh, center, -ez, ex, ey, albedo, roughness);
    }

    /// <summary>One face of a box: outward half-axis <paramref name="n"/>, spanned by the other two.</summary>
    private static void AddBoxFace(HexMesh mesh, Vector3 center, Vector3 n, Vector3 a, Vector3 b,
        ColorF albedo, float roughness)
    {
        // The mesh builder's quads face along (v3 - v1) x (v2 - v1); order the
        // spanning axes so that points outwards.
        if (Vector3.Dot(Vector3.Cross(b, a), n) < 0f)
        {
            (a, b) = (b, a);
        }
        Vector3 c = center + n;
        AddQuad(mesh, c - a - b, c + a - b, c - a + b, c + a + b, albedo, roughness);
    }

    public static void AddQuad(HexMesh mesh, Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4,
        ColorF albedo, float roughness)
    {
        mesh.AddQuadUnperturbed(v1, v2, v3, v4);
        mesh.AddQuadCellData(Vector3.Zero, albedo);
        var uv = new Vector2(roughness, 0f);
        mesh.AddQuadUV(uv, uv, uv, uv);
    }
}
