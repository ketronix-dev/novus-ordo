using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// A GLSL 330 program assembled from files in assets/shaders. Every stage is
/// prefixed with the version line and common.glsl; extra includes (such as
/// water.glsl) are listed explicitly. Uniform locations are cached by name.
/// </summary>
public sealed unsafe class ShaderProgram
{
    private readonly Dictionary<string, int> _locations = new();
    private int _nextSlot;

    public uint Id { get; }

    public ShaderProgram(string vertex, string fragment, params string[] fragmentIncludes)
    {
        string common = Load("common.glsl");
        string vs = "#version 330 core\n" + common + "\n" + Load(vertex);
        string fs = "#version 330 core\n" + common + "\n";
        foreach (string include in fragmentIncludes)
        {
            fs += Load(include) + "\n";
        }
        fs += Load(fragment);
        Shader shader = Raylib.LoadShaderFromMemory(vs, fs);
        if (shader.Id == 0 || shader.Id == Rlgl.GetShaderIdDefault())
        {
            throw new InvalidOperationException($"Shader {vertex} + {fragment} failed to compile (see log above).");
        }
        Id = shader.Id;
    }

    private static string Load(string name) => System.IO.File.ReadAllText(Assets.Path("shaders/" + name));

    /// <summary>Bind the program; texture slots handed out by <see cref="Texture"/> restart at 0.</summary>
    public void Use()
    {
        Rlgl.EnableShader(Id);
        _nextSlot = 0;
    }

    private int Loc(string name)
    {
        if (!_locations.TryGetValue(name, out int loc))
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");
            fixed (byte* p = bytes)
            {
                loc = Rlgl.GetLocationUniform(Id, (sbyte*)p);
            }
            _locations[name] = loc;
        }
        return loc;
    }

    public void Set(string name, int value)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            Rlgl.SetUniform(loc, &value, (int)ShaderUniformDataType.Int, 1);
        }
    }

    public void Set(string name, float value)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            Rlgl.SetUniform(loc, &value, (int)ShaderUniformDataType.Float, 1);
        }
    }

    public void Set(string name, Vector2 value)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            Rlgl.SetUniform(loc, &value, (int)ShaderUniformDataType.Vec2, 1);
        }
    }

    public void Set(string name, Vector3 value)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            Rlgl.SetUniform(loc, &value, (int)ShaderUniformDataType.Vec3, 1);
        }
    }

    public void Set(string name, Vector4 value)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            Rlgl.SetUniform(loc, &value, (int)ShaderUniformDataType.Vec4, 1);
        }
    }

    public void Set(string name, Vector3[] values)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            fixed (Vector3* p = values)
            {
                Rlgl.SetUniform(loc, p, (int)ShaderUniformDataType.Vec3, values.Length);
            }
        }
    }

    /// <summary>Upload a matrix built with Raymath (raylib's convention).</summary>
    public void Set(string name, Matrix4x4 value)
    {
        int loc = Loc(name);
        if (loc >= 0)
        {
            Rlgl.SetUniformMatrix(loc, value);
        }
    }

    /// <summary>Bind a texture to the next free slot and point the sampler at it.</summary>
    public void Texture(string name, uint textureId)
    {
        int slot = _nextSlot++;
        Rlgl.ActiveTextureSlot(slot);
        Rlgl.EnableTexture(textureId);
        Set(name, slot);
    }
}
