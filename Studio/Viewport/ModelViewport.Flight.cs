using System.Numerics;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Studio.Viewport;

sealed partial class ModelViewport
{
    readonly CheckBox fly = new()
    {
        Content = UiText.Viewport_Fly,
        IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly Slider speed = new()
    {
        Width = 115,
        VerticalAlignment = VerticalAlignment.Center,
        Minimum = 0,
        Maximum = 3,
        Value = 1.6,
        IsVisible = false,
    };
    readonly DispatcherTimer travel = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly HashSet<Key> held = [];
    bool accelerating;
    readonly System.Diagnostics.Stopwatch elapsed = new();
    Camera orbit;
    GpuBatch[]? overview;
    CancellationTokenSource? streaming;
    Vector3? lastEye;
    bool pendingDetail;

    void EndDetail()
    {
        gpu.ClearWorld();
        streaming?.Cancel();
        streaming?.Dispose();
        streaming = null;
        detailView = null;
        pendingDetail = false;
        lastEye = null;
        if (overview != null)
            SetTerrainBatches(overview);
        overview = null;
    }

    internal sealed class DetailBatches(Scene scene, GpuBatch[] original)
    {
        readonly Scene.DetailView near = new(scene);
        readonly Dictionary<StudioMaterial, GpuBatch[]> baseBatches = original
            .Where(b => b.Surface != null && b.Resident == null)
            .GroupBy(b => b.Surface!)
            .ToDictionary(g => g.Key, g => g.ToArray());
        readonly Dictionary<StudioMaterial, MeshData[]> baseParts = scene
            .Parts.Where(p => p.Surface != null && p.Resident == null)
            .GroupBy(p => p.Surface!)
            .ToDictionary(g => g.Key, g => g.ToArray());
        Dictionary<StudioMaterial, (MeshData[] Parts, GpuBatch[] Batches)> recent = [];
        public bool Pending => near.Pending;
        public Action<string>? Trace
        {
            set => near.Trace = value;
        }

        public GpuBatch[] Prepare(Vector3 eye, CancellationToken ct, int sliceMilliseconds = 0)
        {
            var parts = near.Update(eye, ct, sliceMilliseconds);
            if (near.Count == 0)
            {
                recent.Clear();
                return original;
            }
            var next = new Dictionary<StudioMaterial, (MeshData[], GpuBatch[])>();
            var results = new List<GpuBatch>();
            foreach (var group in parts.Where(p => p.Resident == null).GroupBy(p => p.Surface))
            {
                ct.ThrowIfCancellationRequested();
                var key = group.Key;
                var meshes = group.ToArray();
                if (key == null)
                {
                    results.AddRange(GpuBatch.Prepare(meshes, ct));
                    continue;
                }
                if (
                    baseParts.TryGetValue(key, out var all)
                    && all.Length == meshes.Length
                    && all.SequenceEqual(meshes, ReferenceEqualityComparer.Instance)
                    && baseBatches.TryGetValue(key, out var cached)
                )
                {
                    results.AddRange(cached);
                    continue;
                }
                var batches =
                    recent.TryGetValue(key, out var prev)
                    && meshes.SequenceEqual(prev.Parts, ReferenceEqualityComparer.Instance)
                        ? prev.Batches
                        : GpuBatch.Prepare(meshes, ct);
                results.AddRange(batches);
                next[key] = (meshes, batches);
            }
            results.AddRange(original.Where(b => b.Resident != null));
            recent = next;
            return results.ToArray();
        }
    }

    DetailBatches? detailView;

    async void StreamDetail()
    {
        gpu.UpdateWorld(Lifetime.Token);
        if (
            pendingDetail
            || scene == null
            || gpu.Eye is not { } eye
            || software
            || Lifetime.IsCancellationRequested
        )
            return;
        if (detailView?.Pending != true && lastEye is { } last && Vector3.DistanceSquared(last, eye) < 9)
            return;
        overview ??= terrainBatches ?? gpu.Batches;
        var tokenSource = streaming ??= CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var ct = tokenSource.Token;
        pendingDetail = true;
        lastEye = eye;
        var current = scene;
        var initial = overview;
        var cache = detailView;
        try
        {
            var result = await Task.Run(
                () =>
                {
                    cache ??= new DetailBatches(current, initial);
                    return cache.Prepare(eye, ct, 120);
                },
                ct
            );
            if (ct.IsCancellationRequested || scene != current || gpu.Eye == null)
                return;
            detailView = cache;
            if (Vector3.DistanceSquared(gpu.Eye.Value, eye) < 36 * 36)
            {
                SetTerrainBatches(result);
                gpu.RequestNextFrameRendering();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            detailView = null;
            Settings.Log(ex.Message);
        }
        finally
        {
            if (streaming == tokenSource)
            {
                pendingDetail = false;
                if (
                    !ct.IsCancellationRequested
                    && gpu.Eye is { } now
                    && (detailView?.Pending == true || Vector3.DistanceSquared(now, eye) >= 9)
                )
                    StreamDetail();
            }
        }
    }

    void StopMoving()
    {
        held.Clear();
        accelerating = false;
        travel.Stop();
        elapsed.Reset();
    }

    Control FlightControls(Control surface)
    {
        surface.Focusable = true;
        ToolTip.SetTip(fly, UiText.Viewport_DragToLookWASDToFlySpace);
        void Speed() =>
            ToolTip.SetTip(speed, string.Format(UiText.Viewport_FlightSpeed, Math.Pow(10, speed.Value)));
        speed.ValueChanged += (_, _) => Speed();
        Speed();
        speed.PointerReleased += (_, _) => surface.Focus();
        fly.IsCheckedChanged += (_, _) =>
        {
            StopMoving();
            speed.IsVisible = fly.IsChecked == true;
            surface.Classes.Set("flight-input", speed.IsVisible);
            if (speed.IsVisible && scene != null)
            {
                orbit = camera;
                gpu.Eye = GpuView.OrbitPosition(
                    scene,
                    camera,
                    (float)gpu.Bounds.Width,
                    (float)gpu.Bounds.Height
                );
                surface.Focus();
                StreamDetail();
            }
            else
            {
                EndDetail();
                gpu.Eye = null;
                camera = orbit;
            }
            Draw();
        };
        surface.LostFocus += (_, _) => StopMoving();
        surface.DetachedFromVisualTree += (_, _) => StopMoving();
        surface.KeyDown += (_, e) =>
        {
            if (gpu.Eye == null)
                return;
            // Shift may already be down when the viewport gains focus.
            accelerating =
                e.Key is Key.LeftShift or Key.RightShift || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.Key == Key.Escape)
            {
                fly.IsChecked = false;
                e.Handled = true;
                return;
            }
            if (e.Key is not (Key.W or Key.A or Key.S or Key.D or Key.Space or Key.LeftCtrl or Key.RightCtrl))
                return;
            e.Handled = true;
            if (held.Add(e.Key) && held.Count == 1)
            {
                elapsed.Restart();
                travel.Start();
            }
        };
        surface.KeyUp += (_, e) =>
        {
            if (e.Key is Key.LeftShift or Key.RightShift)
                accelerating = false;
            if (held.Remove(e.Key))
            {
                e.Handled = true;
                if (held.Count == 0)
                    StopMoving();
            }
        };
        travel.Tick += (_, _) =>
        {
            if (gpu.Eye is not { } eye || !surface.IsEffectivelyVisible)
            {
                StopMoving();
                return;
            }
            float dt = (float)Math.Min(.1, elapsed.Elapsed.TotalSeconds);
            elapsed.Restart();
            int Pressed(Key key) => held.Contains(key) ? 1 : 0;
            var delta = Vector3.TransformNormal(
                new Vector3(Pressed(Key.D) - Pressed(Key.A), 0, Pressed(Key.S) - Pressed(Key.W)),
                Matrix4x4.Transpose(camera.Rotation)
            );
            delta.Y += Pressed(Key.Space) - Math.Max(Pressed(Key.LeftCtrl), Pressed(Key.RightCtrl));
            if (delta.LengthSquared() < 1e-6f)
                return;
            float metersPerSecond = (float)Math.Pow(10, speed.Value) * (accelerating ? 2f : 1f);
            gpu.Eye = eye + Vector3.Normalize(delta) * metersPerSecond * dt;
            StreamDetail();
            Draw();
        };
        return HorizontalStack(fly, speed);
    }
}
