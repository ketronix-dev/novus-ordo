global using System;
global using System.Collections.Generic;
global using System.Numerics;

namespace NovusOrdo;

/// <summary>Float helpers in the shape the hex-map code was written against.</summary>
public static class Mathf
{
    public const float Pi = MathF.PI;
    public const float Tau = MathF.PI * 2f;

    public static float Abs(float v) => MathF.Abs(v);
    public static int Abs(int v) => Math.Abs(v);
    public static float Min(float a, float b) => MathF.Min(a, b);
    public static int Min(int a, int b) => Math.Min(a, b);
    public static float Max(float a, float b) => MathF.Max(a, b);
    public static int Max(int a, int b) => Math.Max(a, b);
    public static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    public static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;
    public static float InverseLerp(float a, float b, float v) => (v - a) / (b - a);
    public static float Pow(float a, float b) => MathF.Pow(a, b);
    public static float Sqrt(float v) => MathF.Sqrt(v);
    public static float Sin(float v) => MathF.Sin(v);
    public static float Cos(float v) => MathF.Cos(v);
    public static float Atan2(float y, float x) => MathF.Atan2(y, x);
    public static float Floor(float v) => MathF.Floor(v);
    public static float Ceil(float v) => MathF.Ceiling(v);
    public static float Round(float v) => MathF.Round(v);
    public static float Exp(float v) => MathF.Exp(v);
    public static float PosMod(float a, float b)
    {
        float r = a % b;
        return r < 0f ? r + b : r;
    }
    public static int PosMod(int a, int b)
    {
        int r = a % b;
        return r < 0 ? r + b : r;
    }
    public static int FloorToInt(float v) => (int)MathF.Floor(v);
    public static int CeilToInt(float v) => (int)MathF.Ceiling(v);
    // Halves round to even, matching the rounding the generator was tuned with.
    public static int RoundToInt(float v) => (int)MathF.Round(v);
    public static float DegToRad(float deg) => deg * (MathF.PI / 180f);
    public static float RadToDeg(float rad) => rad * (180f / MathF.PI);
    public static float SmoothStep(float from, float to, float v)
    {
        float t = Clamp((v - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
    public static float MoveToward(float from, float to, float delta) =>
        MathF.Abs(to - from) <= delta ? to : from + MathF.Sign(to - from) * delta;
    public static float LerpAngle(float from, float to, float t)
    {
        float diff = (to - from) % Tau;
        float dist = (2f * diff) % Tau - diff;
        return from + dist * t;
    }
}

/// <summary>Vector conveniences used throughout the triangulation code.</summary>
public static class VectorExtensions
{
    extension(Vector3 v)
    {
        public static Vector3 Up => Vector3.UnitY;
        public static Vector3 Down => -Vector3.UnitY;
        public static Vector3 Right => Vector3.UnitX;
        public static Vector3 Back => Vector3.UnitZ;
        public static Vector3 Forward => -Vector3.UnitZ;

        public Vector3 Lerp(Vector3 to, float t) => Vector3.Lerp(v, to, t);
        public Vector3 Normalized()
        {
            float len = v.Length();
            return len > 0f ? v / len : Vector3.Zero;
        }
        public Vector3 Cross(Vector3 b) => Vector3.Cross(v, b);
        public float Dot(Vector3 b) => Vector3.Dot(v, b);
        public float DistanceTo(Vector3 b) => Vector3.Distance(v, b);
        public float DistanceSquaredTo(Vector3 b) => Vector3.DistanceSquared(v, b);
    }

    extension(Vector4 v)
    {
        public Vector4 Lerp(Vector4 to, float t) => Vector4.Lerp(v, to, t);
    }

    extension(Vector2 v)
    {
        public Vector2 Lerp(Vector2 to, float t) => Vector2.Lerp(v, to, t);
        public Vector2 Normalized()
        {
            float len = v.Length();
            return len > 0f ? v / len : Vector2.Zero;
        }
        public float Dot(Vector2 b) => Vector2.Dot(v, b);
        public float DistanceTo(Vector2 b) => Vector2.Distance(v, b);
    }
}

/// <summary>
/// Float RGBA colour. Used for vertex data (splat weights) and material
/// constants; raylib's own Color is 8-bit and only appears at draw calls.
/// </summary>
public struct ColorF
{
    public float R, G, B, A;

    public ColorF(float r, float g, float b, float a = 1f)
    {
        R = r; G = g; B = b; A = a;
    }

    public static readonly ColorF White = new(1f, 1f, 1f);
    public static readonly ColorF Black = new(0f, 0f, 0f);
    public static readonly ColorF Red = new(1f, 0f, 0f);
    public static readonly ColorF Blue = new(0f, 0f, 1f);
    public static readonly ColorF Transparent = new(0f, 0f, 0f, 0f);

    public float this[int i]
    {
        readonly get => i switch { 0 => R, 1 => G, 2 => B, _ => A };
        set
        {
            switch (i)
            {
                case 0: R = value; break;
                case 1: G = value; break;
                case 2: B = value; break;
                default: A = value; break;
            }
        }
    }

    public readonly ColorF Lerp(ColorF to, float t) => new(
        R + (to.R - R) * t, G + (to.G - G) * t, B + (to.B - B) * t, A + (to.A - A) * t);

    private static float ToLinear(float c) =>
        c < 0.04045f ? c * (1f / 12.92f) : MathF.Pow((c + 0.055f) * (1f / 1.055f), 2.4f);

    public readonly ColorF SrgbToLinear() => new(ToLinear(R), ToLinear(G), ToLinear(B), A);

    /// <summary>Linear to sRGB by a plain 2.2 gamma: close enough for UI swatches and 8-bit textures.</summary>
    public readonly ColorF ToSrgb() => new(MathF.Pow(R, 1f / 2.2f), MathF.Pow(G, 1f / 2.2f), MathF.Pow(B, 1f / 2.2f), A);

    public readonly Vector4 ToVector4() => new(R, G, B, A);
    public readonly Vector3 ToVector3() => new(R, G, B);

    public readonly Raylib_cs.Color ToRaylib() => new(
        (byte)Math.Clamp((int)MathF.Round(R * 255f), 0, 255),
        (byte)Math.Clamp((int)MathF.Round(G * 255f), 0, 255),
        (byte)Math.Clamp((int)MathF.Round(B * 255f), 0, 255),
        (byte)Math.Clamp((int)MathF.Round(A * 255f), 0, 255));

    public static ColorF operator +(ColorF a, ColorF b) => new(a.R + b.R, a.G + b.G, a.B + b.B, a.A + b.A);
    public static ColorF operator -(ColorF a, ColorF b) => new(a.R - b.R, a.G - b.G, a.B - b.B, a.A - b.A);
    public static ColorF operator *(ColorF a, float s) => new(a.R * s, a.G * s, a.B * s, a.A * s);
    public static ColorF operator *(float s, ColorF a) => a * s;
    public static ColorF operator *(ColorF a, ColorF b) => new(a.R * b.R, a.G * b.G, a.B * b.B, a.A * b.A);
}

/// <summary>Seedable random source with inclusive integer ranges.</summary>
public sealed class Rng
{
    private Random _random = new();
    private ulong _seed;

    public ulong Seed
    {
        get => _seed;
        set
        {
            _seed = value;
            _random = new Random(unchecked((int)(value ^ (value >> 32))));
        }
    }

    public void Randomize() => Seed = (ulong)Random.Shared.NextInt64();

    /// <summary>Uniform float in [0, 1).</summary>
    public float Randf() => _random.NextSingle();

    public float RandfRange(float from, float to) => from + (to - from) * _random.NextSingle();

    /// <summary>Uniform integer in [from, to], both ends included.</summary>
    public int RandiRange(int from, int to) => from > to ? from : _random.Next(from, to + 1);

    public uint Randi() => (uint)_random.NextInt64(0, 1L << 32);
}
