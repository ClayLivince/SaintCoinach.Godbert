using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;

namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    bool postEnabled;
    System.Numerics.Matrix4x4 postWater;
    VertexShader? fullScreen;
    PixelShader reduceLight = null!,
        adaptLight = null!,
        finishLight = null!,
        manualLight = null!;
    Texture2D resolved = null!;
    RenderTargetView outputTarget = null!,
        brightTarget = null!;
    ShaderResourceView brightRead = null!;
    readonly RenderTargetView[] exposureTargets = new RenderTargetView[2];
    readonly ShaderResourceView[] exposureReads = new ShaderResourceView[2];
    int historyIndex;
    float previousTime;
    SaintCoinach.Inspection.EnvironmentFile? previousWeather;

    const string PostSource = """
        Texture2D scene : register(t0);
        Texture2D pyramid : register(t1);
        Texture2D history : register(t2);
        SamplerState linearClamp : register(s1);
        cbuffer Tone : register(b0) {
            float2 pixel;
            float middleGray, threshold;
            float adaptation, lastMip, historyValid, submerged;
            float3 waterColor;
            float darkness;
            float manualExposure;
        }
        struct Vertex { float4 position:SV_Position; float2 uv:TEXCOORD; };
        Vertex Fullscreen(uint index:SV_VertexID){
            Vertex output;
            output.uv=float2((index<<1)&2,index&2);
            output.position=float4(output.uv*float2(2,-2)+float2(-1,1),0,1);
            return output;
        }
        // The scene includes display-encoded client passes. Meter in linear light.
        float3 LinearColor(float2 uv){
            float3 color=clamp(scene.SampleLevel(linearClamp,uv,0).rgb,0.,6.);
            return color*color;
        }
        float4 Reduce(Vertex input):SV_Target{
            float4 result=0;
            [unroll]for(int x=-1;x<=1;x+=2)
            [unroll]for(int y=-1;y<=1;y+=2){
                float3 rgb=LinearColor(input.uv+float2(x,y)*pixel);
                float luminance=dot(rgb,float3(.2126,.7152,.0722));
                float bright=smoothstep(threshold*.65,threshold*1.15,luminance);
                result+=float4(rgb*bright,log2(max(.005,luminance)));
            }
            return result*.25;
        }
        float Adapt(Vertex input):SV_Target {
            float average=exp2(pyramid.SampleLevel(linearClamp,float2(.5,.5),lastMip).a);
            // Compress the metering ratio smoothly instead of clipping most
            // dark scenes to the same multiplier, independent of weather.
            float ratio=sqrt(middleGray/max(.005,average));
            float target=1.+.35*(ratio-1.)/(ratio+1.);
            if(historyValid<.5)return target;
            return lerp(history.Load(int3(0,0,0)).r,target,adaptation);
        }
        float4 Manual(Vertex input):SV_Target{
            return float4(scene.Load(int3(input.position.xy,0)).rgb*sqrt(manualExposure),1.);
        }
        float4 Composite(Vertex input):SV_Target{
            float2 uv=input.uv;
            float3 bloom=0.;
            [unroll]for(int level=0;level<4;level++){
                float2 extent=pixel*exp2(level+1);
                float3 blurred=0.;
                [unroll]for(int i=-1;i<=1;i+=2)
                [unroll]for(int j=-1;j<=1;j+=2)
                    blurred+=pyramid.SampleLevel(linearClamp,uv+extent*float2(i,j),level).rgb;
                bloom+=blurred*(.017-.003*level);
            }
            float exposure=history.Load(int3(0,0,0)).r;
            float3 color=(LinearColor(uv)+bloom)*exposure;
            color=lerp(color,waterColor*waterColor,submerged)*(1.-darkness)*manualExposure;
            // Soft shoulder for overbright water, emissive meshes and additive particles.
            float3 excess=max(0.,color-.76);
            return float4(sqrt(min(color,.76)+.24*excess/(excess+.24)),1);
        }
        """;

    void CreatePostTargets(Texture2DDescription description)
    {
        if (fullScreen == null)
        {
            using var vertex = ShaderBytecode.Compile(
                PostSource,
                "Fullscreen",
                "vs_5_0",
                ShaderFlags.OptimizationLevel3
            );
            fullScreen = Own(shared, new VertexShader(device, vertex));
            PixelShader Compile(string entry)
            {
                using var code = ShaderBytecode.Compile(
                    PostSource,
                    entry,
                    "ps_5_0",
                    ShaderFlags.OptimizationLevel3
                );
                return Own(shared, new PixelShader(device, code));
            }
            reduceLight = Compile("Reduce");
            adaptLight = Compile("Adapt");
            finishLight = Compile("Composite");
            manualLight = Compile("Manual");
        }
        resolved = Own(targets, new Texture2D(device, description));
        outputTarget = Own(targets, new RenderTargetView(device, resolved));
        description.Width = Math.Max(1, width / 4);
        description.Height = Math.Max(1, height / 4);
        description.Format = Format.R16G16B16A16_Float;
        description.MipLevels = 0;
        description.OptionFlags = ResourceOptionFlags.GenerateMipMaps;
        var bright = Own(targets, new Texture2D(device, description));
        brightTarget = Own(targets, new RenderTargetView(device, bright));
        brightRead = Own(targets, new ShaderResourceView(device, bright));
        description.Width = description.Height = description.MipLevels = 1;
        description.Format = Format.R32_Float;
        description.OptionFlags = ResourceOptionFlags.None;
        for (int index = 0; index < 2; index++)
        {
            var meter = Own(targets, new Texture2D(device, description));
            exposureTargets[index] = Own(targets, new RenderTargetView(device, meter));
            exposureReads[index] = Own(targets, new ShaderResourceView(device, meter));
            ctx.ClearRenderTargetView(exposureTargets[index], new(1, 1, 1, 1));
        }
        previousWeather = null;
    }

    Texture2D ResolveScene(GpuView view)
    {
        var sky = view.SkyState!;
        float elapsed = view.SceneTime - previousTime;
        bool valid =
            ReferenceEquals(previousWeather, view.Model?.WeatherData)
            && previousWeather != null
            && elapsed > 0
            && elapsed < 1
            && view.SceneTime > 0;
        previousTime = view.SceneTime;
        previousWeather = view.Details ? view.Model?.WeatherData : null;
        var water = postWater;
        int columns = Math.Max(1, width / 4),
            rows = Math.Max(1, height / 4);
        ctx.PixelShader.SetConstantBuffer(
            0,
            Upload(
                "tone",
                [
                    1f / width,
                    1f / height,
                    sky.ExposureKey,
                    sky.BloomThreshold,
                    1 - MathF.Exp(-sky.AdaptationRate * Math.Max(0, elapsed)),
                    MathF.Floor(MathF.Log2(Math.Max(columns, rows))),
                    valid ? 1 : 0,
                    Math.Clamp(water.M14 * .04f, 0, .24f),
                    water.M21,
                    water.M22,
                    water.M23,
                    water.M24 * .6f,
                    view.Exposure,
                    0,
                    0,
                    0,
                ]
            )
        );
        // Reduce stores log luminance in A. Composite must also write A=1
        // into the new output texture before it is copied to the UI bitmap.
        State(false, false, WriteRgba);
        ctx.InputAssembler.InputLayout = null;
        ctx.VertexShader.Set(fullScreen);
        ctx.PixelShader.SetSampler(1, clamp);
        if (view.Details)
        {
            ctx.OutputMerger.SetTargets(brightTarget);
            ctx.PixelShader.SetShaderResource(0, sceneView);
            ctx.Rasterizer.SetViewport(0, 0, columns, rows);
            ctx.PixelShader.Set(reduceLight);
            ctx.Draw(3, 0);
            int next = 1 - historyIndex;
            ctx.OutputMerger.SetTargets(exposureTargets[next]);
            ctx.GenerateMips(brightRead);
            ctx.PixelShader.SetShaderResource(1, brightRead);
            ctx.PixelShader.SetShaderResource(2, exposureReads[historyIndex]);
            ctx.Rasterizer.SetViewport(0, 0, 1, 1);
            ctx.PixelShader.Set(adaptLight);
            ctx.Draw(3, 0);

            historyIndex = next;
        }
        ctx.OutputMerger.SetTargets(outputTarget);
        if (view.Details)
            ctx.PixelShader.SetShaderResource(2, exposureReads[historyIndex]);
        else
            ctx.PixelShader.SetShaderResource(0, sceneView);
        ctx.Rasterizer.SetViewport(0, 0, width, height);
        ctx.PixelShader.Set(view.Details ? finishLight : manualLight);
        ctx.Draw(3, 0);
        for (int slot = 0; slot < 3; slot++)
            ctx.PixelShader.SetShaderResource(slot, null);
        ctx.OutputMerger.SetTargets(depth, target);
        Restore();
        return resolved;
    }
}
