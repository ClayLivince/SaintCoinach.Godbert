using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    void CheckTerrainTimes(string database)
    {
        var projection = System.Numerics.Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 500);
        var residentLocations = new[] { 31, -1, 5, 3, 30, 4, 1, 2 }
            .Select(distance => new ScenePoint("base", "NPC", 1, "", new(0, 0, -distance)))
            .Append(new ScenePoint("side", "NPC", 2, "", new(4, 0, -1)))
            .ToArray();
        var eye = System.Numerics.Vector3.Zero;
        var visible = ModelViewport.VisibleResidents(residentLocations, eye, projection);
        Require(
            visible.Select(point => -point.Position.Z).SequenceEqual(new float[] { 1, 2, 3, 4 }),
            "Resident visibility and budget"
        );
        Require(
            ModelViewport.VisibleResidents(residentLocations.Take(5), eye, projection).Length == 3,
            "Resident range"
        );
        var reverse = System.Numerics.Matrix4x4.CreateRotationY(MathF.PI) * projection;
        Require(
            ModelViewport.VisibleResidents(residentLocations, eye, reverse).Single() == residentLocations[1],
            "Resident turn"
        );
        using var local = new Session(root, "", Language.ChineseSimplified);
        int id = int.Parse(Environment.GetCommandLineArgs().Last());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var area = new SaintCoinach.Graphics.Territory(local.Tables.TerritoryType[id]);
        Log(
            $"Zone {id} {area.BasePath} {watch.ElapsedMilliseconds} ms  festivals {string.Join(",", area.LgbFiles.SelectMany(l => l.Groups).Select(g => g.Header.FestivalId).Distinct())}"
        );
        watch.Restart();
        var terrain = Scene.FromTerritory(area, token, database == "--terrain-hd");
        Log($"Interactive door groups {terrain.Doors.Count}");
        foreach (var door in terrain.Doors)
        {
            door.Update(null, 0);
            float initial = door.Fraction;
            door.Update(door.Origin, 0);
            door.Update(door.Origin, 60);
            Require(door.Fraction == 1, "Door did not open");
            door.Update(door.Origin + System.Numerics.Vector3.One * 1000, 120);
            Require(door.Fraction == initial, "Door did not restore");
        }
        Log(
            $"SVB {area.Instances.VisibilityCount} LCB {area.Instances.ClipCount} shadowed meshes {terrain.Parts.Count(part => part.SkyVisibility < 1)} diagnostics {string.Join(" ", area.Instances.Diagnostics)}"
        );
        Log(
            $"Fog {terrain.Parts.Count(part => part.Surface?.Shader == "verticalfog.shpk")} native {terrain.Parts.Count(part => part.Surface?.VerticalFog != null)}"
        );
        Log($"Overview {watch.ElapsedMilliseconds} ms {terrain.Summary}");
        Log(
            $"Full {terrain.FullGeometry} NPC layers {terrain.ResidentLayers.Count()} locations {terrain.ResidentLayers.Sum(g => g.Count())}"
        );
        if (database == "--terrain-hd")
        {
            foreach (var g in terrain.ResidentLayers.OrderByDescending(g => g.Count()).Take(3))
                Log($"ENPC {g.Key} {g.Count()} {g.First().Id} {g.First().World.Translation}");
            var crystal = terrain.Parts.Where(m => m.ModelPath?.Contains("/aet/") == true).ToArray();
            Log($"Crystal {crystal.Length} meshes {crystal.Sum(m => m.Indices.Length / 3)} triangles");
            if (terrain.ResidentLayers.Any())
            {
                var sample = terrain.SelectFestival(default(Festival), false, token);
                var builder = new CharacterBuilder(local.GameData);
                sample.AddResidents(
                    terrain.ResidentLayers.OrderByDescending(g => g.Count()).First().Take(6),
                    builder,
                    token
                );
                Log($"ENPC loaded {sample.ResidentsLoaded} skipped {sample.ResidentsSkipped}");
            }
        }
        foreach (var profile in terrain.WeatherData?.Weather.Take(3) ?? [])
        {
            var sky = terrain.SampleWeather(profile, 43200);
            Log(
                $"Ambient {terrain.Ambient?.Tracks.Length} SH {sky.Harmonics.M14}/{sky.Harmonics.M24}/{sky.Harmonics.M34}"
            );
            Log(
                $"Weather {profile.Id} program {sky.BandProgram?.Pass.Pixel}/{sky.SheetProgram?.Pass.Pixel} clouds {sky.CloudDiffuse} / {sky.CloudAmbient}"
            );
            foreach (var tex in new[] { sky.CloudSheet, sky.CloudBand }.OfType<Pixels>())
                Log(
                    $"Cloud {tex.Info} BGRA "
                        + string.Join(
                            " ",
                            Enumerable
                                .Range(0, 4)
                                .Select(i =>
                                {
                                    var channel = tex.Bgra.Where((_, j) => j % 4 == i).ToArray();
                                    return $"{channel.Min()}-{channel.Max()} avg {channel.Average(v => (int)v):F1}";
                                })
                        )
                );
            Log(
                $"Sky {profile.SkyPath()} {sky.Sky?.Width}x{sky.Sky?.Height} depth {sky.Depth} fog {sky.Fog} air {sky.Air} wind {sky.Wind} light {sky.Light}"
            );
        }
        watch.Restart();
        if (terrain.Grass is { } field)
        {
            Log($"Grass {field.Cells.Length} grids {field.Models.Length} models");
            var probe = new Scene.DetailView(terrain);
            var sample = field.Cells.FirstOrDefault(c => c.Detail == 0);
            if (sample != null)
            {
                probe.Update(sample.Center, token);
                Log($"Grass near {sample.Center} {probe.GrassMeshes} meshes");
            }
        }
        Log($"PCB tiles {terrain.CollisionTiles}");
        if (terrain.CollisionTiles > 0)
        {
            var physics = new Scene.DetailView(
                terrain.SelectFestivals([default(Festival)], false, token, collision: true)
            );
            physics.Update(new(-39, 6, -14), token);
            Log($"PCB nearby {physics.CollisionMeshes} meshes");
            physics.Update(new(90000, 0, 0), token);
            Require(physics.CollisionMeshes == 0, "Distant PCB retained");
        }
        var baseline = terrain.SelectFestival(default(Festival), false, token);
        var points = terrain.SelectFestival(default(Festival), true, token);
        Log(
            $"Placements {terrain.PlacementCount} deferred {terrain.DeferredCount} moving {terrain.MovingInstances} points {baseline.Points.Count} base {baseline.Parts.Count}"
        );
        Require(
            points.Markers.SequenceEqual(baseline.Points)
                && points.Parts.Skip(baseline.Parts.Count).Sum(part => part.Positions.Length)
                    == 6 * baseline.Points.Count
                && points.Parts.Skip(baseline.Parts.Count).Sum(part => part.Indices.Length)
                    == 24 * baseline.Points.Count,
            "Point layer"
        );
        if (terrain.Festivals.Any())
        {
            var widths = terrain
                .Festivals.Select(f => terrain.SelectFestival(f, false, token).Parts.Count)
                .ToArray();
            Require(
                widths.All(n => n >= baseline.Parts.Count && n <= terrain.Parts.Count),
                "Festival isolation"
            );
            Require(
                terrain.Festivals.All(f =>
                    terrain
                        .SelectFestival(f, false, token)
                        .Points.All(p => f.Includes(terrain.FestivalOf(p.Layer)))
                ),
                "Unrelated event points"
            );
            var pair = terrain.Festivals.Take(2).ToArray();
            var combined = terrain.SelectFestivals(pair, false, token);
            Require(
                combined.Parts.Count >= widths.Take(2).Max()
                    && combined.Points.All(p => pair.Any(f => f.Includes(terrain.FestivalOf(p.Layer)))),
                "Combined festivals"
            );
            Log(
                $"Festival layers {widths.Length} max {widths.Max()} points {terrain.Points.Count - baseline.Points.Count}"
            );
            Log(
                "Crystals "
                    + string.Join(",", terrain.Points.Where(p => p.Kind == "Aetheryte").Select(p => p.Path))
            );
            Log("Motion " + string.Join(",", terrain.MovingModels.Take(12)));
        }
        var effect = baseline.Points.FirstOrDefault(p => p.AutoPlay);
        if (effect != null)
        {
            var world = new Scene.LocalEffects(baseline);
            var nearby = world.Near(effect.Position, token);
            Log(
                $"Lights {baseline.Points.Count(p => p.Lamp != null)} auto effects {baseline.Points.Count(p => p.AutoPlay)} active {nearby.Length}"
            );
            Require(world.Near(new(90000, 0, 0), token).Length == 0, "Far VFX retained");
        }
        var moving = terrain
            .Parts.Where(p => p.Movement != null)
            .Select(p => p.Movement!)
            .Distinct()
            .ToArray();
        Log($"Moving meshes {moving.Length}, changed {moving.Count(m => m.Delta(0) != m.Delta(.37f))}");
        Log(
            $"Passes {terrain.Parts.Count(p => p.Surface?.Passes.Length > 0)} waving {terrain.Parts.Count(p => p.Surface?.WindAffected == true)}"
        );
        foreach (var shader in new[] { "river.shpk", "water.shpk", "cloud.shpk" })
        {
            var pack = SaintCoinach.Graphics.ShPk.Dx11ShaderPack.Open(local.Packs, shader);
            if (pack != null)
                Log(
                    shader
                        + " "
                        + string.Join(" ", pack.TextureNames.Select(k => $"{k}={pack.Sampler(k):X8}"))
                );
            foreach (
                var s in terrain
                    .Parts.Select(m => m.Surface)
                    .Where(s => s?.Shader == shader)
                    .Distinct()
                    .Take(3)
            )
                Log(
                    $"Material {s!.Path} {s.Color.Width} {s.Detail?.Width} passes {s.Passes.Length} {s.Water} "
                        + string.Join(
                            " ",
                            (s.BindingInfo?.Slots ?? []).Select(slot =>
                                $"{slot.Sampler.ParameterId:X8}={slot.ResolvedPath}"
                            )
                        )
                );
        }
        Log(
            "Shaders "
                + string.Join(
                    " ",
                    terrain.Parts.GroupBy(p => p.Surface?.Shader).Select(g => $"{g.Key}={g.Count()}")
                )
        );
        watch.Restart();
        var overview = GpuBatch.Prepare(terrain, token);
        var detail = new ModelViewport.DetailBatches(terrain, overview) { Trace = Log };
        Log($"Batches {watch.ElapsedMilliseconds} ms");
        foreach (float dx in new[] { 0f, 6, 12, 18, 12, 6, 0, 90000 })
        {
            watch.Restart();
            var near = detail.Prepare(new(-39 + dx, 6, -14), token, 120);
            if (dx == 0)
                Log(
                    $"First slice {watch.ElapsedMilliseconds} ms, {near.Count(b => b.Surface?.Color.Width > 512)} large"
                );
            int slices = 1;
            while (detail.Pending && slices++ < 128)
            {
                near = detail.Prepare(new(-39 + dx, 6, -14), token, 120);
                if (dx == 0)
                    Log(
                        $"Slice {slices} at {watch.ElapsedMilliseconds} ms, {near.Count(b => b.Surface?.Color.Width > 512)} large"
                    );
            }
            Require(!detail.Pending, "Streaming failed to settle");
            Log(
                $"Step {dx} {watch.ElapsedMilliseconds} ms, {near.Length} batches {near.Count(b => b.Surface?.Color.Width > 512)} large"
            );
            if (dx == 90000)
                Require(near == overview, "Overview not restored");
        }
    }
}
