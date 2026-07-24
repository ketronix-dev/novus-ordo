using Godot;

namespace NovusOrdo;

/// <summary>Five independent random values used to place and vary features.</summary>
public struct HexHash
{
    public float A, B, C, D, E;

    public static HexHash Create(RandomNumberGenerator rng)
    {
        HexHash hash;
        hash.A = rng.Randf() * 0.999f;
        hash.B = rng.Randf() * 0.999f;
        hash.C = rng.Randf() * 0.999f;
        hash.D = rng.Randf() * 0.999f;
        hash.E = rng.Randf() * 0.999f;
        return hash;
    }
}
