using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Platform;
using Godbert.Workspace;

namespace Godbert.Studio.Rendering;

sealed partial class GpuView
{
    sealed class GlView(GpuView owner) : OpenGlControlBase
    {
        protected override void OnOpenGlInit(GlInterface gl) => owner.OnOpenGlInit(gl);

        protected override void OnOpenGlDeinit(GlInterface gl) => owner.OnOpenGlDeinit(gl);

        protected override void OnOpenGlLost() => owner.OnOpenGlLost();

        protected override void OnOpenGlRender(GlInterface gl, int fb) => owner.OnOpenGlRender(gl, fb);
    }

    GlView? glView;
    DirectRenderer? dx;
    WriteableBitmap? bitmap;
    readonly Image output = new() { Stretch = Avalonia.Media.Stretch.Fill };
    bool queued;

    internal string PassStatus(StudioMaterial? material)
    {
        if (material == null)
            return UiText.Viewport_MissingMaterial;
        if (HiddenMaterial == material.Path)
            return UiText.Viewport_Hidden;
        if (dx == null)
            return string.Format(UiText.Viewport_Preview, Backend);
        if (!Details)
            return UiText.Viewport_DetailDisabled;
        if (dx.WaterSubmitted.Contains(material))
            return UiText.Viewport_DX11SHPKVSPSWaterNormals;
        if (dx.Paired.Contains(material))
            return UiText.Viewport_DX11SHPKVSPSGBuffer;
        var reason = dx.FallbackReason(material);
        var suffix = string.IsNullOrEmpty(reason)
            ? ""
            : " · " + reason.ReplaceLineEndings(" ").Replace('\t', ' ');
        if (dx.Submitted.Contains(material))
            return UiText.Viewport_DX11SHPKPSPreviewVertexShader + suffix;
        if (!material.SolidPass)
            return UiText.Viewport_TransparentPreview;
        if (material.Native != null)
            return UiText.Viewport_AdapterUnavailableOrOutsideLastDraw + suffix;
        if (!material.HasShaderPack)
            return UiText.Viewport_NoShaderPack;
        return material.Passes.Length == 0
            ? UiText.Viewport_NoMatchingSHPKPass
            : UiText.Viewport_NoCompatibleAdapter;
    }

    internal int ApricotDraws => dx?.ApricotDraws ?? 0;
    internal int FogDraws => dx?.FogDraws ?? 0;
    internal int StarDraws => dx?.StarDraws ?? 0;
    internal int InstancedDraws => dx?.InstancedDraws ?? 0;
    internal int GeometryDraws => dx?.GeometryDraws ?? 0;
    internal int WaterDraws => dx?.WaterDraws ?? 0;
    internal int CloudDraws => dx?.CloudDraws ?? 0;
    internal int MaterialDraws => dx?.MaterialDraws ?? 0;
    internal int NativeHairPasses => dx?.HairPasses ?? 0;
    internal int NativeCopies => dx?.CopyPasses ?? 0;
    internal string? DirectError;
    internal string Backend { get; private set; } = "";

    public GpuView(bool forceGl = false)
    {
        if (!forceGl && OperatingSystem.IsWindows())
            Children.Add(output);
        else
            UseGl();
        Loaded += (_, _) => RequestNextFrameRendering();
        SizeChanged += (_, _) => RequestNextFrameRendering();
        DetachedFromVisualTree += (_, _) =>
        {
            dx?.Dispose();
            dx = null;
            output.Source = null;
            bitmap?.Dispose();
            bitmap = null;
            capture?.TrySetCanceled();
            capture = null;
        };
    }

    void UseGl()
    {
        Backend = "OpenGL";
        if (batches.Any(batch => batch.Instances != null))
            Batches = batches.SelectMany(batch => batch.Expand()).ToArray();
        Children.Clear();
        var gl = glView = new GlView(this);
        // A cached tab is detached and deliberately releases its device. Only
        // count time while this GL surface is attached, visible and has a model.
        int generation = 0;
        gl.Unloaded += (_, _) => generation++;
        gl.Loaded += async (_, _) =>
        {
            int ticket = ++generation;
            int ticks = 0;
            while (ticket == generation && !Active && Failure == null && gl.IsLoaded)
            {
                await Task.Delay(250);
                if (ticket != generation || Active || Failure != null || !gl.IsLoaded)
                    return;
                if (
                    Model == null
                    || !gl.IsEffectivelyVisible
                    || gl.Bounds.Width <= 0
                    || gl.Bounds.Height <= 0
                    || TopLevel.GetTopLevel(gl) is not Window window
                    || window.WindowState == WindowState.Minimized
                    || !window.IsVisible
                )
                {
                    ticks = 0;
                    continue;
                }
                if (++ticks >= 20)
                {
                    Fail(new InvalidOperationException(UiText.Viewport_OpenGLInitializationUnavailable));
                    return;
                }
                gl.RequestNextFrameRendering();
            }
        };
        Children.Add(gl);
    }

    public void RequestNextFrameRendering()
    {
        if (glView != null)
        {
            glView.RequestNextFrameRendering();
            return;
        }
        if (queued)
            return;
        queued = true;
        Dispatcher.UIThread.Post(RenderDirect, DispatcherPriority.Render);
    }

    unsafe void RenderDirect()
    {
        queued = false;
        if (TopLevel.GetTopLevel(this) is not { } top || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        try
        {
            if (dx == null)
            {
                dx = new DirectRenderer();
                dx.Init();
                DepthBits = 32;
                Backend = "Direct3D 11";
                Ready?.Invoke(Backend);
            }
            var size = PixelSize.FromSize(Bounds.Size, top.RenderScaling);
            if (bitmap?.PixelSize != size)
            {
                output.Source = null;
                bitmap?.Dispose();
                bitmap = new WriteableBitmap(
                    size,
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque
                );
                output.Source = bitmap;
            }
            using (var target = bitmap.Lock())
            {
                dx.Render(this, target, dirty);
                dirty = false;
                if (capture != null && Model != null)
                {
                    var data = new byte[checked(size.Width * size.Height * 4)];
                    for (int y = 0; y < size.Height; y++)
                        System.Runtime.InteropServices.Marshal.Copy(
                            target.Address + y * target.RowBytes,
                            data,
                            y * size.Width * 4,
                            size.Width * 4
                        );
                    capture.TrySetResult(new(size.Width, size.Height, data));
                    capture = null;
                }
            }
            output.InvalidateVisual();
        }
        catch (Exception e)
        {
            DirectError = e.ToString();
            Settings.Log(string.Format(UiText.Viewport_Direct3D11Fallback, e));
            dx?.Dispose();
            dx = null;
            output.Source = null;
            bitmap?.Dispose();
            bitmap = null;
            UseGl();
            RequestNextFrameRendering();
        }
    }
}
