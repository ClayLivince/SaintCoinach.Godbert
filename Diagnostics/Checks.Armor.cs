using Godbert.Controls;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckArmor()
    {
        using var s = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified,
            Environment.GetCommandLineArgs().SkipWhile(a => a != "--armor").Skip(1).SkipLast(1)
        );
        var maker = new CharacterBuilder(s.GameData);
        var c = new CharacterPreset();
        var gear = maker.Wardrobe(token)[Xiv.EquipmentSlot.Body].First(x => x.Id == 3222);
        CharacterBuilder.Equip(c, Xiv.EquipmentSlot.Body, gear);
        var model = maker.Resolve(c, token);
        var scene = model.Preview(s.Packs, token);
        Log(scene.Summary);
        var armor = scene.Parts.Select(p => p.Surface).First(m => m?.Path.Contains("e0037_top_a") == true)!;
        Require(
            armor.Color.Bgra.Distinct().Count() > 32 && armor.Path.Contains("/v0003/"),
            "Chest color and variant"
        );
        Require(!s.Partial || scene.MaterialClients.Count > 0, "Fallback source");
        var view = new GpuView
        {
            Model = scene,
            Batches = GpuBatch.Prepare(scene, token),
            Pose = new Camera(.22f, 0, 1, 0, 0, false),
        };
        var window = new Window
        {
            Content = view,
            Width = 500,
            Height = 560,
            ShowActivated = false,
            ShowInTaskbar = false,
            Position = new PixelPoint(-30000, -30000),
        };
        window.Show();
        try
        {
            Pictures.SavePng(
                await view.Capture().WaitAsync(TimeSpan.FromSeconds(10)),
                Path.Combine(scratch, "armorGpu.png")
            );
            if (view.Backend != "OpenGL")
                Require(
                    view.GeometryDraws > 0,
                    "Armor test needs the paired client vertex and pixel shaders"
                );
            // Move much less than a pixel. Silhouette coverage can change, but
            // entire triangles must not switch to the fallback material.
            var initialPose = view.Pose with
            {
                Zoom = 1.8f,
            };
            view.Pose = initialPose;
            var last = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            var repeat = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
            Require(last.Bgra.SequenceEqual(repeat.Bgra), "Static armor changed between frames");
            int peakChanges = 0;
            for (int step = 1; step <= 12; step++)
            {
                view.Pose = initialPose with { Yaw = initialPose.Yaw + step * .0001f };
                var next = await view.Capture().WaitAsync(TimeSpan.FromSeconds(10));
                int changes = 0;
                for (int index = 0; index < next.Bgra.Length; index += 4)
                {
                    for (int channel = 0; channel < 3; channel++)
                        if (Math.Abs(next.Bgra[index + channel] - last.Bgra[index + channel]) > 30)
                        {
                            changes++;
                            break;
                        }
                }
                peakChanges = Math.Max(peakChanges, changes);
                Log($"Armor turn {step}: {changes} high-contrast changes");
                last = next;
            }
            Require(
                peakChanges < last.Width * last.Height * .0006,
                "Large armor patches changed on a subpixel turn"
            );
        }
        finally
        {
            window.Close();
        }
        Log("DONE");
    }
}
