using System.Numerics;
using Godbert.Studio.Rendering;
using Godbert.Studio.Viewport;
using Godbert.Workspace;
using Territory = SaintCoinach.Graphics.Territory;

namespace Godbert.Studio.Animation;

sealed partial class CutscenePlayback
{
    GpuBatch[] backgroundBatches = [],
        actorBatches = [];
    ModelViewport.DetailBatches? detail;
    Vector3? lastEye;
    bool streaming,
        waitingToPlay;
    internal bool Ready { get; private set; }

    // Actor vertex offsets stay fixed as the camera exchanges distant and nearby meshes.
    void RefreshBatches() => gpu.Batches = [.. actorBatches, .. backgroundBatches];

    async Task LoadBackground(Session session, string path, List<string> report, CancellationToken token)
    {
        if (!Territory.IsLevel(path))
            return;
        using var overlay = backgroundLoading.BeginLoad();
        var initialEye = gpu.Lens?.Eye;
        bool finished = false;
        void Show(Scene map, GpuBatch[] batches, Atmosphere? sky)
        {
            if (finished || token.IsCancellationRequested)
                return;
            gpu.Model = map;
            gpu.SkyState = sky;
            backgroundBatches = batches;
            RefreshBatches();
            RenderFrame();
        }
        try
        {
            var complete = await Task.Run(
                () =>
                {
                    var area = new Territory(session.Packs, path, path[3..], session.Tables);
                    Atmosphere? sky = null;
                    void ShowTerrain(Scene terrain)
                    {
                        if (sky == null && terrain.WeatherData?.Weather.FirstOrDefault() is { } weather)
                            sky = terrain.SampleWeather(weather, 43200);
                        var coarse = GpuBatch.Prepare(terrain, token);
                        var snapshot = sky;
                        Dispatcher.UIThread.Post(() => Show(terrain, coarse, snapshot));
                    }
                    var scene = Scene
                        .FromTerritory(area, token, terrainReady: ShowTerrain, initialEye: initialEye)
                        .SelectFestivals([default(Festival)], false, token, allowEnvironmentOnly: true);
                    if (sky == null && scene.WeatherData?.Weather.FirstOrDefault() is { } profile)
                        sky = scene.SampleWeather(profile, 43200);
                    var batches = GpuBatch.Prepare(scene, token);
                    return (scene, batches, sky, cache: new ModelViewport.DetailBatches(scene, batches));
                },
                token
            );
            token.ThrowIfCancellationRequested();
            detail = complete.scene.PlacementCount == 0 ? null : complete.cache;
            Show(complete.scene, complete.batches, complete.sky);
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            report.Add(path + "   " + error.Message);
        }
        finally
        {
            finished = true;
        }
    }

    async void StreamBackground(CancellationToken token)
    {
        if (streaming || detail is not { } cache || gpu.Lens == null || token.IsCancellationRequested)
            return;
        streaming = true;
        try
        {
            while (!token.IsCancellationRequested && gpu.Lens is { } lens && detail == cache)
            {
                var eye = lens.Eye;
                if (!cache.Pending && lastEye is { } previous && Vector3.DistanceSquared(previous, eye) < 9)
                    break;
                lastEye = eye;
                var batches = await Task.Run(() => cache.Prepare(eye, token, 100), token);
                if (token.IsCancellationRequested || gpu.Lens == null || detail != cache)
                    return;
                if (Vector3.DistanceSquared(gpu.Lens.Eye, eye) < 36 * 36)
                {
                    backgroundBatches = batches;
                    RefreshBatches();
                    gpu.RequestNextFrameRendering();
                }
                // Allow the render thread to submit the previous slice, even while paused.
                await Task.Delay(120, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            detail = null;
            Settings.Log(error.Message);
        }
        finally
        {
            streaming = false;
        }
    }
}
