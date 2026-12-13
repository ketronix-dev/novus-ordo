using System.Numerics;
using NovusOrdo;
using Raylib_cs;

Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
Raylib.InitWindow(1280, 720, "Farm check");
try
{
    foreach (bool wrap in new[] { false, true })
    {
        var grid = new HexGrid();
        new HexMapGenerator { Grid = grid, Seed = 1234, UseFixedSeed = true }.GenerateMap(40, 30, wrap);
        HexGridChunk.SetEditMode(true);
        var economy = new Economy();
        economy.Reset(grid);
        if (wrap)
        {
            // Make dry ground on both sides of the seam.
            for (int z = 12; z <= 18; z++)
            foreach (int x in new[] { 37, 38, 39, 0, 1, 2 })
            {
                HexCell c = grid.GetCellByOffset(x, z);
                c.RemoveRiver();
                c.SpecialIndex = 0;
                c.TerrainTypeIndex = 1;
                c.PlantLevel = 0;
                c.Elevation = 4;
            }
        }
        grid.Update(0);
        HexCell chosen = null;
        float steepest = 0f;
        foreach (HexGridChunk chunk in grid.Chunks)
        foreach (HexCell cell in chunk.Cells)
        {
            int column = cell.Index % grid.CellCountXValue;
            if (wrap && column != 0 && column != grid.CellCountXValue - 1) continue;
            if (cell.IsUnderwater || cell.HasRiver || cell.HasRoads || cell.IsSpecial ||
                cell.TerrainTypeIndex != 1 || cell.PlantLevel >= 2) continue;
            cell.Owner = Economy.Player;
            if (economy.CannotBuild(Economy.Farm, cell) != null) continue;
            float low = float.MaxValue, high = float.MinValue;
            for (int x = -4; x <= 4; x += 2)
            for (int z = -4; z <= 4; z += 2)
            {
                float y = grid.GroundHeight(cell.Position + new Vector3(x, 0, z)) ?? cell.Position.Y;
                low = MathF.Min(low, y);
                high = MathF.Max(high, y);
            }
            if (high - low > steepest) (chosen, steepest) = (cell, high - low);
        }
        if (chosen == null || !economy.Build(Economy.Farm, chosen))
            throw new Exception("No valid farm site");
        if (!chosen.HasFarmBuilding || economy.Built.Count != 0)
            throw new Exception("Construction site did not reserve its cell");
        economy.Cancel(0);
        if (chosen.HasFarmBuilding || economy.Queue.Count != 0)
            throw new Exception("Cancelled farm left its site occupied");
        if (!economy.Build(Economy.Farm, chosen)) throw new Exception("Cannot rebuild after cancellation");
        grid.Update(0);
        using var constructionModels = new FarmModels();
        constructionModels.Update(grid, economy);
        int constructionVersion = constructionModels.Version;
        economy.Speed = 5;
        economy.Update(0.1f);
        economy.Paused = true;
        float paused = economy.Queue[0].DaysDone;
        economy.Update(0.1f);
        if (economy.Queue[0].DaysDone != paused) throw new Exception("Paused construction advanced");
        economy.Paused = false;
        var camera = new HexMapCamera(grid) { StickMaxZoom = 32f };
        camera.SetZoom(1);
        camera.CenterOn(chosen.Position - new Vector3(0f, 0f, chosen.Position.Y / MathF.Tan(38f * MathF.PI / 180f)));
        using (var renderer = new Renderer())
        {
            for (int stage = 0; stage < 4; stage++)
            {
                if (stage != 0) { economy.Update(0.1f); economy.Update(0.1f); }
                constructionModels.Update(grid, economy);
                if (constructionModels.Version != constructionVersion)
                    throw new Exception("Progress rebuilt farm geometry");
                Raylib.BeginDrawing();
                renderer.Render(grid, camera, 0, economy);
                if (args.Length != 0 && !wrap)
                {
                    Image image = Raylib.LoadImageFromScreen();
                    string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(args[0]) ?? "",
                        $"farm-construction-{stage}.png");
                    Raylib.ExportImage(image, path);
                    Raylib.UnloadImage(image);
                }
                Raylib.EndDrawing();
            }
        }
        economy.Update(0.1f);
        constructionModels.Update(grid, economy);
        if (constructionModels.Version == constructionVersion)
            throw new Exception("Completed farm did not invalidate shadows");
        if (!chosen.HasFarmBuilding || !economy.Built.ContainsKey(chosen.Index))
            throw new Exception("Farm did not finish");
        grid.Update(0);
        using (var renderer = new Renderer())
        {
            Raylib.BeginDrawing();
            renderer.Render(grid, camera, 0, economy);
            if (args.Length != 0 && !wrap)
            {
                Image image = Raylib.LoadImageFromScreen();
                Raylib.ExportImage(image, args[0]);
                Raylib.UnloadImage(image);
            }
            Raylib.EndDrawing();
        }
        using (var models = new FarmModels())
        {
            models.Update(grid, economy);
            int version = models.Version;
            models.Update(grid, economy);
            if (models.Version != version) throw new Exception("Unchanged farm rebuilt");
            chosen.Elevation++;
            grid.Update(0);
            models.Update(grid, economy);
            if (models.Version == version) throw new Exception("Farm did not follow edited terrain");
        }
        economy.Reset(grid);
        if (chosen.HasFarmBuilding || economy.Built.Count != 0)
            throw new Exception("Reset left a farm behind");
        Console.WriteLine($"FARM OK wrap={wrap} cell={chosen.Index % 40},{chosen.Index / 40} slope={steepest:F2}");
    }
}
finally
{
    Raylib.CloseWindow();
}
