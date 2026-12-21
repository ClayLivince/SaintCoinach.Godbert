using System.Numerics;
using Godbert.Studio.Rendering;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckMapEnvironment(Scene scene, GpuView view, Pixels noon)
    {
        var sky = view.SkyState!;
        view.SkyState = sky with { ExposureKey = .04f };
        var dark = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
        view.SkyState = sky with { ExposureKey = .6f };
        var bright = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
        Require(
            bright.Bgra.Average(value => (double)value) > dark.Bgra.Average(value => (double)value),
            "Exposure did not respond to metering"
        );
        view.SkyState = sky with { BloomThreshold = .2f };
        var glow = await view.Capture().WaitAsync(TimeSpan.FromSeconds(60));
        Require(!glow.Bgra.SequenceEqual(noon.Bgra), "No bloom response");
        Log($"Exposure and bloom OK, noon key {sky.ExposureKey}");
        view.SkyState = sky;

        var river = scene.Points.First(point => point.Sound?.AssetPath?.Contains("river_mono") == true);
        var ear = river.Position + Vector3.UnitX * 5;
        var day = scene.SampleSounds(sky, ear, Vector3.UnitX);
        var night = scene.SampleSounds(sky with { DaySeconds = 0 }, ear, Vector3.UnitX);
        var rain = scene.SampleSounds(sky with { WeatherId = 7 }, ear, Vector3.UnitX);
        Require(
            day[0].Path != night[0].Path && day[0].Path != rain[0].Path,
            "ESSB day/night or rain selection"
        );
        var positional = day.First(source => source.Path == river.Sound!.AssetPath);
        Require(
            positional.Pan < 0
                && scene
                    .SampleSounds(sky, ear + new Vector3(5000), Vector3.UnitX)
                    .All(source => source.Path != positional.Path),
            "Spatial sound range"
        );
        var mixer = scene.CreateAmbienceMixer();
        var block = new short[4096];
        foreach (var sound in new[] { day[0], positional })
        {
            for (int attempt = 0; attempt < 500; attempt++)
            {
                mixer.Render([sound], block, token);
                if (block.Any(value => value != 0))
                    break;
                await Task.Delay(10, token);
            }
            Require(block.Any(value => value != 0), "Silent ambient track " + sound.Path);
            Log($"Ambient {sound.Path} peak {block.Max()}");
            for (int index = 0; index < 20; index++)
                mixer.Render([], block, token);
            Require(block.All(value => value == 0), "Ambient fade-out");
        }
    }
}
