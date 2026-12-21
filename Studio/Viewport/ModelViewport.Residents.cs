using System.Numerics;
using Godbert.Studio.Rendering;
using Godbert.Workspace;

namespace Godbert.Studio.Viewport;

sealed partial class ModelViewport
{
    const int MaximumResidentModels = 4;
    const float ResidentRange = 30;

    sealed record ResidentModel(ResidentActor Actor, GpuBatch[] Batches);

    readonly ResidentDiamonds residentMarkers = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Dictionary<ScenePoint, ResidentModel> loadedResidents = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<uint> missingResidents = [];
    ScenePoint[] residentPoints = [];
    ScenePoint[] wantedResidents = [];
    CancellationTokenSource? residentLoader;
    Action<int, int>? residentCounts;
    GpuBatch[]? terrainBatches;

    internal IReadOnlyList<ScenePoint> ResidentPoints => residentPoints;
    internal IEnumerable<ResidentActor> ActiveResidents =>
        loadedResidents.Values.Select(model => model.Actor);

    public void SelectResidents(ScenePoint[] points, Action<int, int> counts)
    {
        ClearResidents();
        if (!software && scene?.IsTerrain == true)
        {
            residentPoints = points;
            residentCounts = counts;
        }
        counts(0, residentPoints.Length);
        RefreshLabels();
    }

    void ClearResidents()
    {
        residentLoader?.Cancel();
        residentLoader = null;
        residentCounts = null;
        residentPoints = wantedResidents = [];
        loadedResidents.Clear();
        missingResidents.Clear();
        residentMarkers.Clear();
        if (terrainBatches != null)
            SetTerrainBatches(terrainBatches);
    }

    // Keep the terrain stream independent of moving in and out of an NPC's range.
    void SetTerrainBatches(GpuBatch[] terrain)
    {
        terrainBatches = loadedResidents.Count == 0 ? null : terrain;
        gpu.Batches =
            terrainBatches == null
                ? terrain
                : [.. terrain, .. loadedResidents.Values.SelectMany(model => model.Batches)];
        gpu.RequestNextFrameRendering();
    }

    internal static ScenePoint[] VisibleResidents(
        IEnumerable<ScenePoint> points,
        Vector3 eye,
        Matrix4x4 matrix
    )
    {
        return points
            .Where(point =>
                Vector3.DistanceSquared(point.Position, eye) <= ResidentRange * ResidentRange
                && (
                    ProjectLabel(point.Position, matrix, 1, 1) != null
                    || ProjectLabel(point.Position + Vector3.UnitY, matrix, 1, 1) != null
                )
            )
            .OrderBy(point => Vector3.DistanceSquared(point.Position, eye))
            .Take(MaximumResidentModels)
            .ToArray();
    }

    void UpdateResidents(Vector3 eye, Matrix4x4 matrix, double width, double height)
    {
        wantedResidents = VisibleResidents(
            residentPoints.Where(point => !missingResidents.Contains(point.Id)),
            eye,
            matrix
        );
        bool removed = false;
        foreach (var point in loadedResidents.Keys.ToArray())
            if (!wantedResidents.Contains(point, ReferenceEqualityComparer.Instance))
                removed |= loadedResidents.Remove(point);
        if (removed)
            SetTerrainBatches(terrainBatches ?? gpu.Batches);
        residentMarkers.Project(
            residentPoints.Where(point => !loadedResidents.ContainsKey(point)),
            matrix,
            width,
            height
        );
        if (removed)
            residentCounts?.Invoke(loadedResidents.Count, residentPoints.Length - loadedResidents.Count);
        if (
            residentLoader == null
            && wantedResidents.Length > loadedResidents.Count
            && !Lifetime.IsCancellationRequested
        )
            LoadResidents();
    }

    async void LoadResidents()
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        residentLoader = source;
        var token = source.Token;
        CharacterBuilder? builder = null;
        try
        {
            // Coalesce quick turns. Only one character can be decoding at a time.
            await Task.Delay(120, token);
            while (
                wantedResidents.FirstOrDefault(point =>
                    !loadedResidents.ContainsKey(point) && !missingResidents.Contains(point.Id)
                )
                    is { } point
            )
            {
                token.ThrowIfCancellationRequested();
                ResidentModel? model = null;
                try
                {
                    model = await Task.Run(
                        () =>
                        {
                            builder ??= new CharacterBuilder(ClientSession.GameData);
                            var overlay = new Scene();
                            overlay.AddResidents([point], builder, token);
                            return overlay.Residents.Count == 0
                                ? null
                                : new ResidentModel(overlay.Residents[0], GpuBatch.Prepare(overlay, token));
                        },
                        token
                    );
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Settings.Log(ex.Message);
                }
                token.ThrowIfCancellationRequested();
                if (!wantedResidents.Contains(point, ReferenceEqualityComparer.Instance))
                    continue;
                if (model == null)
                    missingResidents.Add(point.Id);
                else
                {
                    loadedResidents.Add(point, model);
                    SetTerrainBatches(terrainBatches ?? gpu.Batches);
                    residentCounts?.Invoke(
                        loadedResidents.Count,
                        residentPoints.Length - loadedResidents.Count
                    );
                }
                RefreshLabels();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (residentLoader == source)
                residentLoader = null;
        }
    }

    sealed class ResidentDiamonds : Control
    {
        static readonly Pen Outline = new(Brushes.DarkGreen, 1);
        readonly List<Point> centers = [];

        public void Clear()
        {
            centers.Clear();
            InvalidateVisual();
        }

        public void Project(IEnumerable<ScenePoint> points, Matrix4x4 matrix, double width, double height)
        {
            centers.Clear();
            foreach (var point in points)
                if (ProjectLabel(point.Position, matrix, width, height) is { } center)
                    centers.Add(center);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            foreach (var center in centers)
            {
                using var transform = context.PushTransform(
                    Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(center.X, center.Y)
                );
                context.DrawRectangle(Brushes.LightGreen, Outline, new Rect(-3, -3, 6, 6));
            }
        }
    }
}
