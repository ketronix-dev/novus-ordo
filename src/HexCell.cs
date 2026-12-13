
namespace NovusOrdo;

/// <summary>
/// A single hex cell. Holds its axial coordinates and paint color, plus a flat
/// 3D label showing its coordinates. Positioned by <see cref="HexGrid"/>.
/// </summary>
public class HexCell
{
    public HexCoordinates Coordinates;
    
    private int _distance = int.MaxValue;

    public int Distance
    {
        get => _distance;
        set => _distance = value;
    }

    public HexCell PathFrom { get; set; }
    public int SearchHeuristic { get; set; }
    public int SearchPriority => Distance + SearchHeuristic;
    public int SearchPhase { get; set; }
    public HexCell NextWithSamePriority { get; set; }

    public HexUnit Unit { get; set; }

    /// <summary>Flat index into the map's cell list; also this cell's pixel in the shader data texture.</summary>
    public int Index { get; set; }

    /// <summary>Which chunk column owns this cell; columns are what teleport when the map wraps.</summary>
    public int ColumnIndex { get; set; }

    /// <summary>
    /// Raised one step above its biome's plateau. Set by the generator, which is
    /// the only thing that knows a biome's base height.
    /// </summary>
    public bool IsHill { get; set; }

    /// <summary>Per-cell shader data (terrain type + visibility) texture manager.</summary>
    public HexCellShaderData ShaderData { get; set; }

    private int _visibility;
    private bool _explored;

    /// <summary>
    /// Cells at the map edge are never explorable, so the map fades out instead of
    /// ending abruptly. They also block vision.
    /// </summary>
    public bool Explorable { get; set; }

    public bool IsVisible => _visibility > 0 && Explorable;

    /// <summary>Has any unit ever seen this cell? Once explored, it stays explored.</summary>
    public bool IsExplored
    {
        get => _explored && Explorable;
        private set => _explored = value;
    }

    /// <summary>Height that matters for line of sight: land height, or the water surface.</summary>
    public int ViewElevation => _elevation >= _waterLevel ? _elevation : _waterLevel;

    /// <summary>Drop all vision of this cell; callers then re-apply unit vision.</summary>
    public void ResetVisibility()
    {
        if (_visibility > 0)
        {
            _visibility = 0;
            ShaderData?.RefreshVisibility(this);
        }
    }

    /// <summary>An entity gained sight of this cell; first viewer flips it visible.</summary>
    public void IncreaseVisibility()
    {
        _visibility += 1;
        if (_visibility == 1)
        {
            IsExplored = true;
            ShaderData?.RefreshVisibility(this);
        }
    }

    /// <summary>An entity lost sight of this cell; last viewer flips it hidden.</summary>
    public void DecreaseVisibility()
    {
        _visibility -= 1;
        if (_visibility == 0)
        {
            ShaderData?.RefreshVisibility(this);
        }
    }

    /// <summary>The chunk this cell belongs to; refreshes route through it.</summary>
    public HexGridChunk Chunk;
    /// <summary>Runtime building occupies this cell; not part of the saved map.</summary>
    public bool HasFarmBuilding { get; internal set; }

    private readonly HexCell[] _neighbors = new HexCell[6];

    // Start at a value that will never be used so the first real assignment
    // always triggers a refresh.
    private int _elevation = int.MinValue;
    private int _terrainTypeIndex;
    private int _waterLevel;

    private bool _hasIncomingRiver, _hasOutgoingRiver;
    private HexDirection _incomingRiver, _outgoingRiver;

    private readonly bool[] _roads = new bool[6];

    private int _urbanLevel, _farmLevel, _plantLevel;
    private int _specialIndex;
    private bool _walled;
    private int _owner;
    // Amount per HexResources.Types index; null while the cell holds none.
    private ushort[] _resources;

    /// <summary>Path/selection highlight, drawn flat over the cell; null when off.</summary>
    public ColorF? Highlight { get; private set; }

    /// <summary>Text drawn flat on the cell (coordinates, path turns); null when none.</summary>
    public string Label { get; private set; }

    public bool LabelVisible { get; private set; } = true;

    /// <summary>Local position inside the map (before any wrap-column offset).</summary>
    public Vector3 Position;

    public void DisableHighlight() => Highlight = null;

    public void EnableHighlight(ColorF color) => Highlight = color;

    /// <summary>Special feature that marks a faction's capital: its house.</summary>
    public const int CapitalSpecialIndex = 4;

    /// <summary>
    /// Which large special feature this cell has, if any: 1 castle, 2
    /// ziggurat, 3 megaflora, <see cref="CapitalSpecialIndex"/> capital house.
    /// </summary>
    public int SpecialIndex
    {
        get => _specialIndex;
        set
        {
            if (_specialIndex != value && !HasRiver)
            {
                _specialIndex = value;
                RemoveRoads();
                RefreshSelfOnly();
            }
        }
    }

    public bool IsSpecial => _specialIndex > 0;

    /// <summary>Faction owning the cell, 0 for no one; see <see cref="HexTerritory"/>.</summary>
    public int Owner
    {
        get => _owner;
        set
        {
            if (_owner == value)
            {
                return;
            }
            _owner = value;
            // The border lines change two cells out: a neighbouring river
            // cell's banks follow this owner, and so do the lines it shares
            // with its own neighbours. The terrain does not change.
            Chunk?.RefreshDecals();
            foreach (HexCell neighbor in _neighbors)
            {
                if (neighbor == null)
                {
                    continue;
                }
                neighbor.Chunk?.RefreshDecals();
                foreach (HexCell next in neighbor._neighbors)
                {
                    next?.Chunk?.RefreshDecals();
                }
            }
        }
    }

    /// <summary>How much of resource <paramref name="type"/> (a <see cref="HexResources.Types"/> index) this hex holds.</summary>
    public int GetResource(int type) => _resources?[type] ?? 0;

    /// <summary>Set this hex's own amount of one resource; the rest of its deposit is not touched.</summary>
    public void SetResource(int type, int amount)
    {
        if (amount == GetResource(type))
        {
            return;
        }
        _resources ??= new ushort[HexResources.Types.Length];
        _resources[type] = (ushort)Math.Clamp(amount, 0, ushort.MaxValue);
        ShaderData?.RefreshResource(this);
    }

    public void ClearResources()
    {
        if (_resources != null)
        {
            Array.Clear(_resources);
            ShaderData?.RefreshResource(this);
        }
    }

    public bool Walled
    {
        get => _walled;
        set
        {
            if (_walled != value)
            {
                _walled = value;
                Refresh();
            }
        }
    }

    public int UrbanLevel
    {
        get => _urbanLevel;
        set
        {
            if (_urbanLevel != value)
            {
                _urbanLevel = value;
                RefreshSelfOnly();
            }
        }
    }

    public int FarmLevel
    {
        get => _farmLevel;
        set
        {
            if (_farmLevel != value)
            {
                _farmLevel = value;
                RefreshSelfOnly();
            }
        }
    }

    public int PlantLevel
    {
        get => _plantLevel;
        set
        {
            if (_plantLevel != value)
            {
                _plantLevel = value;
                RefreshSelfOnly();
            }
        }
    }

    public bool HasIncomingRiver => _hasIncomingRiver;
    public bool HasOutgoingRiver => _hasOutgoingRiver;
    public HexDirection IncomingRiver => _incomingRiver;
    public HexDirection OutgoingRiver => _outgoingRiver;
    public bool HasRiver => _hasIncomingRiver || _hasOutgoingRiver;
    public bool HasRiverBeginOrEnd => _hasIncomingRiver != _hasOutgoingRiver;

    public bool HasRiverThroughEdge(HexDirection direction)
    {
        return (_hasIncomingRiver && _incomingRiver == direction) ||
               (_hasOutgoingRiver && _outgoingRiver == direction);
    }

    public bool IsMountainSpring => HasRiverBeginOrEnd && !IsUnderwater && HexMetrics.IsMountainTerrain(_terrainTypeIndex);

    public float RiverBankY => IsMountainSpring ? Position.Y : RiverSurfaceY + 0.38f;
    public float StreamBedY => RiverSurfaceY - (IsMountainSpring ? 0.22f : HexMetrics.StreamDepth);

    public float RiverSurfaceY
    {
        get
        {
            // A narrow spring follows the rock face instead of cutting a full-depth trench.
            float y = Position.Y + (IsMountainSpring ? -0.06f : HexMetrics.RiverElevationOffset * HexMetrics.ElevationStep);
            if (_hasOutgoingRiver)
            {
                HexCell neighbor = GetNeighbor(_outgoingRiver);
                if (neighbor != null && neighbor.IsUnderwater && _elevation <= neighbor.WaterLevel)
                {
                    return Mathf.Min(y, neighbor.WaterSurfaceY);
                }
            }
            if (_hasIncomingRiver)
            {
                HexCell neighbor = GetNeighbor(_incomingRiver);
                if (neighbor != null && neighbor.IsUnderwater && _elevation <= neighbor.WaterLevel)
                {
                    return Mathf.Min(y, neighbor.WaterSurfaceY);
                }
            }
            return y;
        }
    }

    public int WaterLevel
    {
        get => _waterLevel;
        set
        {
            if (_waterLevel == value)
            {
                return;
            }
            int originalViewElevation = ViewElevation;
            _waterLevel = value;
            if (ViewElevation != originalViewElevation)
            {
                ShaderData?.ViewElevationChanged();
            }
            // Submerging or draining a cell changes whether its height is
            // jittered, so the position has to be recomputed here too and not
            // only when the elevation moves.
            RefreshPosition();
            ValidateRivers();
            Refresh();
        }
    }

    public bool IsUnderwater => _waterLevel > _elevation;

    // Older maps can have dry mud. Only a flooded mud bed is swamp water.
    public bool IsSwamp => IsUnderwater && TerrainTypeIndex == 2;

    /// <summary>Water of an inland lake, not the sea or a swamp. Set by <see cref="LakeShapes.Build"/>.</summary>
    public bool IsLake { get; internal set; }

    private float _swampLift;

    internal float BaseWaterSurfaceY =>
        (_waterLevel + HexMetrics.WaterElevationOffset) * HexMetrics.ElevationStep;

    public float WaterSurfaceY => BaseWaterSurfaceY + _swampLift;

    internal void SetSwampLift(float lift)
    {
        if (_swampLift != lift)
        {
            _swampLift = lift;
            RefreshPosition();
            Refresh();
        }
    }

    public HexDirection RiverBeginOrEndDirection =>
        _hasIncomingRiver ? _incomingRiver : _outgoingRiver;

    public bool HasRoadThroughEdge(HexDirection direction) => _roads[(int)direction];

    public bool HasRoads
    {
        get
        {
            for (int i = 0; i < _roads.Length; i++)
            {
                if (_roads[i])
                {
                    return true;
                }
            }
            return false;
        }
    }

    public int GetElevationDifference(HexDirection direction)
    {
        int difference = _elevation - GetNeighbor(direction).Elevation;
        return difference >= 0 ? difference : -difference;
    }

    public void AddRoad(HexDirection direction)
    {
        if (!_roads[(int)direction] &&
            !HasRiverThroughEdge(direction) &&
            !IsSpecial && !GetNeighbor(direction).IsSpecial &&
            GetElevationDifference(direction) <= 1)
        {
            SetRoad((int)direction, true);
        }
    }

    public void RemoveRoads()
    {
        for (int i = 0; i < _roads.Length; i++)
        {
            if (_roads[i])
            {
                SetRoad(i, false);
            }
        }
    }

    private void SetRoad(int index, bool state)
    {
        _roads[index] = state;
        HexCell neighbor = _neighbors[index];
        neighbor._roads[(int)((HexDirection)index).Opposite()] = state;
        if (HasRiverThroughEdge((HexDirection)index))
        {
            neighbor.Refresh();
            Refresh();
        }
        else
        {
            neighbor.RefreshSelfOnly();
            RefreshSelfOnly();
        }
    }

    public int TerrainTypeIndex
    {
        get => _terrainTypeIndex;
        set
        {
            if (_terrainTypeIndex != value)
            {
                bool wasMountain = HexMetrics.IsMountainTerrain(_terrainTypeIndex);
                bool wasSwamp = IsSwamp;
                _terrainTypeIndex = value;
                // The colour lives in the shader data texture: one pixel re-uploads.
                ShaderData?.RefreshTerrain(this);
                // Peaks and swamp basins also change the mesh.
                if (wasSwamp != IsSwamp || wasMountain != HexMetrics.IsMountainTerrain(value))
                {
                    RefreshPosition();
                    Refresh(wasMountain);
                }
            }
        }
    }

    /// <summary>Discrete elevation level; setting it raises the whole cell node.</summary>
    public int Elevation
    {
        get => _elevation;
        set
        {
            if (_elevation == value)
            {
                return;
            }
            int originalViewElevation = ViewElevation;
            _elevation = value;
            if (ViewElevation != originalViewElevation)
            {
                ShaderData?.ViewElevationChanged();
            }
            RefreshPosition();

            ValidateRivers();

            // Roads can't span too-steep connections.
            for (int i = 0; i < _roads.Length; i++)
            {
                if (_roads[i] && GetElevationDifference((HexDirection)i) > 1)
                {
                    SetRoad(i, false);
                }
            }

            Refresh();
        }
    }

    /// <summary>
    /// Recompute the cell's vertical position from its elevation, jittered by
    /// noise so terraces don't read as machined steps.
    ///
    /// Dry land only. The jitter swings +-1.5 units, which is wider than the
    /// water is deep, so a perturbed seabed makes the water thickness lurch from
    /// cell to cell. And because the offset is per cell, the whole hex moves as
    /// one slab: the water's depth tint then paints each cell a flat, visibly
    /// hex-shaped patch of its own colour. A seabed is silt anyway, and the only
    /// thing that ever sees it is the water shading above it.
    /// </summary>
    private void RefreshPosition()
    {
        Vector3 p = Position;
        if (!IsSwamp)
        {
            _swampLift = 0f;
        }
        p.Y = _elevation * HexMetrics.ElevationStep + _swampLift;
        if (!IsUnderwater)
        {
            p.Y += (HexMetrics.SampleNoise(p).Y * 2f - 1f) * HexMetrics.ElevationPerturbStrength;
        }
        Position = p;
    }

    /// <summary>A river may flow to a lower/equal neighbor, or out onto a lake surface.</summary>
    private bool IsValidRiverDestination(HexCell neighbor)
    {
        return neighbor != null &&
               (_elevation >= neighbor.Elevation || _waterLevel == neighbor.Elevation);
    }

    private void ValidateRivers()
    {
        if (_hasOutgoingRiver && !IsValidRiverDestination(GetNeighbor(_outgoingRiver)))
        {
            RemoveOutgoingRiver();
        }
        if (_hasIncomingRiver && !GetNeighbor(_incomingRiver).IsValidRiverDestination(this))
        {
            RemoveIncomingRiver();
        }
    }

    public void RemoveRiver()
    {
        RemoveOutgoingRiver();
        RemoveIncomingRiver();
    }

    public void RemoveOutgoingRiver()
    {
        if (!_hasOutgoingRiver)
        {
            return;
        }
        _hasOutgoingRiver = false;
        Refresh();

        HexCell neighbor = GetNeighbor(_outgoingRiver);
        neighbor._hasIncomingRiver = false;
        neighbor.Refresh();
    }

    public void RemoveIncomingRiver()
    {
        if (!_hasIncomingRiver)
        {
            return;
        }
        _hasIncomingRiver = false;
        Refresh();

        HexCell neighbor = GetNeighbor(_incomingRiver);
        neighbor._hasOutgoingRiver = false;
        neighbor.Refresh();
    }

    public void SetOutgoingRiver(HexDirection direction)
    {
        if (_hasOutgoingRiver && _outgoingRiver == direction)
        {
            return;
        }

        HexCell neighbor = GetNeighbor(direction);
        if (!IsValidRiverDestination(neighbor))
        {
            return;
        }

        RemoveOutgoingRiver();
        if (_hasIncomingRiver && _incomingRiver == direction)
        {
            RemoveIncomingRiver();
        }

        _hasOutgoingRiver = true;
        _outgoingRiver = direction;
        _specialIndex = 0;

        neighbor.RemoveIncomingRiver();
        neighbor._hasIncomingRiver = true;
        neighbor._incomingRiver = direction.Opposite();
        neighbor._specialIndex = 0;

        // A river washes away any road along its channel; SetRoad refreshes both.
        SetRoad((int)direction, false);
    }

    public HexEdgeType GetEdgeType(HexDirection direction)
    {
        return HexMetrics.GetEdgeType(_elevation, _neighbors[(int)direction].Elevation);
    }

    public HexEdgeType GetEdgeType(HexCell otherCell)
    {
        return HexMetrics.GetEdgeType(_elevation, otherCell._elevation);
    }

    public HexCell GetNeighbor(HexDirection direction)
    {
        return _neighbors[(int)direction];
    }

    public void SetNeighbor(HexDirection direction, HexCell cell)
    {
        _neighbors[(int)direction] = cell;
        cell._neighbors[(int)direction.Opposite()] = this;
    }

    private void Refresh(bool wasMountain = false)
    {
        if (Chunk == null)
        {
            return;
        }
        // Moving a summit affects the next ring's slopes (owned up to two
        // cells away). Adding or removing one also changes adjacent summits.
        int radius = HasRiver ? HexMetrics.RiverTaperCells : 1;
        RefreshChunks(wasMountain || HexMetrics.IsMountainTerrain(_terrainTypeIndex) ? 3 : radius);
        if (Unit != null)
        {
            Unit.ValidateLocation();
        }
    }

    internal void RefreshChunks(int radius)
    {
        Chunk?.Refresh();
        if (radius == 0) return;
        foreach (HexCell neighbor in _neighbors) neighbor?.RefreshChunks(radius - 1);
    }

    private void RefreshSelfOnly()
    {
        Chunk?.Refresh();
        if (Unit != null)
        {
            Unit.ValidateLocation();
        }
    }

    public void SetLabelVisible(bool visible) => LabelVisible = visible;

    // --- Serialization (compact binary) -------------------------------------

    public void Save(System.IO.BinaryWriter writer)
    {
        writer.Write((byte)_terrainTypeIndex);
        // Offset by 127 so generated maps can store negative (sunken) elevations.
        writer.Write((byte)(_elevation + 127));
        writer.Write((byte)_waterLevel);
        writer.Write((byte)_urbanLevel);
        writer.Write((byte)_farmLevel);
        writer.Write((byte)_plantLevel);
        writer.Write((byte)_specialIndex);
        writer.Write((byte)((_walled ? 1 : 0) | (IsHill ? 2 : 0))); // format 9: bit 1 is IsHill

        // River: high bit flags existence, low 3 bits store the direction.
        writer.Write(_hasIncomingRiver ? (byte)(_incomingRiver + 128) : (byte)0);
        writer.Write(_hasOutgoingRiver ? (byte)(_outgoingRiver + 128) : (byte)0);

        // Roads: one bit per direction.
        int roadFlags = 0;
        for (int i = 0; i < _roads.Length; i++)
        {
            if (_roads[i])
            {
                roadFlags |= 1 << i;
            }
        }
        writer.Write((byte)roadFlags);

        writer.Write(IsExplored);
        writer.Write((byte)_owner);
        int count = 0;
        for (int t = 0; t < HexResources.Types.Length; t++)
        {
            count += GetResource(t) > 0 ? 1 : 0;
        }
        writer.Write((byte)count);
        for (int t = 0; t < HexResources.Types.Length; t++)
        {
            if (GetResource(t) > 0)
            {
                writer.Write((byte)t);
                writer.Write((ushort)GetResource(t));
            }
        }
    }

    public void Load(System.IO.BinaryReader reader, int header)
    {
        _terrainTypeIndex = reader.ReadByte();
        ShaderData?.RefreshTerrain(this);
        _elevation = reader.ReadByte();
        if (header >= 4)
        {
            _elevation -= 127;
        }
        _waterLevel = reader.ReadByte();
        // After the water level, not before: the height jitter is skipped for
        // submerged cells, so RefreshPosition needs both numbers to be current.
        RefreshPosition();
        _urbanLevel = reader.ReadByte();
        _farmLevel = reader.ReadByte();
        _plantLevel = reader.ReadByte();
        _specialIndex = reader.ReadByte();
        byte flags = reader.ReadByte(); // before format 9 only 0 or 1: walled
        _walled = (flags & 1) != 0;
        IsHill = header >= 9 && (flags & 2) != 0;

        byte riverData = reader.ReadByte();
        _hasIncomingRiver = riverData >= 128;
        _incomingRiver = (HexDirection)(riverData & 127);

        riverData = reader.ReadByte();
        _hasOutgoingRiver = riverData >= 128;
        _outgoingRiver = (HexDirection)(riverData & 127);

        int roadFlags = reader.ReadByte();
        for (int i = 0; i < _roads.Length; i++)
        {
            _roads[i] = (roadFlags & (1 << i)) != 0;
        }

        // Exploration was added in map format 3; older maps start unexplored.
        IsExplored = header >= 3 && reader.ReadBoolean();
        ShaderData?.RefreshVisibility(this);
        // Territory was added in map format 6.
        _owner = header >= 6 ? reader.ReadByte() : 0;
        if (_owner > HexTerritory.MaxFactions)
        {
            _owner = 0;
        }
        // Format 7 stored one resource per cell, 8 any number of them.
        ClearResources();
        int stored = header >= 8 ? reader.ReadByte() : header == 7 ? 1 : 0;
        for (int i = 0; i < stored; i++)
        {
            int type = reader.ReadByte();
            int amount = reader.ReadUInt16();
            if (header == 7)
            {
                type--; // 0 meant none
            }
            if (type >= 0 && type < HexResources.Types.Length)
            {
                SetResource(type, amount);
            }
        }
    }

    public void SetLabel(string text) => Label = string.IsNullOrEmpty(text) ? null : text;
}
