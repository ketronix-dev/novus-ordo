using Godot;

namespace NovusOrdo;

/// <summary>
/// Cube/axial hex coordinates. Only X and Z are stored; Y is derived because
/// X + Y + Z == 0 for cube coordinates.
/// </summary>
public struct HexCoordinates
{
    public int X { get; private set; }
    public int Z { get; private set; }

    public int Y => -X - Z;

    public HexCoordinates(int x, int z)
    {
        // On a wrapping map, columns teleport at most half a map in either
        // direction, so a single correction brings X back into range.
        if (HexMetrics.Wrapping)
        {
            int oX = x + z / 2;
            if (oX < 0)
            {
                x += HexMetrics.WrapSize;
            }
            else if (oX >= HexMetrics.WrapSize)
            {
                x -= HexMetrics.WrapSize;
            }
        }
        X = x;
        Z = z;
    }

    /// <summary>
    /// Convert rectangular offset coordinates (from the grid loop) into axial
    /// coordinates by undoing the horizontal row shift.
    /// </summary>
    public static HexCoordinates FromOffsetCoordinates(int x, int z)
    {
        return new HexCoordinates(x - z / 2, z);
    }

    /// <summary>
    /// Convert a local-space position into hex coordinates, with rounding
    /// correction near cell edges (discard the most-rounded component).
    /// </summary>
    public static HexCoordinates FromPosition(Vector3 position)
    {
        float x = position.X / HexMetrics.InnerDiameter;
        float y = -x;

        float offset = position.Z / (HexMetrics.OuterRadius * 3f);
        x -= offset;
        y -= offset;

        int iX = Mathf.RoundToInt(x);
        int iY = Mathf.RoundToInt(y);
        int iZ = Mathf.RoundToInt(-x - y);

        if (iX + iY + iZ != 0)
        {
            float dX = Mathf.Abs(x - iX);
            float dY = Mathf.Abs(y - iY);
            float dZ = Mathf.Abs(-x - y - iZ);

            if (dX > dY && dX > dZ)
            {
                iX = -iY - iZ;
            }
            else if (dZ > dY)
            {
                iZ = -iX - iY;
            }
        }

        return new HexCoordinates(iX, iZ);
    }

    public int DistanceTo(HexCoordinates other)
    {
        int xy = Mathf.Abs(X - other.X) + Mathf.Abs(Y - other.Y);

        // On a wrapping map the way around the seam may be shorter, so try
        // wrapping the other coordinate both ways and keep the best.
        if (HexMetrics.Wrapping)
        {
            other.X += HexMetrics.WrapSize;
            int xyWrapped = Mathf.Abs(X - other.X) + Mathf.Abs(Y - other.Y);
            if (xyWrapped < xy)
            {
                xy = xyWrapped;
            }
            else
            {
                other.X -= 2 * HexMetrics.WrapSize;
                xyWrapped = Mathf.Abs(X - other.X) + Mathf.Abs(Y - other.Y);
                if (xyWrapped < xy)
                {
                    xy = xyWrapped;
                }
            }
        }

        return (xy + Mathf.Abs(Z - other.Z)) / 2;
    }

    public override string ToString()
    {
        return "(" + X + ", " + Y + ", " + Z + ")";
    }

    public string ToStringOnSeparateLines()
    {
        return X + "\n" + Y + "\n" + Z;
    }

    public void Save(System.IO.BinaryWriter writer)
    {
        writer.Write(X);
        writer.Write(Z);
    }

    public static HexCoordinates Load(System.IO.BinaryReader reader)
    {
        HexCoordinates c = new HexCoordinates(reader.ReadInt32(), reader.ReadInt32());
        return c;
    }
}
