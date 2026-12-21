using System.Numerics;

namespace Godbert.Studio.Rendering;

internal readonly record struct TransparentRange(int First, int Count, Vector3 Center)
{
    // Share one ordering algorithm across DX11 and GL. Merge adjacent ranges only
    // when doing so preserves the order of the triangles in the vertex buffer.
    public static IEnumerable<(int Batch, int First, int Count)> Ordered(
        IEnumerable<(int Batch, TransparentRange[] Ranges, Matrix4x4 Transform)> batches
    )
    {
        var visible = new List<(int Batch, TransparentRange Range, float Depth)>();
        foreach (var (batch, ranges, transform) in batches)
        foreach (var range in ranges)
            visible.Add((batch, range, Vector3.Transform(range.Center, transform).Z));

        int current = -1,
            first = 0,
            count = 0;
        foreach (var (batch, range, _) in visible.OrderBy(entry => entry.Depth))
        {
            if (current != batch || first + count != range.First)
            {
                if (count != 0)
                    yield return (current, first, count);
                current = batch;
                first = range.First;
                count = 0;
            }
            count += range.Count;
        }
        if (count != 0)
            yield return (current, first, count);
    }
}

/// <summary>View dependent index stream shared by DX11 and OpenGL.</summary>
internal sealed class TransparentOrder
{
    #region Fields
    private readonly List<(int Batch, TransparentRange[] Ranges, Matrix4x4 Transform)> previous = [];
    private readonly List<(int Batch, int First, int Count)> draws = [];
    private float[] depths = [];
    private int[] triangles = [];
    #endregion
    #region Properties
    public int[] Indices { get; private set; } = [];
    public IReadOnlyList<(int Batch, int First, int Count)> Draws => draws;
    #endregion

    public bool Update(IEnumerable<(int Batch, TransparentRange[] Ranges, Matrix4x4 Transform)> source)
    {
        var batches = source.ToArray();
        if (previous.SequenceEqual(batches))
            return false;
        previous.Clear();
        previous.AddRange(batches);
        int total = batches.Sum(batch => batch.Ranges.Length);
        if (Indices.Length != total * 3)
            Indices = new int[total * 3];
        var sorted = new List<(int Batch, TransparentRange[] Ranges, Matrix4x4 Transform)>();
        int cursor = 0;
        foreach (var (batch, ranges, transform) in batches)
        {
            if (depths.Length < ranges.Length)
            {
                depths = new float[ranges.Length];
                triangles = new int[ranges.Length];
            }
            for (int index = 0; index < ranges.Length; index++)
            {
                depths[index] = Vector3.Transform(ranges[index].Center, transform).Z;
                triangles[index] = index;
            }
            Array.Sort(depths, triangles, 0, ranges.Length);
            // A dense forest can have hundreds of thousands of transparent triangles.
            // Keep their exact intra-material order, but bound the number of state changes.
            int chunk = total <= 4096 ? 1 : Math.Max(1, (ranges.Length + 31) / 32);
            var spans = new TransparentRange[(ranges.Length + chunk - 1) / chunk];
            for (int start = 0; start < ranges.Length; start += chunk)
            {
                int end = Math.Min(start + chunk, ranges.Length);
                int first = cursor;
                for (int index = start; index < end; index++)
                {
                    int vertex = ranges[triangles[index]].First;
                    Indices[cursor++] = vertex;
                    Indices[cursor++] = vertex + 1;
                    Indices[cursor++] = vertex + 2;
                }
                spans[start / chunk] = new(
                    first,
                    cursor - first,
                    new Vector3(0, 0, depths[(start + end - 1) / 2])
                );
            }
            sorted.Add((batch, spans, Matrix4x4.Identity));
        }
        draws.Clear();
        draws.AddRange(TransparentRange.Ordered(sorted));
        return true;
    }
}
