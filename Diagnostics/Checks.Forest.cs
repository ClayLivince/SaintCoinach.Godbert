using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSkyExposure(GpuView view)
    {
        var pose = view.Pose;
        bool initialDetails = view.Details;
        float initialExposure = view.Exposure;
        try
        {
            view.Pose = pose with { Pitch = -1.4f };
            foreach (bool detail in new[] { true, false })
            {
                view.Details = detail;
                async Task<double> SampleBrightness(float exposure)
                {
                    view.Exposure = exposure;
                    var image = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    long total = 0;
                    for (int i = 0; i < image.Bgra.Length; i += 4)
                        total += image.Bgra[i] + image.Bgra[i + 1] + image.Bgra[i + 2];
                    return total / (3.0 * image.Width * image.Height);
                }
                var dim = await SampleBrightness(.25f);
                var normal = await SampleBrightness(1);
                var bright = await SampleBrightness(2.5f);
                Log($"Sky exposure, detail {detail}: {dim:F1} / {normal:F1} / {bright:F1}");
                Require(
                    dim < normal * .85 && bright > normal * 1.05,
                    "Sky did not respond to manual exposure"
                );
            }
        }
        finally
        {
            view.Exposure = initialExposure;
            view.Details = initialDetails;
            view.Pose = pose;
        }
    }

    async Task CheckVerticalFog()
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var area = new SaintCoinach.Graphics.Territory(
            game.Packs,
            "r2f1",
            "ex1/01_roc_r2/fld/r2f1/level/r2f1",
            game.Tables
        );
        var scene = await Task.Run(() => Scene.FromTerritory(area, token), token);
        var sheets = scene.Parts.Where(p => p.Surface?.VerticalFog != null).ToArray();
        Require(sheets.Length > 0, "No compatible vertical fog meshes");
        var state = scene
            .WeatherData!.Weather.Select(profile => scene.SampleWeather(profile, 43200))
            .First(profile => profile.FogProgram != null && profile.Sky != null);
        var view = new GpuView(false)
        {
            Model = scene,
            Batches = GpuBatch.Prepare(scene, token),
            SkyState = state,
            Pose = new Camera(0, 0, 1, 0, 0, false) { FreeLook = true },
            Eye = sheets[0].Positions[0] + new System.Numerics.Vector3(0, 2, 12),
        };
        var window = new Window
        {
            Content = view,
            Width = 800,
            Height = 500,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            var visible = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
            Log(
                $"{view.Backend} {sheets.Length} vertical fog meshes, {view.FogDraws} total fog draws {view.DirectError}"
            );
            Require(view.FogDraws > 1, "Vertical fog was not submitted");
            view.HiddenMaterial = sheets[0].Surface!.Path;
            var hidden = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
            int changed = visible.Bgra.Zip(hidden.Bgra).Count(pair => pair.First != pair.Second);
            Log($"Visible pixel channel changes {changed}");
            Require(changed > 0, "Native fog did not affect the frame");
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }

    async Task CheckForest(string database)
    {
        using var game = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        var area = new SaintCoinach.Graphics.Territory(game.Tables.TerritoryType[148]);
        var scene = await Task.Run(() => Scene.FromTerritory(area, token, database.Contains("-hd")));
        Log(scene.Summary);
        var behaviours = scene
            .Parts.Select(part => part.Behaviour)
            .Concat(scene.Points.Select(point => point.Behaviour))
            .OfType<SaintCoinach.Inspection.ObjectBehaviour>()
            .ToArray();
        int switches = behaviours.Count(behaviour =>
            behaviour.IsVisible(2, 43200) != behaviour.IsVisible(2, 0)
        );
        Log($"OBSB {behaviours.Length} linked, {switches} change from noon to midnight");
        if (
            behaviours.FirstOrDefault(behaviour => behaviour.Path.EndsWith("/obset_day_night.obsb")) is
            { } cycle
        )
            Require(
                cycle.IsVisible(2, 21599)
                    && !cycle.IsVisible(2, 21600)
                    && !cycle.IsVisible(2, 64799)
                    && cycle.IsVisible(2, 64800),
                "OBSB time boundaries"
            );
        foreach (
            var family in scene
                .Parts.Select(part => part.Surface)
                .OfType<StudioMaterial>()
                .Where(surface => surface.Native != null)
                .GroupBy(surface => surface.Shader)
        )
            Log(
                $"{family.Key} mesh stages {family.Count(s => s.Native?.Vertex != null)}/{family.Count()} wind {family.Count(s => s.Waving)}"
            );
        Log($"Vertical fog {scene.Parts.Count(p => p.Surface?.VerticalFog != null)}");
        var surfaces = scene.Parts.Select(m => m.Surface).OfType<StudioMaterial>().Distinct().ToArray();
        Log(string.Join(" ", surfaces.GroupBy(s => s.Color.Width).Select(x => $"{x.Key}px:{x.Count()}")));
        Require(!scene.Limited && surfaces.Any(s => s.Color.Width >= 512), "Forest detail");
        var detailed = surfaces.Where(surface => surface.Native?.BackgroundDetail != null).ToArray();
        Log(
            $"BG detail arrays {detailed.Length}, noise {detailed.Count(surface => surface.Native!.UsesNoiseTable)}"
        );
        Require(
            detailed.Length > 0
                && detailed.All(surface =>
                    surface.Native?.Vertex != null
                    && surface.Passes.Any(pass =>
                        pass.Id == 0x03ac862e && pass.Pixel == surface.BindingInfo?.PixelProgram
                    )
                ),
            "Wrong detail variant"
        );
        var view = new GpuView(database.EndsWith("-gl"))
        {
            Model = scene,
            Batches = GpuBatch.Prepare(scene, token),
            Pose = new Camera(.2f, .46f, 1, 0, 0, false) { FreeLook = true },
            Eye = new(-39, 6, -14),
        };
        var window = new Window
        {
            Content = view,
            Width = 980,
            Height = 620,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            var capture = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
            Log(
                view.Backend
                    + " materials "
                    + view.MaterialDraws
                    + " vertices "
                    + view.GeometryDraws
                    + " "
                    + view.DirectError
            );
            Pictures.SavePng(capture, Path.Combine(scratch, "forest.png"));
            if (!database.EndsWith("-gl"))
            {
                var compact = view.Batches;
                int copies = compact.Where(b => b.Instances != null).Sum(b => b.Copies);
                int saved = compact.Sum(b => b.VertexCount * (b.Copies - 1));
                Log($"Instanced draws {view.InstancedDraws} meshes {copies} saved vertices {saved}");
                Require(view.InstancedDraws > 0 && saved > 0, "Missing instanced geometry");
                view.Batches = compact.SelectMany(batch => batch.Expand()).ToArray();
                var expanded = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                double error = capture
                    .Bgra.Zip(expanded.Bgra)
                    .Average(pair => Math.Abs(pair.First - pair.Second));
                Log($"Instancing mean channel error {error}");
                Require(error < 1, "Instanced render differs from individually placed meshes");
                view.Batches = compact;
            }
            if (!database.EndsWith("-gl"))
                Require(view.MaterialDraws > 0 && view.GeometryDraws > 0, "No native materials");
            else
                Require(view.Backend == "OpenGL", "OpenGL fallback test");
            if (scene.WeatherData?.Weather.FirstOrDefault() is { } profile)
            {
                view.SkyState = scene.SampleWeather(profile, 43200);
                Require(view.SkyState.Sky != null, "No sky volume");
                var noon = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                if (!database.EndsWith("-gl"))
                    Require(
                        Enumerable.Range(0, noon.Width * noon.Height).All(i => noon.Bgra[i * 4 + 3] == 255),
                        "Incomplete composite alpha"
                    );
                if (scene.FullGeometry && !database.EndsWith("-gl"))
                {
                    await CheckMapEnvironment(scene, view, noon);
                }
                view.SkyState = scene.SampleWeather(profile, 0);
                var night = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                Require(!noon.Bgra.SequenceEqual(night.Bgra), "Static weather");
                Log("Day/night changed");
                if (scene.FullGeometry)
                {
                    var oldPose = view.Pose;
                    var oldEye = view.Eye;
                    var originalBatches = view.Batches;
                    var doorMeshes = scene
                        .Parts.Where(mesh => mesh.Movement?.Door is { Fraction: 0 })
                        .GroupBy(mesh => mesh.Movement!.Door!)
                        .OrderByDescending(group => group.Sum(mesh => mesh.Indices.Length))
                        .First();
                    var door = doorMeshes.Key;
                    var points = doorMeshes.SelectMany(mesh => mesh.Positions).ToArray();
                    var low = points.Aggregate(System.Numerics.Vector3.Min);
                    var high = points.Aggregate(System.Numerics.Vector3.Max);
                    view.Eye =
                        (low + high) * .5f
                        + System.Numerics.Vector3.UnitZ * Math.Max(3, (high - low).Length() * 1.25f);
                    view.Pose = oldPose with { Pitch = 0, Yaw = .0f };
                    var previousSky = view.SkyState;
                    view.SkyState = null;
                    view.Batches = GpuBatch.Prepare(doorMeshes, token);
                    var closed = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    door.Update(door.Origin, 0);
                    door.Update(door.Origin, 60);
                    var opened = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    int differences = closed.Bgra.Zip(opened.Bgra).Count(pair => pair.First != pair.Second);
                    Log($"Door meshes {doorMeshes.Count()} changed channels {differences}");
                    Require(differences > 0, "Door action invisible");
                    door.Update(null, 61);
                    var restoredDoor = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Require(closed.Bgra.SequenceEqual(restoredDoor.Bgra), "Door state not restored");
                    view.Batches = originalBatches;
                    view.SkyState = previousSky;

                    var water = scene
                        .Parts.Where(m => m.Surface?.Shader == "river.shpk")
                        .OrderByDescending(m => m.Indices.Length)
                        .First();
                    var center =
                        water.Positions.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b)
                        / water.Positions.Length;
                    var weather = scene.WeatherData!.Weather.First(p => p.Id == 2);
                    view.SkyState = scene.SampleWeather(weather, 43200);
                    Require(view.SkyState.CloudBand != null, "Missing horizon clouds");
                    view.Eye = center + new System.Numerics.Vector3(0, 4, 4);
                    view.Pose = oldPose with { Pitch = .55f, Yaw = 0 };
                    var surfaceEye = view.Eye;
                    var subsurface = Enumerable
                        .Range(0, water.Indices.Length / 3)
                        .Select(index =>
                            (
                                water.Positions[water.Indices[index * 3]]
                                + water.Positions[water.Indices[index * 3 + 1]]
                                + water.Positions[water.Indices[index * 3 + 2]]
                            ) / 3
                            - System.Numerics.Vector3.UnitY
                        )
                        .OrderBy(point => System.Numerics.Vector3.DistanceSquared(point, center))
                        .First(point =>
                            scene.WaterAbove(point, view.SkyState, 0) is { Depth: > .95f and < 1.05f }
                        );
                    view.Eye = subsurface + System.Numerics.Vector3.UnitY * 0.62f;
                    var riverPose = view.Pose;
                    view.Pose = riverPose with { Pitch = -.16f };
                    Require(view.Underwater().M14 > 0, "Underwater state");
                    var submerged = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Log($"Underwater depth {view.Underwater().M14}");
                    Require(view.Underwater().M44 > 0, "Missing UWB underwater parameters");
                    Pictures.SavePng(submerged, Path.Combine(scratch, database + "-submerged.png"));
                    view.Eye = surfaceEye;
                    view.Pose = riverPose;
                    var river = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Log(
                        $"Native water {view.WaterDraws} {view.DirectError} "
                            + string.Join(
                                " ",
                                scene
                                    .Parts.Where(p => p.Surface?.Flowing == true)
                                    .Select(p => p.Surface!)
                                    .Distinct()
                                    .Take(6)
                                    .Select(s =>
                                        s.Shader
                                        + ":"
                                        + s.WaterNormals?.Pair.Pass.Pixel
                                        + "/"
                                        + string.Join(",", s.Passes.Select(p => p.Pixel))
                                    )
                            )
                    );
                    Require(!submerged.Bgra.SequenceEqual(river.Bgra), "Water surface crossing");
                    Pictures.SavePng(river, Path.Combine(scratch, database + "-water.png"));
                    if (!database.EndsWith("-gl"))
                    {
                        Require(view.WaterDraws > 0, "Native water normals unavailable");
                        view.ClientWater = false;
                        var plain = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                        view.ClientWater = true;
                        Require(!plain.Bgra.SequenceEqual(river.Bgra), "Native water has no effect");
                    }
                    view.Eye = center + new System.Numerics.Vector3(0, 55, 4);
                    view.Pose = oldPose with { Pitch = -.15f, Yaw = 0 };
                    var skyFrame = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Log($"Cloud passes {view.CloudDraws} fog {view.FogDraws} {view.DirectError}");
                    if (!database.EndsWith("-gl"))
                        Require(view.CloudDraws == 1, "Missing native cloud band");
                    Pictures.SavePng(skyFrame, Path.Combine(scratch, database + "-sky.png"));
                    await CheckSkyExposure(view);
                    var clearSky = view.SkyState;
                    var crystal = scene.Points.First(p => p.Path?.EndsWith("b0025_aet1_o.avfx") == true);
                    var skyEye = view.Eye;
                    var skyPose = view.Pose;
                    view.Eye = crystal.Position + new System.Numerics.Vector3(0, 11, 24);
                    view.Pose = oldPose with { Pitch = 0, Yaw = 0 };
                    view.SceneTime = .1f;
                    view.UpdateWorld(CancellationToken.None);
                    for (int attempt = 0; attempt < 100 && !view.ActiveEffects(null).Any(); attempt++)
                        await Task.Delay(100);
                    var glow = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Log(
                        $"Crystal {crystal.Position} autoplay {crystal.AutoPlay} apricot {view.ApricotDraws} particles {view.ParticleVertices} {view.DirectError}"
                    );
                    if (!database.EndsWith("-gl"))
                        Require(view.ApricotDraws > 0, "No native particle color pass");
                    Pictures.SavePng(glow, Path.Combine(scratch, database + "-aether.png"));
                    view.ClearWorld();
                    var off = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Require(!glow.Bgra.SequenceEqual(off.Bgra), "No visible world effects");
                    view.SceneTime = 0;
                    view.Eye = skyEye;
                    view.Pose = skyPose;
                    foreach (uint id in new uint[] { 7, 15 })
                    {
                        view.SkyState = scene.SampleWeather(
                            scene.WeatherData.Weather.First(p => p.Id == id),
                            43200
                        );
                        var wet = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                        Log($"Weather {id} particles {view.ParticleVertices} {view.DirectError}");
                        Require(view.ParticleVertices > 0, "Missing precipitation");
                        Pictures.SavePng(wet, Path.Combine(scratch, database + "-weather" + id + ".png"));
                        view.SkyState = view.SkyState with { Rain = null, Snow = null };
                        var dry = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                        Require(!wet.Bgra.SequenceEqual(dry.Bgra), "No visible precipitation");
                    }
                    view.SkyState = clearSky;
                    view.SkyState = view.SkyState with { CloudAmbient = default, CloudDiffuse = default };
                    var bare = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Require(!bare.Bgra.SequenceEqual(skyFrame.Bgra), "Cloud mask has no effect");
                    view.SkyState = scene.SampleWeather(
                        scene.WeatherData.Weather.First(p => p.Id == 3),
                        43200
                    );
                    var overcast = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Pictures.SavePng(overcast, Path.Combine(scratch, database + "-overcast.png"));
                    if (!database.EndsWith("-gl"))
                        Require(view.CloudDraws == 2, "Missing native cloud sheet");
                    view.SkyState = scene.SampleWeather(weather, 0);
                    var midnight = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                    Pictures.SavePng(midnight, Path.Combine(scratch, database + "-midnight.png"));
                    Log(
                        $"Stars {view.StarDraws} {view.SkyState.StarIntensity} Fog {view.FogDraws} Lamp {view.SkyState.LampGain} {view.DirectError}"
                    );
                    Require(
                        view.SkyState.LampGain > scene.SampleWeather(weather, 43200).LampGain,
                        "Static lamps"
                    );
                    if (!database.EndsWith("-gl"))
                    {
                        Require(view.FogDraws >= 1 && view.StarDraws == 1, "Missing native sky programs");
                        var sky = view.SkyState;
                        view.SkyState = sky with { Stars = null };
                        var starless = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                        Require(!starless.Bgra.SequenceEqual(midnight.Bgra), "Stars have no effect");
                        view.SkyState = sky with { FogProgram = null };
                        var fallback = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                        Require(!fallback.Bgra.SequenceEqual(midnight.Bgra), "Native fog has no effect");
                    }
                    Log($"River {center} and sky OK");
                    view.Eye = oldEye;
                    view.Pose = oldPose;
                }
                view.SkyState = null;
            }
            var native = surfaces.First(s => s.Native != null && !s.Blend);
            var clear = native with { Color = new(1, 1, new byte[4]), Cutoff = .5f };
            // Put a completely cut out quad in front of the camera with a solid native input.
            var origin = view.Eye!.Value;
            var rot = System.Numerics.Matrix4x4.Transpose(view.Pose.Rotation);
            var verts = new List<float>();
            foreach (var (x, y) in new[] { (-2, -1), (2, -1), (2, 1), (-2, -1), (2, 1), (-2, 1) })
            {
                var v = origin + System.Numerics.Vector3.TransformNormal(new(x, y, -1), rot);
                verts.AddRange(new float[] { v.X, v.Y, v.Z, 0, 1, 0, .5f, .5f, 0, 0 });
                if (clear.ExtraUV)
                    verts.AddRange(new float[] { 0, 0, 1, 1, 1, 1 });
            }
            view.Batches = [.. view.Batches, new GpuBatch(verts.ToArray(), clear)];
            var second = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
            Require(capture.Bgra.SequenceEqual(second.Bgra), "Transparent geometry changed the background");
            Log("Transparent foreground identical");
            var detailCache = new ModelViewport.DetailBatches(scene, view.Batches[..^1]);
            var near = await Task.Run(() => detailCache.Prepare(origin, token));
            Log(
                $"Near: {near.Length} batches; {near.Count(b => b.Surface?.Color.Width > 512)} large textures"
            );
            Require(near.Any(b => b.Surface?.Color.Width > 512), "No high resolution textures");
            view.Batches = near;
            Pictures.SavePng(
                await view.Capture().WaitAsync(TimeSpan.FromSeconds(60)),
                Path.Combine(scratch, "forest-near.png")
            );
            view.Batches = await Task.Run(() => detailCache.Prepare(new(90000, 90000, 90000), token));
            var restored = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
            Require(restored.Bgra.SequenceEqual(capture.Bgra), "Distant batches not restored");
            Log("LOD restored");
            view.Eye = System.Numerics.Vector3.Zero;
            var plane = new List<float>();
            foreach (var (x, y) in new[] { (-2, -2), (2, -2), (2, 2), (-2, -2), (2, 2), (-2, 2) })
                plane.AddRange(new float[] { x, y, -1, 0, 1, 0, .5f, .5f, 0, 0 });
            view.Batches = [new GpuBatch(plane.ToArray(), null)];
            view.Details = false;
            async Task<int> Brightness(float pitch)
            {
                view.Pose = view.Pose with { Pitch = pitch, Yaw = 0 };
                var frame = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                return frame.Bgra[(frame.Height / 2 * frame.Width + frame.Width / 2) * 4 + 1];
            }
            int up = await Brightness(-.31f),
                down = await Brightness(.31f);
            Log($"Ground up={up} down={down}");
            Require(Math.Abs(up - down) < 5 && up > 80, "Camera-dependent terrain lighting");
            if (scene.FullGeometry && !database.EndsWith("-gl"))
            {
                var crystalModel = (SaintCoinach.Graphics.ModelFile)
                    game.Packs.GetFile("bgcommon/world/aet/006/bgparts/w_aet_006_01f.mdl");
                var preview = Scene.FromModel(crystalModel, token);
                view.Model = preview;
                view.Batches = GpuBatch.Prepare(preview, token);
                view.Eye = null;
                view.Pose = Camera.Default;
                view.Details = true;
                var rendered = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
                Require(
                    view.GeometryDraws > 0
                        && view.MaterialDraws > 0
                        && preview.Parts.Any(part => part.Surface?.Native?.EnvironmentLayers?.Length == 6),
                    "Missing crystal VS/PS or cubemap: " + view.DirectError
                );
                Pictures.SavePng(rendered, Path.Combine(scratch, "crystal.png"));
                Log($"Crystal VS/PS {view.GeometryDraws}/{view.MaterialDraws}");
            }
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }
}
