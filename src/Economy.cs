using Raylib_cs;

namespace NovusOrdo;

/// <summary>One kind of building the player can put up on a hex of their territory.</summary>
/// <param name="Icon">File name in assets/icons, without extension.</param>
/// <param name="Needs">Resource (HexResources.Types index) the hex must hold, or -1.</param>
/// <param name="Days">Game days to build.</param>
/// <param name="Yields">Resources added to the stock per game day once built.</param>
/// <param name="Income">Money per game day once built.</param>
public sealed record BuildingType(
    string Name, string Category, string Icon, int Money, (int Type, int Amount)[] Cost, float Days,
    (int Type, int Amount)[] Yields, int Income = 0, int Needs = -1, bool NeedsGrass = false);

/// <summary>A building under construction.</summary>
public sealed class Construction
{
    public int Cell;
    public int Building;
    public float DaysDone;
}

/// <summary>A message for the player; it fades out after a few seconds of real time.</summary>
public sealed record Notice(string Text, Color Color, double Born);

/// <summary>
/// The player's economy in fly mode: a real-time game clock with pause and
/// five speeds, money, a stock of resources, buildings on territory hexes and
/// the construction queue. Plain state, no drawing; Hud shows it.
///
/// Costs, yields and starting amounts are placeholders carried over from the
/// UI mockup, not a balanced design. Nothing here is saved with the map.
/// </summary>
public sealed class Economy
{
    /// <summary>The faction the player controls: the blue one, as in the UI mockup.</summary>
    public const int Player = 1;

    private static readonly string[] FactionNames = { "Північна Ліга", "Південний Союз", "Західна Марка" };
    private static readonly string[] FactionGenitives = { "Північної Ліги", "Південного Союзу", "Західної Марки" };

    private static string FactionGenitive(int owner) =>
        owner >= 1 && owner <= FactionGenitives.Length ? FactionGenitives[owner - 1] : $"фракції {owner}";

    // Where a point lies seen from another, as the mockup's notices say it ("На сході ...").
    private static readonly string[] Directions = { "сході", "північному сході", "півночі", "північному заході", "заході", "південному заході", "півдні", "південному сході" };

    private static string DirectionTo(Vector3 from, Vector3 to)
    {
        float angle = MathF.Atan2(to.Z - from.Z, to.X - from.X); // +X east, +Z north
        return Directions[((int)MathF.Round(angle / (MathF.PI / 4)) + 8) % 8];
    }

    public static string FactionName(int owner) =>
        owner <= 0 ? "Нічия земля" : owner <= FactionNames.Length ? FactionNames[owner - 1] : $"Фракція {owner}";

    public static readonly string[] Categories = { "Видобуток", "Виробництво", "Інфраструктура" };

    /// <summary>Game hours per real second at speeds 1-5.</summary>
    public static readonly float[] HoursPerSecond = { 5f, 15f, 30f, 60f, 120f };

    public const double NoticeLife = 8.0, NoticeFade = 1.5;
    private const int MaxNotices = 4;
    private const float BaseIncome = 140f, Upkeep = 5f;
    private static readonly DateTime Start = new(1820, 3, 1, 6, 0, 0);

    public static int Res(string name) => Array.FindIndex(HexResources.Types, t => t.Name == name);

    public static readonly int Wood = Res("Деревина"), Stone = Res("Камінь"), Clay = Res("Глина"), Iron = Res("Залізо"),
        Fish = Res("Риба"), Game = Res("Дичина"), Grain = Res("Зерно"), Cattle = Res("Худоба"), Horses = Res("Коні");

    /// <summary>Resources listed in the top bar, in order.</summary>
    public static readonly int[] Shown = { Wood, Stone, Clay, Iron, Fish, Game, Grain, Cattle, Horses };

    public static readonly BuildingType[] Buildings =
    {
        new("Лісопилка", Categories[0], "circular-saw", 150, new[] { (Stone, 20) }, 4, new[] { (Wood, 12) }, Needs: Wood),
        new("Каменоломня", Categories[0], "stone-block", 180, new[] { (Wood, 30) }, 6, new[] { (Stone, 8) }, Needs: Stone),
        new("Глиняний кар'єр", Categories[0], "trowel", 120, new[] { (Wood, 20) }, 4, new[] { (Clay, 10) }, Needs: Clay),
        new("Рибальський причал", Categories[0], "wooden-pier", 140, new[] { (Wood, 30) }, 5, new[] { (Fish, 10) }, Needs: Fish),
        new("Мисливський табір", Categories[0], "tipi", 90, new[] { (Wood, 15) }, 2, new[] { (Game, 6) }, Needs: Game),
        new("Залізна шахта", Categories[0], "mine-wagon", 260, new[] { (Wood, 40), (Stone, 20) }, 8, new[] { (Iron, 5) }, Needs: Iron),
        new("Ферма", Categories[1], "windmill", 160, new[] { (Wood, 25) }, 4, new[] { (Grain, 12) }, NeedsGrass: true),
        new("Пасовище", Categories[1], "wooden-fence", 140, new[] { (Wood, 20) }, 4, new[] { (Cattle, 8) }, NeedsGrass: true),
        new("Кінний завод", Categories[1], "stable", 220, new[] { (Wood, 30), (Stone, 10) }, 6, new[] { (Horses, 4) }, Needs: Horses),
        new("Ринок", Categories[2], "shop", 300, new[] { (Wood, 30), (Stone, 40) }, 6, Array.Empty<(int, int)>(), Income: 60),
        new("Дорога", Categories[2], "stone-path", 40, new[] { (Stone, 10) }, 1, Array.Empty<(int, int)>(), Income: 5),
        new("Склад", Categories[2], "warehouse", 200, new[] { (Wood, 40) }, 4, Array.Empty<(int, int)>(), Income: 15),
    };
    public static readonly int Farm = Array.FindIndex(Buildings, b => b.Name == "Ферма");

    public double Money;
    public readonly float[] Stock = new float[HexResources.Types.Length];
    public double Hours;
    public bool Paused;
    public int Speed = 2;

    /// <summary>Finished buildings: cell index to Buildings index.</summary>
    public readonly Dictionary<int, int> Built = new();
    public readonly List<Construction> Queue = new();
    public readonly List<Notice> Notices = new();

    private HexGrid _grid;

    /// <summary>Real seconds played (clamped per frame, so map generation does not count); notices age by it.</summary>
    public double Now { get; private set; }

    public DateTime Date => Start.AddHours(Hours);

    /// <summary>Start over on a fresh map.</summary>
    public void Reset(HexGrid grid)
    {
        if (_grid != null)
        {
            foreach ((int index, int building) in Built)
            {
                if (building == Farm && index < _grid.CellCountXValue * _grid.CellCountZValue)
                {
                    HexCell old = _grid.GetCellByIndex(index);
                    old.HasFarmBuilding = false;
                    old.Chunk?.Refresh();
                }
            }
            foreach (Construction construction in Queue)
            {
                if (construction.Building == Farm && construction.Cell < _grid.CellCountXValue * _grid.CellCountZValue)
                {
                    HexCell cell = _grid.GetCellByIndex(construction.Cell);
                    cell.HasFarmBuilding = false;
                    cell.Chunk?.Refresh();
                }
            }
        }
        _grid = grid;
        Money = 1250;
        Array.Clear(Stock);
        Stock[Wood] = 120; Stock[Stone] = 60; Stock[Clay] = 30; Stock[Fish] = 40; Stock[Game] = 20; Stock[Grain] = 80; Stock[Cattle] = 25;
        Hours = 0;
        Paused = false;
        Speed = 2;
        Built.Clear();
        Queue.Clear();
        Notices.Clear();
        var capitals = new List<HexCell>();
        for (int i = 0; i < grid.CellCountXValue * grid.CellCountZValue; i++)
        {
            HexCell cell = grid.GetCellByIndex(i);
            if (cell.SpecialIndex == HexCell.CapitalSpecialIndex)
            {
                capitals.Add(cell);
            }
        }
        HexCell own = capitals.Find(c => c.Owner == Player);
        // shortcut: directions ignore the wrap seam, fine while capitals sit apart on one map face.
        foreach (HexCell rival in capitals)
        {
            if (own != null && rival != own)
            {
                string where = DirectionTo(own.Position, rival.Position);
                Notify($"На {where} виникла столиця {FactionGenitive(rival.Owner)}.", new Color(224, 112, 58, 255));
            }
        }
        if (own != null)
        {
            Notify($"Столицю {FactionGenitive(Player)} засновано.", new Color(79, 142, 247, 255));
        }
    }

    /// <summary>Resources per game day and money per game day from what is built.</summary>
    public (float[] perDay, float income) Rates()
    {
        var perDay = new float[Stock.Length];
        float income = BaseIncome;
        foreach (int b in Built.Values)
        {
            BuildingType type = Buildings[b];
            income += type.Income - Upkeep;
            foreach ((int t, int n) in type.Yields)
            {
                perDay[t] += n;
            }
        }
        return (perDay, income);
    }

    /// <summary>Advance the game clock by <paramref name="dt"/> real seconds and drop expired notices.</summary>
    public void Update(float dt)
    {
        // Clamped: the first frame after map generation can report tens of seconds.
        dt = Math.Min(dt, 0.1f);
        Now += dt;
        Notices.RemoveAll(n => Now - n.Born >= NoticeLife);
        if (Paused || _grid == null)
        {
            return;
        }
        float hours = HoursPerSecond[Speed - 1] * dt, days = hours / 24f;
        Hours += hours;
        (float[] perDay, float income) = Rates();
        for (int t = 0; t < Stock.Length; t++)
        {
            Stock[t] += perDay[t] * days;
        }
        Money += income * days;
        for (int i = Queue.Count - 1; i >= 0; i--)
        {
            Construction c = Queue[i];
            c.DaysDone += days;
            if (c.DaysDone >= Buildings[c.Building].Days)
            {
                Queue.RemoveAt(i);
                Built[c.Cell] = c.Building;
                Notify(Buildings[c.Building].Name + " збудовано.", new Color(159, 210, 142, 255));
            }
        }
    }

    /// <summary>Why <paramref name="building"/> cannot go on <paramref name="cell"/> now, or null if it can.</summary>
    public string CannotBuild(int building, HexCell cell)
    {
        BuildingType b = Buildings[building];
        if (cell == null)
        {
            return "Оберіть гекс на мапі";
        }
        if (cell.Owner != Player)
        {
            return "Гекс поза вашою територією";
        }
        if (Built.ContainsKey(cell.Index) || Queue.Exists(q => q.Cell == cell.Index) || cell.IsSpecial)
        {
            return "На гексі вже є будівля";
        }
        if (b.Needs >= 0 && cell.GetResource(b.Needs) == 0)
        {
            return "Потрібен ресурс на гексі: " + HexResources.Types[b.Needs].Name.ToLowerInvariant();
        }
        if (cell.IsUnderwater && b.Needs != Fish)
        {
            return "Не на воді"; // territory takes in water too; only a wharf goes there
        }
        // Grass with dense trees is the HUD's "Ліс" (Hud.Terrain), not a meadow.
        if (b.NeedsGrass && (cell.IsUnderwater || cell.TerrainTypeIndex != 1 || cell.PlantLevel >= 2))
        {
            return "Лише на луках";
        }
        if (building == Farm && (cell.HasRiver || cell.HasRoads))
        {
            return "Фермі потрібен гекс без річки та дороги";
        }
        if (building == Farm)
        {
            float low = float.MaxValue, high = float.MinValue;
            for (int x = -6; x <= 6; x += 2)
            {
                for (int z = -5; z <= 5; z += 2)
                {
                    Vector3 p = cell.Position + new Vector3(x, 0f, z);
                    HexCell under = _grid.GetCell(p);
                    float? ground = _grid.GroundHeight(p);
                    if (under == null || under.IsUnderwater || ground == null ||
                        LakeShapes.Sample(p.X, p.Z, out _, out _) < 1f)
                    {
                        return "Фермі потрібен сухий берег";
                    }
                    low = MathF.Min(low, ground.Value);
                    high = MathF.Max(high, ground.Value);
                }
            }
            if (high - low > 4f) return "Схил надто крутий для ферми";
        }
        if (Money < b.Money)
        {
            return $"Бракує {Math.Floor(b.Money - Money + 1):0} крон";
        }
        foreach ((int t, int n) in b.Cost)
        {
            if (Stock[t] < n)
            {
                return $"Бракує: {HexResources.Types[t].Name.ToLowerInvariant()} {Math.Ceiling(n - Stock[t]):0}";
            }
        }
        return null;
    }

    public bool Build(int building, HexCell cell)
    {
        if (CannotBuild(building, cell) != null)
        {
            return false;
        }
        BuildingType b = Buildings[building];
        Money -= b.Money;
        foreach ((int t, int n) in b.Cost)
        {
            Stock[t] -= n;
        }
        Queue.Add(new Construction { Cell = cell.Index, Building = building });
        if (building == Farm)
        {
            cell.HasFarmBuilding = true;
            cell.Chunk?.Refresh();
        }
        Notify(b.Name + ": будівництво почато.", new Color(240, 207, 122, 255));
        return true;
    }

    /// <summary>Cancel a construction and refund its full cost.</summary>
    public void Cancel(int index)
    {
        Construction c = Queue[index];
        BuildingType b = Buildings[c.Building];
        Money += b.Money;
        foreach ((int t, int n) in b.Cost)
        {
            Stock[t] += n;
        }
        Queue.RemoveAt(index);
        if (c.Building == Farm)
        {
            HexCell cell = _grid.GetCellByIndex(c.Cell);
            cell.HasFarmBuilding = false;
            cell.Chunk?.Refresh();
        }
        Notify(b.Name + ": скасовано, витрати повернуто.", new Color(182, 168, 138, 255));
    }


    public void Notify(string text, Color color)
    {
        Notices.Insert(0, new Notice(text, color, Now));
        if (Notices.Count > MaxNotices)
        {
            Notices.RemoveAt(Notices.Count - 1);
        }
    }

    /// <summary>"1 день", "3 дні", "5 днів".</summary>
    public static string DaysText(float days)
    {
        int d = (int)MathF.Ceiling(days);
        int m = d % 10, h = d % 100;
        return d + (m == 1 && h != 11 ? " день" : m is >= 2 and <= 4 && (h < 12 || h > 14) ? " дні" : " днів");
    }

    private static readonly string[] Months =
        { "січня", "лютого", "березня", "квітня", "травня", "червня", "липня", "серпня", "вересня", "жовтня", "листопада", "грудня" };

    public string DateText => $"{Date.Day} {Months[Date.Month - 1]} {Date.Year}";
}
