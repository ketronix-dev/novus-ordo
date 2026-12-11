namespace NovusOrdo;

public enum ResourceCategory { Food, Building, Fuel, Ore, Precious, Luxury }

public enum ResourceRarity { Common, Uncommon, Rare, VeryRare }

/// <summary>
/// One kind of natural resource: where it can lie, how rare it is, how many
/// hexes one deposit spans and how it is drawn.
/// </summary>
/// <param name="Fits">Whether a cell can hold it, given the cell's temperature and moisture (0-1).</param>
/// <param name="Everywhere">
/// A zone over every cell that fits (all forests, all swamps, every coast),
/// with the amount varying smoothly across it; otherwise separate deposits.
/// </param>
/// <param name="Coverage">
/// For a zone kind, the share of fitting cells it actually covers: below 1 it
/// keeps only the richest stretches of its noise field, so it comes in
/// patches (hunting grounds) instead of filling every forest.
/// </param>
/// <param name="Produced">
/// Made by people (fields, farms, plantations, workshops, or from other
/// resources), not found: never placed on the map and not offered in the
/// resource view. Its rules stay for when
/// buildings produce it.
/// </param>
public sealed record ResourceType(
    string Name, ResourceCategory Category, ResourceRarity Rarity, ColorF Color,
    int SizeMin, int SizeMax, Func<HexCell, float, float, bool> Fits, bool Everywhere = false, bool Produced = false, float Coverage = 1f)
{
    /// <summary>
    /// Food and building materials come in fields that span several hexes;
    /// everything else is usually a single hex and only occasionally more.
    /// </summary>
    public bool Bulk => Category is ResourceCategory.Food or ResourceCategory.Building;
}

/// <summary>
/// Natural resources. A cell can hold any number of them, each with its own
/// amount (<see cref="HexCell.GetResource"/>): kinds overlap freely, so a
/// common one never displaces a rarer one, and the hexes of one deposit each
/// keep their own amount, never pooled. The generator places them
/// (HexMapGenerator.CreateResources); this class only knows the rules.
///
/// Nothing marks them on the map in the normal view. The resource view
/// (ViewModeBar) tints the zone of one chosen resource, stronger where there
/// is more of it; wood needs no tint of its own reading, since its amount
/// follows the trees already standing there.
/// </summary>
public static class HexResources
{
    private static bool Land(HexCell c) => !c.IsUnderwater;
    public static bool IsMountain(HexCell c) => c.TerrainTypeIndex is 3 or 4;
    private static bool Lowland(HexCell c) => Land(c) && !IsMountain(c);
    private static bool Grass(HexCell c) => Land(c) && c.TerrainTypeIndex == 1;
    private static bool Sand(HexCell c) => Land(c) && c.TerrainTypeIndex == 0;
    private static bool Swamp(HexCell c) => Land(c) && c.TerrainTypeIndex == 2;
    private static bool Forest(HexCell c) => Grass(c) && c.PlantLevel >= 2;
    private static bool Hill(HexCell c) => Lowland(c) && c.Elevation >= c.WaterLevel + 2;
    private static bool NearMountain(HexCell c) => Lowland(c) && Any(c, IsMountain);
    private static bool CoastalWater(HexCell c) => c.IsUnderwater && Any(c, Land);
    private static bool RiverSide(HexCell c) => Lowland(c) && (c.HasRiver || Any(c, n => n.HasRiver));

    private static bool Any(HexCell c, Func<HexCell, bool> test)
    {
        for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell n = c.GetNeighbor(d);
            if (n != null && test(n))
            {
                return true;
            }
        }
        return false;
    }

    private const float Cold = 0.3f, Warm = 0.6f, Wet = 0.42f, Dry = 0.42f;

    private static ColorF Srgb(float r, float g, float b) => new ColorF(r, g, b).SrgbToLinear();

    private const ResourceCategory F = ResourceCategory.Food, B = ResourceCategory.Building, U = ResourceCategory.Fuel,
        O = ResourceCategory.Ore, P = ResourceCategory.Precious, L = ResourceCategory.Luxury;
    private const ResourceRarity C = ResourceRarity.Common, N = ResourceRarity.Uncommon,
        R = ResourceRarity.Rare, V = ResourceRarity.VeryRare;

    // shortcut: names are Ukrainian literals for now; move them to a localization table if the UI gets more languages.
    public static readonly ResourceType[] Types =
    {
        new("Зерно", F, C, Srgb(0.95f, 0.82f, 0.25f), 3, 5, (c, t, m) => Grass(c) && c.PlantLevel <= 1 && !NearMountain(c) && t >= Cold, true, Produced: true),
        new("Риба", F, C, Srgb(0.55f, 0.85f, 1.00f), 2, 4, (c, t, m) => c.IsUnderwater, true, Coverage: FishCoverage),
        new("Худоба", F, C, Srgb(0.95f, 0.95f, 0.90f), 2, 4, (c, t, m) => Grass(c) && c.PlantLevel <= 1, true, Produced: true),
        new("Дичина", F, C, Srgb(0.60f, 0.38f, 0.20f), 2, 4, (c, t, m) => Forest(c), true, Coverage: GameCoverage),
        new("Сіль", F, N, Srgb(0.85f, 0.85f, 0.95f), 1, 2, (c, t, m) => Sand(c)),

        new("Деревина", B, C, Srgb(0.45f, 0.28f, 0.12f), 3, 6, (c, t, m) => Land(c) && c.PlantLevel >= 1, true),
        new("Камінь", B, C, Srgb(0.62f, 0.62f, 0.62f), 2, 4, (c, t, m) => IsMountain(c) || NearMountain(c) || Hill(c), true),
        new("Глина", B, C, Srgb(0.80f, 0.45f, 0.28f), 2, 3, (c, t, m) => Lowland(c) && c.HasRiver, true),
        new("Мармур", B, R, Srgb(0.97f, 0.97f, 0.97f), 1, 2, (c, t, m) => NearMountain(c)),

        new("Вугілля", U, N, Srgb(0.22f, 0.22f, 0.24f), 1, 3, (c, t, m) => (Grass(c) || Sand(c)) && (NearMountain(c) || Hill(c))),
        new("Торф", U, N, Srgb(0.42f, 0.30f, 0.18f), 1, 3, (c, t, m) => Swamp(c), true),
        new("Нафта", U, R, Srgb(0.30f, 0.10f, 0.35f), 1, 3, (c, t, m) => Sand(c) || Swamp(c) || CoastalWater(c)),
        new("Газ", U, R, Srgb(0.40f, 0.75f, 0.95f), 1, 3, (c, t, m) => Sand(c) || Swamp(c) || CoastalWater(c)),
        new("Уран", U, V, Srgb(0.55f, 1.00f, 0.20f), 1, 1, (c, t, m) => IsMountain(c) || Sand(c)),

        new("Залізо", O, N, Srgb(0.70f, 0.30f, 0.20f), 1, 3, (c, t, m) => IsMountain(c) || NearMountain(c)),
        new("Мідь", O, N, Srgb(0.90f, 0.52f, 0.20f), 1, 3, (c, t, m) => (Sand(c) && Hill(c)) || NearMountain(c)),
        new("Олово", O, R, Srgb(0.70f, 0.75f, 0.78f), 1, 2, (c, t, m) => IsMountain(c)),
        new("Боксити", O, R, Srgb(0.85f, 0.35f, 0.45f), 1, 2, (c, t, m) => t >= Warm && (Hill(c) || NearMountain(c))),
        new("Сірка", O, R, Srgb(0.95f, 0.95f, 0.20f), 1, 2, (c, t, m) => IsMountain(c)),
        new("Селітра", O, R, Srgb(0.92f, 0.88f, 0.75f), 1, 2, (c, t, m) => Sand(c)),

        new("Золото", P, R, Srgb(1.00f, 0.78f, 0.10f), 1, 2, (c, t, m) => IsMountain(c)),
        new("Срібло", P, R, Srgb(0.80f, 0.85f, 0.95f), 1, 2, (c, t, m) => IsMountain(c)),
        new("Самоцвіти", P, V, Srgb(0.90f, 0.15f, 0.70f), 1, 1, (c, t, m) => IsMountain(c)),
        new("Перли", P, R, Srgb(1.00f, 0.92f, 0.92f), 1, 2, (c, t, m) => CoastalWater(c) && t >= Warm),

        new("Коні", L, N, Srgb(0.75f, 0.50f, 0.25f), 2, 4, (c, t, m) => Grass(c) && c.PlantLevel == 0 && m < Dry),
        new("Бавовна", L, N, Srgb(0.98f, 0.98f, 1.00f), 2, 3, (c, t, m) => Grass(c) && t >= Warm && RiverSide(c)),
        new("Вино", L, N, Srgb(0.55f, 0.10f, 0.30f), 1, 3, (c, t, m) => Grass(c) && t >= Warm && (Hill(c) || NearMountain(c)), Produced: true),
        new("Хутро", L, N, Srgb(0.55f, 0.45f, 0.40f), 2, 3, (c, t, m) => Grass(c) && t < Cold && c.PlantLevel >= 1, Produced: true),
        new("Спеції", L, R, Srgb(0.90f, 0.30f, 0.10f), 1, 2, (c, t, m) => Forest(c) && t >= Warm && m >= Wet, Produced: true),
        new("Каучук", L, R, Srgb(0.20f, 0.45f, 0.20f), 1, 2, (c, t, m) => (Forest(c) || Swamp(c)) && t >= Warm && m >= Wet, Produced: true),
    };

    /// <summary>Deposits per 1000 land cells, by rarity.</summary>
    public static float DepositsPerThousandLand(ResourceRarity rarity) => rarity switch
    {
        ResourceRarity.Common => 3.5f,
        ResourceRarity.Uncommon => 2f,
        ResourceRarity.Rare => 1f,
        _ => 0.5f,
    };

    /// <summary>Amount range of one hex, by rarity: rarer deposits hold less.</summary>
    public static (int min, int max) AmountRange(ResourceRarity rarity) => rarity switch
    {
        ResourceRarity.Common => (300, 1000),
        ResourceRarity.Uncommon => (200, 700),
        ResourceRarity.Rare => (80, 300),
        _ => (30, 120),
    };

    /// <summary>Wood's amount follows the trees standing on the cell, not a noise field.</summary>
    /// <summary>Share of forest that is game country: patches, not every wood.</summary>
    public const float GameCoverage = 0.3f;

    /// <summary>Share of all water (sea and lakes) that holds fish: shoals in patches, so some lakes have none.</summary>
    public const float FishCoverage = 0.25f;

    // Indices into Types, for the kinds the generator treats specially.
    public static readonly int Wood = Array.FindIndex(Types, t => t.Name == "Деревина");
    public static readonly int Stone = Array.FindIndex(Types, t => t.Name == "Камінь");
    public static readonly int Horses = Array.FindIndex(Types, t => t.Name == "Коні");
    public static readonly int Cotton = Array.FindIndex(Types, t => t.Name == "Бавовна");

    /// <summary>Largest amount one hex of this kind gets: full strength in the resource view.</summary>
    public static int MaxAmount(int type) => AmountRange(Types[type].Rarity).max;
}
