using System.Text.Json;
using System.Linq;

namespace NovusOrdo;

/// <summary>Farms and construction stages, fitted to the full-detail collision surface.</summary>
public sealed class FarmModels : IDisposable
{
    private sealed class Part
    {
        public string Group { get; set; }
        public bool Foundation { get; set; }
        public int Stage { get; set; }
        public float[] Anchor { get; set; }
        public float[] Color { get; set; }
        public float Roughness { get; set; }
        public float[][] Vertices { get; set; }
        public int[][] Triangles { get; set; }
    }

    private Part[] _parts;
    private readonly Dictionary<int, HexMesh[]> _meshes = new();
    private int _gridVersion = -1;
    private readonly HashSet<int> _cells = new();
    private readonly HashSet<int> _built = new();
    private readonly Dictionary<int, float> _progress = new();
    public int Version { get; private set; }

    public void Update(HexGrid grid, Economy economy)
    {
        var cells = new HashSet<int>();
        var built = new HashSet<int>();
        _progress.Clear();
        if (economy != null)
        {
            foreach ((int cell, int building) in economy.Built)
                if (building == Economy.Farm) { cells.Add(cell); built.Add(cell); _progress[cell] = 1f; }
            foreach (Construction c in economy.Queue)
                if (c.Building == Economy.Farm)
                {
                    cells.Add(c.Cell);
                    _progress[c.Cell] = Math.Clamp(c.DaysDone / Economy.Buildings[c.Building].Days, 0f, 1f);
                }
        }
        if (_gridVersion == grid.MeshVersion && cells.SetEquals(_cells))
        {
            if (!built.SetEquals(_built))
            {
                _built.Clear();
                _built.UnionWith(built);
                Version++;
            }
            return;
        }
        _gridVersion = grid.MeshVersion;
        foreach (HexMesh[] meshes in _meshes.Values)
            foreach (HexMesh mesh in meshes) mesh.Release();
        _meshes.Clear();
        _cells.Clear();
        _cells.UnionWith(cells);
        _built.Clear();
        _built.UnionWith(built);
        if (cells.Count != 0)
        {
            _parts ??= JsonSerializer.Deserialize<Part[]>(System.IO.File.ReadAllText(Assets.Path("models/farm.json")),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            foreach (int index in cells)
                _meshes.Add(index, Build(grid, grid.GetCellByIndex(index)));
        }
        Version++;
    }

    private HexMesh[] Build(HexGrid grid, HexCell cell)
    {
        var meshes = new HexMesh[4];
        for (int i = 0; i < meshes.Length; i++)
        {
            meshes[i] = new HexMesh { UseCellData = true, UseUv = true };
            meshes[i].Clear();
        }
        Vector3 origin = cell.Position;
        float Ground(float x, float z) => grid.GroundHeight(origin + new Vector3(x, 0f, z)) ?? origin.Y;
        float Platform(float x0, float x1, float z0, float z1)
        {
            float top = float.MinValue;
            for (float x = x0; x <= x1 + 0.01f; x += 0.5f)
                for (float z = z0; z <= z1 + 0.01f; z += 0.5f)
                    top = MathF.Max(top, Ground(x, z));
            return top;
        }
        // Every building (any group but ground and prop) stands level on the
        // highest ground under its own footprint.
        var platforms = new Dictionary<string, float>();
        foreach (IGrouping<string, Part> building in _parts
            .Where(p => p.Group != "ground" && p.Group != "prop").GroupBy(p => p.Group))
        {
            IEnumerable<float[]> points = building.SelectMany(p => p.Vertices);
            platforms[building.Key] = Platform(points.Min(v => v[0]), points.Max(v => v[0]),
                points.Min(v => v[2]), points.Max(v => v[2]));
        }
        foreach (Part part in _parts)
        {
            HexMesh mesh = meshes[part.Stage];
            float height = platforms.TryGetValue(part.Group, out float level)
                ? level : Ground(part.Anchor[0], part.Anchor[1]);
            var vertices = new Vector3[part.Vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                float[] v = part.Vertices[i];
                float ground = part.Group == "ground" || (part.Foundation && v[1] < 0.01f)
                    ? Ground(v[0], v[2]) : height;
                vertices[i] = origin + new Vector3(v[0], ground - origin.Y + v[1], v[2]);
            }
            var color = new ColorF(part.Color[0], part.Color[1], part.Color[2]);
            var uv = new Vector2(part.Roughness, 0f);
            foreach (int[] t in part.Triangles)
            {
                mesh.AddTriangleUnperturbed(vertices[t[0]], vertices[t[1]], vertices[t[2]]);
                mesh.AddTriangleCellData(Vector3.Zero, color);
                mesh.AddTriangleUV(uv, uv, uv);
            }
        }
        foreach (HexMesh mesh in meshes) mesh.Apply();
        return meshes;
    }

    public void Draw(HexGrid grid, ShaderProgram shader, bool wrapped)
    {
        foreach ((int cell, HexMesh[] meshes) in _meshes)
        {
            shader.Set("u_offset", wrapped ? new Vector3(grid.GetCellByIndex(cell).Chunk.OffsetX, 0f, 0f) : Vector3.Zero);
            float progress = _progress[cell];
            for (int stage = 0; stage < meshes.Length; stage++)
            {
                float start = stage switch { 0 => 0f, 1 => 0.16f, 2 => 0.48f, _ => 0.72f };
                float end = stage switch { 0 => 0.20f, 1 => 0.58f, 2 => 0.82f, _ => 1f };
                if (progress <= start) continue;
                float amount = Mathf.SmoothStep(start, end, progress);
                float rise = stage == 1 ? 2.4f : stage == 2 ? 1f : 0.4f;
                shader.Set("u_buildRise", (amount - 1f) * rise);
                meshes[stage].Draw();
            }
        }
        shader.Set("u_buildRise", 0f);
    }

    public void DrawBake()
    {
        foreach (int cell in _built)
            foreach (HexMesh mesh in _meshes[cell]) mesh.Draw();
    }

    public void Dispose()
    {
        foreach (HexMesh[] meshes in _meshes.Values)
            foreach (HexMesh mesh in meshes) mesh.Release();
        _meshes.Clear();
    }
}
