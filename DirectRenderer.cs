using SharpDX.Direct3D11;
using SharpDX.Direct3D;
using SharpDX.D3DCompiler;
using SharpDX.DXGI;
using System.Numerics;
using Buffer=SharpDX.Direct3D11.Buffer;
using Device=SharpDX.Direct3D11.Device;
using MapFlags=SharpDX.Direct3D11.MapFlags;
using Resource=SharpDX.Direct3D11.Resource;
namespace Godbert;

sealed partial class DirectRenderer:IDisposable
{
    readonly List<IDisposable> shared=[],targets=[],assets=[];
    static T Own<T>(List<IDisposable> group,T item) where T:IDisposable {group.Add(item);return item;}
    static void Clear(List<IDisposable> group)
    {
        for(int i=group.Count-1;i>=0;i--)group[i].Dispose();
        group.Clear();
    }
    public void Dispose(){stream?.Dispose();Clear(assets);Clear(targets);Clear(shared);}
    Device device=null!;
    DeviceContext ctx=null!;
    Buffer constants=null!,fullscreen=null!;
    InputLayout basic=null!,extended=null!;
    readonly Dictionary<(bool Test,bool Write,bool Equal),DepthStencilState> depths=[];
    readonly Dictionary<int,BlendState> blends=[];
    readonly Dictionary<(Pixels,bool,bool),ShaderResourceView> maps=[];
    readonly List<(GpuBatch Batch,Buffer Buffer,Vector3 Center)> meshes=[];
    GpuBatch[]? source;
    Effect? effect;
    Buffer? stream;
    int capacity;
    int width,height;
    Texture2D color=null!,readback=null!,copy=null!;
    RenderTargetView target=null!;
    DepthStencilView depth=null!;
    ShaderResourceView screen=null!,sceneView=null!;
    RenderTargetView screenTarget=null!;
    VertexShader mainVs=null!;
    PixelShader mainPs=null!;
    static readonly Lazy<(byte[] Vs,byte[] Ps)> Code=new(()=>{
        using var vs=ShaderBytecode.Compile(ShaderSource,"VS","vs_5_0",ShaderFlags.OptimizationLevel3);
        using var ps=ShaderBytecode.Compile(ShaderSource,"PS","ps_5_0",ShaderFlags.OptimizationLevel3);
        return (vs.Bytecode.Data,ps.Bytecode.Data);
    });
    public void Init()
    {
        device=Own(shared,new Device(DriverType.Hardware,DeviceCreationFlags.BgraSupport,FeatureLevel.Level_11_0));
        ctx=Own(shared,device.ImmediateContext);
        var (vs,ps)=Code.Value;
        ctx.VertexShader.Set(mainVs=Own(shared,new VertexShader(device,vs)));
        ctx.PixelShader.Set(mainPs=Own(shared,new PixelShader(device,ps)));
        InputLayout Layout(bool extra)=>Own(shared,new InputLayout(device,vs,[
            new("POSITION",0,Format.R32G32B32_Float,0,0),new("NORMAL",0,Format.R32G32B32_Float,12,0),
            new("TEXCOORD",0,Format.R32G32_Float,24,0),new("TEXCOORD",1,Format.R32G32_Float,32,0),
            new("TEXCOORD",2,Format.R32G32_Float,extra?40:0,0),new("COLOR",0,Format.R32G32B32A32_Float,extra?48:0,0)]));
        basic=Layout(false);extended=Layout(true);
        ctx.InputAssembler.PrimitiveTopology=PrimitiveTopology.TriangleList;
        constants=Own(shared,new Buffer(device,352,ResourceUsage.Default,BindFlags.ConstantBuffer,CpuAccessFlags.None,ResourceOptionFlags.None,0));
        fullscreen=Own(shared,Buffer.Create(device,BindFlags.VertexBuffer,GpuView.Fullscreen));
        ctx.VertexShader.SetConstantBuffer(0,constants);
        ctx.PixelShader.SetConstantBuffer(0,constants);
        var raster=RasterizerStateDescription.Default();
        raster.CullMode=CullMode.None;
        ctx.Rasterizer.State=Own(shared,new RasterizerState(device,raster));
        var sampler=SamplerStateDescription.Default();
        sampler.Filter=Filter.MinMagMipLinear;
        sampler.AddressU=sampler.AddressV=TextureAddressMode.Wrap;
        wrap=Own(shared,new SamplerState(device,sampler));
        ctx.PixelShader.SetSampler(0,wrap);
        sampler.AddressU=sampler.AddressV=TextureAddressMode.Clamp;
        clamp=Own(shared,new SamplerState(device,sampler));
        ctx.PixelShader.SetSampler(1,clamp);
    }
    void Resize(int w,int h)
    {
        if(w==width&&h==height)return;
        Clear(targets);width=w;height=h;
        var d=new Texture2DDescription{Width=w,Height=h,Format=Format.B8G8R8A8_UNorm,ArraySize=1,MipLevels=1,
            SampleDescription=new SampleDescription(1,0),BindFlags=BindFlags.RenderTarget|BindFlags.ShaderResource};
        color=Own(targets,new Texture2D(device,d));
        target=Own(targets,new RenderTargetView(device,color));
        sceneView=Own(targets,new ShaderResourceView(device,color));
        copy=Own(targets,new Texture2D(device,d));
        screenTarget=Own(targets,new RenderTargetView(device,copy));
        screen=Own(targets,new ShaderResourceView(device,copy));
        d.BindFlags=BindFlags.None;d.Usage=ResourceUsage.Staging;d.CpuAccessFlags=CpuAccessFlags.Read;
        readback=Own(targets,new Texture2D(device,d));
        d.Format=Format.D32_Float;d.Usage=ResourceUsage.Default;d.CpuAccessFlags=CpuAccessFlags.None;d.BindFlags=BindFlags.DepthStencil;
        depth=Own(targets,new DepthStencilView(device,Own(targets,new Texture2D(device,d))));
        lightingReady=false;
        ctx.OutputMerger.SetTargets(depth,target);
        ctx.Rasterizer.SetViewport(0,0,w,h);
    }
    unsafe ShaderResourceView? Map(Pixels? p,bool native=false,bool srgb=false)
    {
        if(p==null)return null;
        if(maps.TryGetValue((p,native,srgb),out var srv))return srv;
        var d=new Texture2DDescription{Width=p.Width,Height=p.Height,Format=srgb?Format.B8G8R8A8_UNorm_SRgb:native?Format.B8G8R8A8_UNorm:Format.R8G8B8A8_UNorm,
            ArraySize=1,MipLevels=0,SampleDescription=new SampleDescription(1,0),
            BindFlags=BindFlags.ShaderResource|BindFlags.RenderTarget,OptionFlags=ResourceOptionFlags.GenerateMipMaps};
        using var tex=new Texture2D(device,d);
        fixed(byte* b=p.Bgra)ctx.UpdateSubresource(new SharpDX.DataBox((nint)b,p.Width*4,0),tex);
        srv=Own(assets,new ShaderResourceView(device,tex));
        ctx.GenerateMips(srv);
        return maps[(p,native,srgb)]=srv;
    }
    void State(bool test,bool write,int blend,bool equal=false)
    {
        if(!depths.TryGetValue((test,write,equal),out var z))
        {
            var d=DepthStencilStateDescription.Default();
            d.IsDepthEnabled=test;d.DepthWriteMask=write?DepthWriteMask.All:DepthWriteMask.Zero;
            d.DepthComparison=equal?Comparison.Equal:Comparison.Less;
            z=depths[(test,write,equal)]=Own(shared,new DepthStencilState(device,d));
        }
        ctx.OutputMerger.SetDepthStencilState(z);
        if(!blends.TryGetValue(blend,out var b))
        {
            var d=BlendStateDescription.Default();
            ref var rt=ref d.RenderTarget[0];
            rt.IsBlendEnabled=blend>=0;
            rt.SourceBlend=blend switch{1=>BlendOption.DestinationColor,4=>BlendOption.One,_=>BlendOption.SourceAlpha};
            rt.DestinationBlend=blend switch{2 or 3=>BlendOption.One,4=>BlendOption.InverseSourceColor,_=>BlendOption.InverseSourceAlpha};
            if(blend==3)rt.BlendOperation=BlendOperation.ReverseSubtract;
            rt.RenderTargetWriteMask=blend==-2?0:blend==-3?ColorWriteMaskFlags.All:ColorWriteMaskFlags.Red|ColorWriteMaskFlags.Green|ColorWriteMaskFlags.Blue;
            b=blends[blend]=Own(shared,new BlendState(device,d));
        }
        ctx.OutputMerger.SetBlendState(b);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential,Size=352)]
    struct Draw
    {
        public Matrix4x4 Projection,Rotation;
        public float Hair,Terrain,Unlit,Alpha,Tiles;
        public Vector2 Scale0,Scale1,Scale2;
        public float Textured,Wire,Exposure,Angle,Cut,Transparent,Details,Particles,Premultiply,InvWidth,InvHeight,Warp,Blur,Split,Native,Shadows,Reflection;
        public Matrix4x4 LightMatrix;
        public Vector4 UvScale,Gain;
        public float ActorVisibility,HasSpec;

    }
    void Submit(Buffer vertices,int stride,int first,int count,Draw draw)
    {
        ctx.UpdateSubresource(ref draw,constants);
        ctx.InputAssembler.InputLayout=stride==16?extended:basic;
        ctx.InputAssembler.SetVertexBuffers(0,new VertexBufferBinding(vertices,stride*4,0));
        ctx.Draw(count,first);
    }
    void Snapshot(Effect fx)
    {
        ctx.PixelShader.SetShaderResource(0,null);
        if(!NativeCopy(fx.CopyShader))ctx.CopyResource(color,copy);
    }
    public unsafe void Render(GpuView v,Avalonia.Platform.ILockedFramebuffer frame,bool dirty)
    {
        int w=frame.Size.Width,h=frame.Size.Height;
        Resize(w,h);
        ctx.ClearRenderTargetView(target,new(.067f,.09f,.13f,1));
        ctx.ClearDepthStencilView(depth,DepthStencilClearFlags.Depth,1,0);
        if(source!=v.Batches||effect!=v.Fx)
        {
            Clear(assets);meshes.Clear();maps.Clear();
            source=v.Batches;effect=v.Fx;
            foreach(var batch in source)
            {
                var a=batch.Vertices;
                if(a.Length==0)continue;
                var center=batch.BlendCenter();
                meshes.Add((batch,Own(assets,Buffer.Create(device,BindFlags.VertexBuffer,a)),center));
            }
        }
        else if(dirty)
        {
            for(int i=0;i<meshes.Count;i++)
            {
                var mesh=meshes[i];
                ctx.UpdateSubresource(mesh.Batch.Vertices,mesh.Buffer);
                if(mesh.Batch.Surface?.Blend==true)meshes[i]=mesh with{Center=mesh.Batch.BlendCenter()};
            }
        }
        v.ParticleVertices=0;
        if(v.Model is {} model)
        {
            var pose=v.Pose;
            var rotation=Matrix4x4.CreateFromYawPitchRoll(pose.Yaw,pose.Pitch,0);
            var projection=v.Projection(model,w,h,rotation);
            var draw=new Draw{ActorVisibility=v.ActorVisibility,Projection=projection,Rotation=rotation,Wire=pose.Wire?1:0,Exposure=v.Exposure,
                Angle=v.LightAngle,Cut=v.Cut,InvWidth=1f/w,InvHeight=1f/h};
            PrepareLighting(v,model,ref draw);
            foreach(bool blend in new[]{false,true})
            {
                State(true,!blend,blend?0:-1);
                var ordered=blend?meshes.Where(x=>x.Batch.Surface?.Blend==true).OrderBy(x=>Vector3.Transform(x.Center,rotation).Z)
                    :meshes.Where(x=>x.Batch.Surface?.SolidPass!=false);
                foreach(var (batch,buffer,_) in ordered)
                {
                    var s=batch.Surface;
                    if(v.HiddenMaterial!=null&&s?.Path==v.HiddenMaterial)continue;
                    draw.ActorVisibility=batch.IsTarget?1:v.ActorVisibility;
                    draw.Native=!blend&&s?.Native is {} pass&&active.Contains(pass.Code)?pass.Kind:0;
                    draw.Hair=s?.Strands==null?0:Math.Max(.01f,s.Cutoff);
                    draw.Terrain=s?.Terrain==null?0:1;
                    draw.Unlit=s?.Unlit==true?1:0;
                    draw.Alpha=s?.DepthCutoff??.46f;
                    draw.Tiles=s?.Tiles.Length??0;
                    draw.Textured=s==null?0:1;draw.Transparent=blend?1:0;
                    draw.HasSpec=s?.Reflectance!=null?1:0;
                    ctx.PixelShader.SetShaderResource(6,Map(s?.Reflectance));
                    ctx.PixelShader.SetShaderResource(7,Map(s?.SecondReflectance));
                    draw.Details=v.Details&&s?.Detail!=null?1:0;
                    ctx.PixelShader.SetShaderResource(0,Map(s?.Strands??s?.Color));
                    ctx.PixelShader.SetShaderResource(1,Map(s?.Detail));
                    if(s?.Terrain is {} terrain)
                    {
                        ctx.PixelShader.SetShaderResource(2,Map(terrain.Color));
                        ctx.PixelShader.SetShaderResource(3,Map(terrain.Detail));
                    }
                    if(s?.Tiles.Length>0)
                    {
                        ctx.PixelShader.SetShaderResource(2,Map(s.TileWeights));
                        for(int i=0;i<s.Tiles.Length;i++)ctx.PixelShader.SetShaderResource(3+i,Map(s.Tiles[i].Detail));
                        draw.Scale0=s.Tiles[0].Scale;
                        draw.Scale1=s.Tiles.ElementAtOrDefault(1)?.Scale??Vector2.One;
                        draw.Scale2=s.Tiles.ElementAtOrDefault(2)?.Scale??Vector2.One;
                    }
                    bool native=!blend&&v.Cut==0&&s?.NativeHairDepth is {} code&&HairDepth(code,buffer,batch.Vertices.Length/batch.Stride,draw);
                    Submit(buffer,batch.Stride,0,batch.Vertices.Length/batch.Stride,draw);
                    if(native)State(true,true,-1);
                }
            }
            void Screen(int mode)
            {
                State(false,false,-1);
                var pass=draw;pass.Projection=Matrix4x4.Identity;pass.Particles=mode;
                ctx.PixelShader.SetShaderResource(0,screen);
                Submit(fullscreen,10,0,3,pass);
            }
            for(int i=-1;i<v.ExtraEffects.Length;i++)
            {
                var fx=i<0?effect:v.ExtraEffects[i].Effect;
                float time=v.FxTime-(i<0?0:v.ExtraEffects[i].Delay);
                if(fx==null||time<0||time>=fx.Duration)continue;
                fx.Build(time,rotation,i<0?v.Placement:v.ExtraEffects[i].Placement,v.ActorPose);
                v.ParticleVertices+=fx.Used/10;
                if(fx.ReferenceGrid&&model==fx.Stage)Screen(4);
                if(fx.Draws.Any(d=>d.Screen))Snapshot(fx);
                if(fx.Used>0)
                {
                    if(stream==null||capacity<fx.Used)
                    {
                        stream?.Dispose();
                        capacity=checked((int)BitOperations.RoundUpToPowerOf2((uint)fx.Used));
                        stream=new Buffer(device,capacity*4,ResourceUsage.Dynamic,BindFlags.VertexBuffer,CpuAccessFlags.Write,ResourceOptionFlags.None,0);
                    }
                    var mappedFx=ctx.MapSubresource(stream,0,MapMode.WriteDiscard,MapFlags.None);
                    try{fx.Stream[..fx.Used].CopyTo(new Span<float>((void*)mappedFx.DataPointer,fx.Used));}
                    finally{ctx.UnmapSubresource(stream,0);}
                    foreach(var d in fx.Draws)
                    {
                        State(d.Depth,d.Write,d.Screen?0:d.Mode&7);
                        draw.Particles=d.Screen?2:1;draw.Premultiply=d.Mode is 1 or 4 or 9 or 12?1:0;
                        draw.Scale0=new(d.WrapU+4*d.WrapV,d.SecondU+4*d.SecondV);
                        draw.Scale1=d.Ratio;draw.Scale2=d.Bias;
                        draw.Tiles=d.Second==null?0:d.Combine+1;draw.Terrain=d.AlphaMode;
                        ctx.PixelShader.SetShaderResource(2,Map(d.Second));
                        draw.Warp=d.Distortion==null?0:d.Power;
                        ctx.PixelShader.SetShaderResource(0,d.Screen?screen:Map(d.Texture));
                        ctx.PixelShader.SetShaderResource(1,Map(d.Distortion));
                        Submit(stream,10,d.First,d.Count,draw);
                    }
                }
                if(fx.HasFilters){(draw.Blur,draw.Split)=fx.FilterAt(time);Snapshot(fx);Screen(3);}
            }
        }
        ctx.CopyResource(color,readback);
        var mapped=ctx.MapSubresource(readback,0,MapMode.Read,MapFlags.None);
        try
        {
            for(int y=0;y<h;y++)System.Buffer.MemoryCopy((void*)(mapped.DataPointer+y*mapped.RowPitch),
                (void*)(frame.Address+y*frame.RowBytes),frame.RowBytes,w*4);
        }
        finally{ctx.UnmapSubresource(readback,0);}
    }
}
