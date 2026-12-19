using SaintCoinach.Graphics.ShPk;
using System.Numerics;
using SharpDX.Direct3D11;
using SharpDX.D3DCompiler;
using SharpDX.DXGI;
using Buffer=SharpDX.Direct3D11.Buffer;

namespace Godbert;

sealed partial class DirectRenderer
{
    const int ShadowSize=1536;
    bool lightingReady;
    SamplerState wrap=null!,clamp=null!;
    VertexShader materialVs=null!;
    PixelShader depthPs=null!;
    ShaderResourceView shadowRead=null!,surfaceRead=null!,propertiesRead=null!,zRead=null!;
    DepthStencilView shadowDepth=null!,preDepth=null!;
    RenderTargetView shadowWrite=null!,surfaceWrite=null!,propertiesWrite=null!;
    readonly HashSet<byte[]> active=[];
    readonly Dictionary<byte[],PixelShader?> programs=[];
    readonly Buffer[] inputs=new Buffer[5];
    readonly float[] materialData=new float[1024],custom=new float[48];
    public int MaterialDraws {get;private set;}
    static readonly Lazy<(byte[],byte[])> LightingCode=new(()=>{
        using var vs=ShaderBytecode.Compile(ShaderSource,"MaterialVS","vs_5_0",ShaderFlags.OptimizationLevel3);
        using var ps=ShaderBytecode.Compile(ShaderSource,"DepthPS","ps_5_0",ShaderFlags.OptimizationLevel3);
        return (vs.Bytecode.Data,ps.Bytecode.Data);
    });
    void AllocateLighting()
    {
        if(materialVs==null)
        {
            var (vs,ps)=LightingCode.Value;
            materialVs=Own(shared,new VertexShader(device,vs));
            depthPs=Own(shared,new PixelShader(device,ps));
            var camera=new float[59*4];
            foreach(int row in new[]{3,55})for(int i=0;i<3;i++)camera[(row+i)*4+i]=1;
            var instance=new float[198*4];instance[3]=instance[19]=1;
            for(int i=7;i<=8;i++)instance[4*i]=instance[4*i+1]=instance[4*i+2]=1;
            float[][] data=[materialData,new float[4],camera,instance,custom];
            for(int i=0;i<inputs.Length;i++)inputs[i]=Own(shared,Buffer.Create(device,BindFlags.ConstantBuffer,data[i]));
        }
        Texture2D Texture(Format format,BindFlags flags,bool shadow=false)=>Own(targets,new Texture2D(device,new Texture2DDescription{
            Width=shadow?ShadowSize:width,Height=shadow?ShadowSize:height,Format=format,ArraySize=1,MipLevels=1,
            SampleDescription=new(1,0),BindFlags=flags}));
        RenderTargetView Color(out ShaderResourceView view,bool shadow=false)
        {
            var t=Texture(shadow?Format.R32_Float:Format.R8G8B8A8_UNorm,BindFlags.RenderTarget|BindFlags.ShaderResource,shadow);
            view=Own(targets,new ShaderResourceView(device,t));
            return Own(targets,new RenderTargetView(device,t));
        }
        shadowWrite=Color(out shadowRead,true);
        shadowDepth=Own(targets,new DepthStencilView(device,Texture(Format.D32_Float,BindFlags.DepthStencil,true)));
        surfaceWrite=Color(out surfaceRead);
        propertiesWrite=Color(out propertiesRead);
        var z=Texture(Format.R32_Typeless,BindFlags.DepthStencil|BindFlags.ShaderResource);
        preDepth=Own(targets,new DepthStencilView(device,z,new DepthStencilViewDescription{
            Format=Format.D32_Float,Dimension=DepthStencilViewDimension.Texture2D}));
        zRead=Own(targets,new ShaderResourceView(device,z,new ShaderResourceViewDescription{
            Format=Format.R32_Float,Dimension=SharpDX.Direct3D.ShaderResourceViewDimension.Texture2D,
            Texture2D=new ShaderResourceViewDescription.Texture2DResource{MipLevels=1}}));
        lightingReady=true;
    }
    PixelShader? Program(StudioMaterial.MaterialPass pass)
    {
        if(programs.TryGetValue(pass.Code,out var cached))return cached;
        programs[pass.Code]=null;
        try
        {
            using var code=new ShaderBytecode(pass.Code);
            if (pass.Constants.Length>materialData.Length*4 || !Dx11ShaderPack.SupportsGBuffer(code.Disassemble(),pass.Kind,pass.Inputs.Length)) return null;
            return programs[pass.Code]=Own(shared,new PixelShader(device,pass.Code));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){Settings.Log("SHPK G-buffer "+ex.Message);return null;}
    }
    void PrepareLighting(GpuView view,Scene model,ref Draw draw)
    {
        active.Clear();MaterialDraws=0;
        if(meshes.Count==0||!view.Details)return;
        if(!lightingReady)AllocateLighting();
        for(int i=10;i<=13;i++)ctx.PixelShader.SetShaderResource(i,null);
        var direction=Vector3.Normalize(new Vector3(MathF.Sin(draw.Angle),.85f,MathF.Cos(draw.Angle)));
        float radius=Math.Max(model.Diameter*.51f,.001f);
        draw.LightMatrix=Matrix4x4.CreateTranslation(-Vector3.Transform(model.Center,draw.Rotation))*
            Matrix4x4.CreateLookAt(Vector3.Zero,-direction,Vector3.UnitY)*Matrix4x4.CreateScale(1/radius,1/radius,-1/radius);
        var shadow=draw;
        shadow.Projection=draw.Rotation*draw.LightMatrix;
        State(true,true,-1);
        ctx.OutputMerger.SetTargets(shadowDepth,shadowWrite);
        ctx.ClearRenderTargetView(shadowWrite,new(1,1,1,1));
        ctx.ClearDepthStencilView(shadowDepth,DepthStencilClearFlags.Depth,1,0);
        ctx.Rasterizer.SetViewport(0,0,ShadowSize,ShadowSize);
        ctx.PixelShader.Set(depthPs);
        bool Visible(StudioMaterial? s)=>(view.HiddenMaterial==null||view.HiddenMaterial!=s?.Path)&&s?.SolidPass!=false;
        foreach(var (batch,buffer,_) in meshes)
        {
            var s=batch.Surface;
            if(!Visible(s))continue;
            shadow.Textured=s==null?0:1;
            shadow.Hair=s?.Strands==null?0:1;
            shadow.Alpha=s?.DepthCutoff??.46f;
            ctx.PixelShader.SetShaderResource(0,Map(s?.Strands??s?.Color));
            Submit(buffer,batch.Stride,0,batch.Vertices.Length/batch.Stride,shadow);
        }
        draw.Shadows=1;
        ctx.Rasterizer.SetViewport(0,0,width,height);
        State(true,true,-3); // The material pass also writes coverage into surface alpha.
        ctx.OutputMerger.SetTargets(preDepth,new RenderTargetView[]{null!,propertiesWrite,surfaceWrite});
        ctx.ClearDepthStencilView(preDepth,DepthStencilClearFlags.Depth,1,0);
        ctx.ClearRenderTargetView(surfaceWrite,new(0,0,0,0));
        ctx.ClearRenderTargetView(propertiesWrite,new(0,0,0,0));
        ctx.VertexShader.Set(materialVs);
        for(int i=0;i<5;i++)ctx.PixelShader.SetConstantBuffer(i,inputs[i]);
        for(int i=1;i<=5;i++)ctx.PixelShader.SetSampler(i,wrap);
        foreach(var (batch,buffer,_) in meshes)
        {
            var s=batch.Surface;
            if(s?.Native is not {} pass||!Visible(s)||Program(pass) is not {} shader)continue;
            var item=draw;
            item.Native=pass.Kind;
            item.Gain=new(s.HairGain,1);
            var second=s.Terrain?.Scale??Vector2.One;
            item.UvScale=new(s.PrimaryScale,second.X,second.Y);
            Array.Clear(materialData);
            System.Buffer.BlockCopy(pass.Constants,0,materialData,0,pass.Constants.Length);
            ctx.UpdateSubresource(materialData,inputs[0]);
            Array.Clear(custom);
            if(pass.Kind==1)
            {
                var a=pass.Tint*pass.Tint;var b=pass.Accent*pass.Accent;
                a.CopyTo(custom,8);b.CopyTo(custom,12);
            }
            else if(pass.Kind is 7 or 8)
            {
                Vector3.One.CopyTo(custom,0);
                pass.Tint.CopyTo(custom,16);pass.Accent.CopyTo(custom,20);
                Vector3.One.CopyTo(custom,24);
                custom[43]=1; // Neutral pupil exponent on newer clients.
            }
            ctx.UpdateSubresource(custom,inputs[4]);
            for(int i=0;i<pass.Inputs.Length;i++)
            {
                bool srgb=pass.Kind==2&&i==0;
                ctx.PixelShader.SetShaderResource(i,Map(pass.Inputs[i],true,srgb));
            }
            ctx.PixelShader.Set(shader);
            Submit(buffer,batch.Stride,0,batch.Vertices.Length/batch.Stride,item);
            active.Add(pass.Code);MaterialDraws++;
        }
        ctx.OutputMerger.SetTargets(depth,target);
        Restore();
        ctx.PixelShader.SetSampler(1,clamp);
        ctx.PixelShader.SetShaderResource(10,propertiesRead);
        ctx.PixelShader.SetShaderResource(11,surfaceRead);
        ctx.PixelShader.SetShaderResource(12,shadowRead);
        ctx.PixelShader.SetShaderResource(13,zRead);
        draw.Reflection=active.Count==0?0:radius*(view.Fx==null?1.9f:.24f)/(model.Diameter+2*Vector3.Distance(model.Focus,model.Center));
        draw.Gain.W=radius*2;
    }
}
