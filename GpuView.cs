using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using System.Numerics;

namespace Godbert;

// Group by material so an untextured territory needs only a few draw calls.
sealed record GpuBatch(float[] Vertices, StudioMaterial? Surface)
{
    public bool IsTarget {get;init;}
    public int Stride=>Surface?.ExtraUV==true?16:10;
    public Vector3 BlendCenter()
    {
        if(Surface?.Blend!=true||Vertices.Length==0)return default;
        var center=Vector3.Zero;
        int stride=Stride;
        for(int i=0;i<Vertices.Length;i+=stride)
            center+=new Vector3(Vertices[i],Vertices[i+1],Vertices[i+2]);
        return center/(Vertices.Length/stride);
    }
    public static GpuBatch[] Prepare(Scene scene, CancellationToken ct)
    {
        var result = new List<GpuBatch>();
        foreach (var group in scene.Parts.GroupBy(p => p.Surface))
        {
            int remaining = group.Sum(p => p.Indices.Length);
            float[] data = [];
            int cursor = 0;
            foreach (var mesh in group)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < mesh.Indices.Length; i += 3)
                {
                    if (cursor == data.Length)
                    {
                        ct.ThrowIfCancellationRequested();
                        data = new float[Math.Min(remaining, 196608) * (group.Key?.ExtraUV==true?16:10)];
                        result.Add(new(data, group.Key));
                        cursor = 0;
                    }
                    var a = mesh.Positions[mesh.Indices[i]];
                    var face = Vector3.Cross(mesh.Positions[mesh.Indices[i+1]] - a, mesh.Positions[mesh.Indices[i+2]] - a);
                    face = face.LengthSquared() > 1e-18f ? Vector3.Normalize(face) : Vector3.UnitY;
                    for (int j = 0; j < 3; j++)
                    {
                        int k = mesh.Indices[i+j];
                        var p = mesh.Positions[k];
                        var n = mesh.Normals[k];
                        if (!(n.LengthSquared() > 0)) n = face;
                        data[cursor++] = p.X; data[cursor++] = p.Y; data[cursor++] = p.Z;
                        data[cursor++] = n.X; data[cursor++] = n.Y; data[cursor++] = n.Z;
                        var scale=group.Key?.PrimaryScale??Vector2.One;
                        data[cursor++] = mesh.UV[k].X*scale.X; data[cursor++] = (1 - mesh.UV[k].Y)*scale.Y;
                        data[cursor++] = j == 0 ? 1 : 0; data[cursor++] = j == 1 ? 1 : 0;
                        if(group.Key?.ExtraUV==true)
                        {
                            var st=mesh.SecondaryUV![k];var col=mesh.VertexColor![k];var gain=group.Key.HairGain;
                            if(group.Key.Terrain is {} terrain){st*=terrain.Scale;gain=terrain.Gain;col.X=col.Y=col.Z=1;}
                            data[cursor++]=st.X;data[cursor++]=st.Y;
                            data[cursor++]=MathF.Sqrt(col.X)*gain.X;data[cursor++]=MathF.Sqrt(col.Y)*gain.Y;
                            data[cursor++]=MathF.Sqrt(col.Z)*gain.Z;data[cursor++]=group.Key.Strands!=null?float.Lerp(col.W,1,group.Key.VertexAlpha):col.W;
                        }
                    }
                    remaining -= 3;
                }
            }
        }
        return result.ToArray();
    }
}

sealed partial class GpuView : Panel
{
    const int Texture2D = 0x0DE1, ArrayBuffer = 0x8892, Rgba = 0x1908;
    const string Vertex = """
        attribute vec3 position;
        attribute vec3 normal;
        attribute vec2 uv;
        attribute vec2 edge;
        attribute vec2 strand;
        attribute vec4 tint;
        varying vec2 S;
        varying vec4 C;
        uniform mat4 projection;
        uniform mat4 rotation;
        varying vec4 fxColor;
        varying vec3 N;
        varying vec3 P;
        varying vec2 T;
        varying vec3 B;
        void main() {
            gl_Position = projection * vec4(position,1.0);
            fxColor=vec4(normal,edge.x);
            N = mat3(rotation) * normal;
            P = mat3(rotation) * position;
            T = uv; S = strand; C = tint;
            B = vec3(edge,1.0-edge.x-edge.y);
        }
        """;
    const string Fragment = """
        #ifdef GL_ES
        #ifdef GL_OES_standard_derivatives
        #extension GL_OES_standard_derivatives : enable
        #endif
        precision highp float;
        #endif
        varying vec4 fxColor;
        varying vec3 N;
        varying vec3 P;
        varying vec2 T;
        varying vec3 B;
        varying vec2 S;
        varying vec4 C;
        uniform float hairCut;
        uniform float terrain;
        uniform float unlit;
        uniform float alphaLimit;
        uniform float tileCount;
        uniform sampler2D spec0;
        uniform sampler2D spec1;
        uniform float hasSpec;
        uniform sampler2D layer0;
        uniform sampler2D layer1;
        uniform sampler2D layer2;
        uniform sampler2D layer3;
        uniform float tx0;
        uniform float ty0;
        uniform float tx1;
        uniform float ty1;
        uniform float tx2;
        uniform float ty2;
        uniform sampler2D albedo;
        uniform float textured;
        uniform float wire;
        uniform float actorVisibility;
        uniform float exposure;
        uniform float lightAngle;
        uniform float cut;
        uniform float transparent;
        uniform float useDetail;
        uniform sampler2D detail;
        uniform float particles;
        uniform float premultiply;
        uniform float invWidth;
        uniform float invHeight;
        uniform float warp;
        uniform float blur;
        uniform float split;
        float addressUV(float u,float mode){
            if(mode<.5)return u;
            if(mode<1.5)return clamp(u,.0005,.9995);
            return clamp(1.-abs(fract(u*.5)*2.-1.),.0005,.9995);
        }
        vec2 addressPair(vec2 uv,float mode){
            float v=floor(mode/4.);
            return vec2(addressUV(uv.x,mode-4.*v),addressUV(uv.y,v));
        }
        void main() {
            if(particles>.5){
                vec2 screen=gl_FragCoord.xy*vec2(invWidth,invHeight);
                if(particles>3.5){
                    vec2 cell=abs(fract(gl_FragCoord.xy/32.)-.5);
                    float grid=smoothstep(.45,.5,max(cell.x,cell.y));
                    gl_FragColor=vec4(mix(vec3(.067,.09,.13),vec3(.26,.42,.58),grid),1.);
                    return;
                }
                if(particles>2.5){
                    vec2 axis=screen-.5;
                    float falloff=smoothstep(.0,.5,length(axis));
                    vec2 shift=axis*split*falloff;
                    vec3 sum=vec3(0.);
                    for(int i=0;i<8;i++){
                        vec2 p=screen-axis*blur*falloff*float(i)/7.;
                        sum+=vec3(texture2D(albedo,p+shift).r,texture2D(albedo,p).g,texture2D(albedo,p-shift).b);
                    }
                    gl_FragColor=vec4(sum/8.,1.);
                    return;
                }
                vec2 offset=vec2(0.);
                if(warp!=0.)offset=(texture2D(detail,T).bg*2.-1.)*warp;
                vec4 c=particles>1.5?vec4(texture2D(albedo,screen+offset).rgb,1.):texture2D(albedo,addressPair(T+offset,tx0)).bgra;
                if(tileCount>.5){
                    vec4 b=texture2D(layer0,addressPair(T*vec2(tx1,ty1)+vec2(tx2,ty2)+offset,ty0)).bgra;
                    if(tileCount<1.5)c.rgb*=b.rgb;
                    else if(tileCount<2.5)c.rgb+=b.rgb;
                    else if(tileCount<3.5)c.rgb-=b.rgb;
                    else if(tileCount<4.5)c.rgb=max(c.rgb,b.rgb);
                    else c.rgb=min(c.rgb,b.rgb);
                    if(terrain<.5)c.a*=b.a;
                    else if(terrain<1.5)c.a=max(c.a,b.a);
                    else if(terrain<2.5)c.a=min(c.a,b.a);
                    // None preserves the previous layer's alpha.
                }
                if(particles>1.5)c.a*=fxColor.a;
                else c*=fxColor;
                if(c.a<.005)discard;
                if(premultiply>.5)c.rgb*=clamp(c.a,0.,1.);
                gl_FragColor=clamp(c,0.,1.);
                return;
            }
            vec4 surface = textured > 0.5 ? texture2D(albedo,T).bgra : vec4(.69,.68,.66,1.);
            if(hairCut>0.) {
                surface=texture2D(albedo,S).bgra*C;
                surface.rgb*=texture2D(detail,T).a;
            }
            vec3 n = normalize(N);
            float rough = .62;
            vec4 response=hasSpec>.5?texture2D(spec0,T).bgra:vec4(.45,.45,.45,0.);
            float glow = 0.;
            vec4 map = texture2D(detail,T).bgra;
            if(terrain>.5) {
                vec4 other = texture2D(layer1,S).bgra;
                float factor=clamp(mix(map.a,other.a,.5)+1.-2.*C.a,0.,1.);
                surface.rgb=mix(surface.rgb,texture2D(layer0,S).bgr*C.rgb,factor);
                map=mix(map,other,factor);
                if(hasSpec>.5)response=mix(response,texture2D(spec1,S).bgra,factor);
                map.a=0.;
            }
            if (useDetail > .5) {
                if(tileCount>.5) {
                    vec3 weights=texture2D(layer0,T).bgr;
                    vec3 tile=vec3(0.);
                    tile+=weights.x*(texture2D(layer1,S*vec2(tx0,ty0)).bgr-.5);
                    if(tileCount>1.5)tile+=weights.y*(texture2D(layer2,S*vec2(tx1,ty1)).bgr-.5);
                    if(tileCount>2.5)tile+=weights.z*(texture2D(layer3,S*vec2(tx2,ty2)).bgr-.5);
                    map.rg=clamp(map.rg+tile.rg*.55,0.,1.);
                    map.b=clamp(map.b+tile.b*.55,.12,1.);
                }
                rough = clamp(map.b,.12,1.);
                glow = hairCut>0.?0.:map.a;
                #if !defined(GL_ES) || defined(GL_OES_standard_derivatives) || __VERSION__ >= 300
                vec3 dx = dFdx(P), dy = dFdy(P);
                vec2 u = dFdx(T), v = dFdy(T);
                vec3 t = dx*v.y-dy*u.y;
                vec3 b = dy*u.x-dx*v.x;
                float handed = sign(u.x*v.y-v.x*u.y);
                if (length(t)>1.e-10 && length(b)>1.e-10) {
                    vec2 xy = map.rg*2.-1.;
                    n=normalize(n*sqrt(max(.06,1.-dot(xy,xy))) + .78*handed*(normalize(t)*xy.x+normalize(b)*xy.y));
                }
                #endif
            }
            if(actorVisibility<1.&&fract(52.982*fract(dot(floor(gl_FragCoord.xy),vec2(.06711056,.00583715))))>=actorVisibility)discard;
            if (gl_FragCoord.z<cut || surface.a<(transparent>.5?(hairCut>0.?.12:.015):alphaLimit)) discard;
            if (n.z < 0.0) n = -n;
            vec3 key=normalize(vec3(sin(lightAngle),.85,cos(lightAngle)));
            vec3 fill=normalize(vec3(-key.x,.15,.48));
            vec3 ambient=mix(vec3(.17,.14,.12),vec3(.36,.38,.41),n.y*.5+.5);
            vec3 light=ambient+vec3(1.04,.98,.93)*max(dot(n,key),0.)+.27*max(dot(n,fill),0.);
            vec3 baseColor=pow(surface.rgb,vec3(2.2,2.2,2.2));
            vec3 strength=response.rgb*mix(vec3(1.,1.,1.),baseColor*3.,response.a);
            float smoothness=1.-rough;
            float gloss=smoothness*smoothness;
            vec3 halfDir=normalize(key+vec3(0.,0.,1.));
            float spec=pow(max(dot(n,halfDir),0.),mix(10.,180.,gloss));
            float rim=pow(1.-clamp(n.z,0.,1.),4.);
            vec3 c=baseColor*(light+glow)+strength*(.009*rim+(.007+.15*gloss)*spec);
            if(hairCut>0.) {
                float sheen=pow(max(dot(n,halfDir),0.),mix(65.,14.,rough));
                c=baseColor*light+strength*(.01*rim+.055*sheen);
            }
            if(unlit>.5)c=pow(surface.rgb,vec3(2.2));
            c*=exposure;
            c=pow(c/(1.+.26*c),vec3(1./2.2));
            if (wire > 0.5) c = mix(vec3(0.35,0.95,0.86),c*0.28,smoothstep(0.012,0.034,min(B.x,min(B.y,B.z))));
            gl_FragColor = vec4(c,transparent>.5?surface.a:1.);
        }
        """;
    readonly List<(int Buffer, int Count, int Texture,int Detail,bool Blend,Vector3 Center,string? Material,float HairCut,StudioMaterial? Surface,int[] Layers,bool Target,int Spec0,int Spec1)> draws = [];
    readonly Dictionary<Pixels,int> textures = [];
    int program;
    public int DepthBits { get; private set; }
    int depth, depthW, depthH;
    unsafe void EnsureDepth(GlInterface gl, int w, int h)
    {
        var get = (delegate* unmanaged[Stdcall]<int,int*,void>)gl.GetProcAddress("glGetIntegerv");
        if (get == null) throw new InvalidOperationException("Missing glGetIntegerv");
        int bits = 0;
        get(0x0D56,&bits);
        if (bits == 0 || depth != 0 && (w != depthW || h != depthH))
        {
            if (depth == 0) depth = gl.GenRenderbuffer();
            gl.BindRenderbuffer(0x8D41,depth);
            gl.RenderbufferStorage(0x8D41,0x81A5,w,h);
            gl.FramebufferRenderbuffer(0x8D40,0x8D00,0x8D41,depth);
            gl.BindRenderbuffer(0x8D41,0);
            depthW=w; depthH=h;
            get(0x0D56,&bits);
        }
        if (bits == 0 || gl.CheckFramebufferStatus(0x8D40) != 0x8CD5)
            throw new InvalidOperationException("Depth buffer unavailable");
        DepthBits = bits;
    }
    Scene? loaded;
    public void RefreshVertices(Scene? target=null)
    {
        int batch=0;
        void Update(Scene scene,bool facingCaster)
        {
            int cursor=0;
            foreach(var group in scene.Parts.GroupBy(p=>p.Surface))
                foreach(var part in group)
                    foreach(int k in part.Indices)
                    {
                        var vertices=Batches[batch].Vertices;
                        var p=part.Positions[k];var n=part.Normals[k];
                        if(facingCaster){p=new(-p.X,p.Y,TargetSpan-p.Z);n=new(-n.X,n.Y,-n.Z);}
                        vertices[cursor]=p.X;vertices[cursor+1]=p.Y;vertices[cursor+2]=p.Z;
                        vertices[cursor+3]=n.X;vertices[cursor+4]=n.Y;vertices[cursor+5]=n.Z;
                        cursor+=Batches[batch].Stride;
                        if(cursor==vertices.Length){cursor=0;batch++;}
                    }
        }
        Update(Model!,false);
        if(target!=null)Update(target,true);
        dirty=true;
        RequestNextFrameRendering();
    }
    bool dirty;
    public Effect? Fx;
    GpuBatch[]? loadedBatches;
    public float TargetSpan,TargetSize;
    internal Matrix4x4 Projection(Scene model,int w,int h,Matrix4x4 rotation)
    {
        float distance=Fx==null?0:TargetSpan;
        var center=model.Focus+Vector3.UnitZ*(distance*.5f);
        float frame=Math.Max(model.FrameSize,TargetSize)+distance*Math.Min(1f,(float)h/w);
        float size=1.76f*Math.Min(w,h)*Pose.Zoom/frame;
        float depth=model.Diameter+TargetSize+2*Vector3.Distance(model.Focus,model.Center)+distance;
        return Matrix4x4.CreateTranslation(-center)*rotation*
            Matrix4x4.CreateScale(size/w,size/h,(Fx==null?-1.9f:-.24f)/depth)*
            Matrix4x4.CreateTranslation(2*Pose.X,-2*Pose.Y,0);
    }
    public float ActorVisibility=1;
    public float FxTime;
    public EffectPlacement? Placement;
    public EffectPose? ActorPose;
    public (Effect Effect,float Delay,EffectPlacement? Placement)[] ExtraEffects=[];
    Effect? loadedFx;
    int particleBuffer,screenTexture;
    // One triangle across the viewport, with the same stride as the mesh stream.
    internal static readonly float[] Fullscreen=[-1,-1,0,0,0,0,0,0,0,0, 3,-1,0,0,0,0,0,0,0,0, -1,3,0,0,0,0,0,0,0,0];
    unsafe void ScreenPass(GlInterface gl,int mode)
    {
        var identity=Matrix4x4.Identity;
        gl.UniformMatrix4fv(gl.GetUniformLocationString(program,"projection"),1,false,&identity);
        gl.Uniform1f(gl.GetUniformLocationString(program,"particles"),mode);
        gl.Disable(0x0B71);gl.DepthMask(0);gl.Disable(0x0BE2);
        fixed(float* v=Fullscreen)gl.BufferData(ArrayBuffer,Fullscreen.Length*4,(nint)v,0x88E0);
        gl.DrawArrays(4,0,3);
    }
    unsafe void CopyScene(GlInterface gl,int w,int h)
    {
        var copy=(delegate* unmanaged[Stdcall]<int,int,int,int,int,int,int,int,void>)gl.GetProcAddress("glCopyTexImage2D");
        if(copy==null)throw new NotSupportedException("Framebuffer copy unavailable");
        gl.ActiveTexture(0x84C0);
        if(screenTexture==0)
        {
            screenTexture=gl.GenTexture();
            gl.BindTexture(Texture2D,screenTexture);
            gl.TexParameteri(Texture2D,0x2801,0x2601);
            gl.TexParameteri(Texture2D,0x2800,0x2601);
            gl.TexParameteri(Texture2D,0x2802,0x812F);
            gl.TexParameteri(Texture2D,0x2803,0x812F);
        }
        gl.BindTexture(Texture2D,screenTexture);
        copy(Texture2D,0,Rgba,0,0,w,h,0);
    }
    public int ParticleVertices {get;internal set;}
    public Scene? Model;
    public GpuBatch[] Batches = [];
    public Camera Pose;
    public float Exposure = 1,LightAngle=-.65f,Cut;
    public bool Details=true;
    public string? HiddenMaterial;
    public Action<string>? Ready, Failed;
    public bool Active => dx!=null || program != 0 && Failure == null;
    public string? Failure;
    TaskCompletionSource<Pixels>? capture;
    public Task<Pixels> Capture()
    {
        capture ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        RequestNextFrameRendering();
        return capture.Task;
    }
    void Fail(Exception ex)
    {
        Failure = ex.Message;
        capture?.TrySetException(ex); capture = null;
        Dispatcher.UIThread.Post(() => Failed?.Invoke(ex.Message));
    }
    void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            int vs = gl.CreateShader(0x8B31), fs = gl.CreateShader(0x8B30);
            try
            {
                void Check(string? error) { if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(error); }
                Check(gl.CompileShaderAndGetError(vs, Vertex));
                Check(gl.CompileShaderAndGetError(fs, Fragment));
                program = gl.CreateProgram();
                gl.AttachShader(program, vs); gl.AttachShader(program, fs);
                string[] names = ["position","normal","uv","edge","strand","tint"];
                for (int i = 0; i < names.Length; i++) gl.BindAttribLocationString(program,i,names[i]);
                Check(gl.LinkProgramAndGetError(program));
            }
            finally { gl.DeleteShader(vs); gl.DeleteShader(fs); }
            Failure = null;
            Ready?.Invoke(gl.Renderer ?? "OpenGL");
        }
        catch (Exception e) { Fail(e); }
    }
    void Release(GlInterface gl)
    {
        if(screenTexture!=0)gl.DeleteTexture(screenTexture);
        if(particleBuffer!=0)gl.DeleteBuffer(particleBuffer);
        foreach (var d in draws) gl.DeleteBuffer(d.Buffer);
        foreach (var t in textures.Values) gl.DeleteTexture(t);
        draws.Clear(); textures.Clear(); loaded = null; loadedFx=null;loadedBatches=null; particleBuffer=screenTexture=0;
    }
    void OnOpenGlDeinit(GlInterface gl)
    {
        Release(gl);
        if (depth != 0) gl.DeleteRenderbuffer(depth);
        depth = 0;
        if (program != 0) gl.DeleteProgram(program);
        program = 0;
        capture?.TrySetCanceled(); capture = null;
    }
    void OnOpenGlLost()
    {
        draws.Clear(); textures.Clear(); loaded = null; loadedFx=null;loadedBatches=null; particleBuffer=screenTexture=0; depth = program = 0;
        Fail(new InvalidOperationException("Graphics context lost"));
    }
    unsafe int Upload(GlInterface gl, Pixels? p)
    {
        if (p == null) return 0;
        if (textures.TryGetValue(p, out var id)) return id;
        textures[p] = id = gl.GenTexture();
        gl.BindTexture(Texture2D,id);
        gl.TexParameteri(Texture2D,0x2801,0x2601);
        gl.TexParameteri(Texture2D,0x2800,0x2601);
        gl.TexParameteri(Texture2D,0x2802,0x2901);
        gl.TexParameteri(Texture2D,0x2803,0x2901);
        fixed (byte* b = p.Bgra) gl.TexImage2D(Texture2D,0,Rgba,p.Width,p.Height,0,Rgba,0x1401,(nint)b);
        var mip=(delegate* unmanaged[Stdcall]<int,void>)gl.GetProcAddress("glGenerateMipmap");
        if(mip!=null && BitOperations.IsPow2(p.Width) && BitOperations.IsPow2(p.Height))
        {
            mip(Texture2D);
            gl.TexParameteri(Texture2D,0x2801,0x2703);
        }
        return id;
    }
    unsafe void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (Failure != null || program == 0) return;
        try
        {
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            int w = Math.Max(1,(int)Math.Round(Bounds.Width*scale)), h = Math.Max(1,(int)Math.Round(Bounds.Height*scale));
            gl.BindFramebuffer(0x8D40,fb);
            EnsureDepth(gl,w,h);
            gl.Viewport(0,0,w,h);
            gl.Enable(0x0B71); gl.DepthMask(1); gl.DepthFunc(0x0201);
            gl.Disable(0x0BE2); gl.Disable(0x0B44);
            gl.ClearDepth(1); gl.ClearColor(.067f,.09f,.13f,1); gl.Clear(0x4100);
            if (Model is not { } model) return;
            gl.ActiveTexture(0x84C0);
            if (loaded != model || loadedFx!=Fx || loadedBatches!=Batches)
            {
                Release(gl);
                foreach (var batch in Batches)
                {
                    int texture = Upload(gl,batch.Surface?.Strands??batch.Surface?.Color);
                    int detail=Upload(gl,batch.Surface?.Detail);
                    var center=batch.BlendCenter();
                    int buffer = gl.GenBuffer();
                    var surface=batch.Surface;
                    int[] layers=surface?.Terrain is {} terrain?[Upload(gl,terrain.Color),Upload(gl,terrain.Detail)]:
                        surface?.Tiles.Length>0?[Upload(gl,surface.TileWeights),..surface.Tiles.Select(t=>Upload(gl,t.Detail))]:[];
                    draws.Add((buffer,batch.Vertices.Length/batch.Stride,texture,detail,batch.Surface?.Blend==true,center,batch.Surface?.Path,batch.Surface?.Strands==null?0:Math.Max(.01f,batch.Surface.Cutoff),surface,layers,batch.IsTarget,Upload(gl,surface?.Reflectance),Upload(gl,surface?.SecondReflectance)));
                    gl.BindBuffer(ArrayBuffer,buffer);
                    fixed (float* v = batch.Vertices) gl.BufferData(ArrayBuffer,batch.Vertices.Length*4,(nint)v,0x88E4);
                }
                loaded = model;loadedFx=Fx;loadedBatches=Batches;
                dirty=false;
            }
            if(dirty)
            {
                for(int i=0;i<draws.Count;i++)
                {
                    gl.BindBuffer(ArrayBuffer,draws[i].Buffer);
                    var data=Batches[i].Vertices;
                    if(draws[i].Blend)draws[i]=draws[i] with{Center=Batches[i].BlendCenter()};
                    fixed(float* v=data) gl.BufferData(ArrayBuffer,data.Length*4,(nint)v,0x88E0);
                }
                dirty=false;
            }
            gl.UseProgram(program);
            int Loc(string name) => gl.GetUniformLocationString(program,name);
            var rotation = Matrix4x4.CreateFromYawPitchRoll(Pose.Yaw,Pose.Pitch,0);
            var projection=Projection(model,w,h,rotation);
            gl.UniformMatrix4fv(Loc("projection"),1,false,&projection);
            gl.UniformMatrix4fv(Loc("rotation"),1,false,&rotation);
            gl.Uniform1f(Loc("wire"),Pose.Wire ? 1 : 0);

            gl.Uniform1f(Loc("exposure"),Exposure);
            gl.Uniform1i(Loc("spec0"),6);
            gl.Uniform1i(Loc("spec1"),7);
            gl.Uniform1i(Loc("albedo"),0);
            gl.Uniform1i(Loc("detail"),1);
            for(int unit=0;unit<4;unit++)gl.Uniform1i(Loc("layer"+unit),unit+2);
            int terrainFlag=Loc("terrain"),tileCount=Loc("tileCount"),alphaLimit=Loc("alphaLimit"),unlit=Loc("unlit");
            gl.Uniform1f(Loc("lightAngle"),LightAngle);
            gl.Uniform1f(Loc("cut"),Cut);
            int hairCut=Loc("hairCut");
            int use = Loc("textured"),normal=Loc("useDetail"),alpha=Loc("transparent");
            for (int i=0;i<6;i++) gl.EnableVertexAttribArray(i);
            gl.Uniform1f(Loc("particles"),0);
            var ordering=rotation;
            bool blending=false;
            var solidDepth=draws.Where(d=>d.Blend&&d.Surface?.SolidPass==true)
                .Select(d=>d with {Blend=false});
            foreach (var d in draws.Where(d=>!d.Blend).Concat(solidDepth)
                .Concat(draws.Where(d=>d.Blend).OrderBy(d=>Vector3.Transform(d.Center,ordering).Z)))
            {
                if(HiddenMaterial!=null&&d.Material==HiddenMaterial)continue;
                if(d.Blend&&!blending)
                {
                    var blend=(delegate* unmanaged[Stdcall]<int,int,void>)gl.GetProcAddress("glBlendFunc");
                    if(blend!=null)
                    {
                        blend(0x0302,0x0303);
                        gl.Enable(0x0BE2);gl.DepthMask(0);blending=true;
                    }
                }
                gl.Uniform1f(Loc("actorVisibility"),d.Target?1:ActorVisibility);
                gl.Uniform1f(Loc("hasSpec"),d.Spec0==0?0:1);
                gl.ActiveTexture(0x84C6);gl.BindTexture(Texture2D,d.Spec0);
                gl.ActiveTexture(0x84C7);gl.BindTexture(Texture2D,d.Spec1);
                gl.Uniform1f(alpha,blending?1:0);
                gl.ActiveTexture(0x84C1);
                gl.BindTexture(Texture2D,d.Detail);
                gl.Uniform1f(normal,Details&&d.Detail!=0?1:0);
                gl.ActiveTexture(0x84C0);
                gl.BindTexture(Texture2D,d.Texture);
                gl.Uniform1f(use,d.Texture == 0 ? 0 : 1);
                gl.BindBuffer(ArrayBuffer,d.Buffer);
                gl.Uniform1f(hairCut,d.HairCut);
                var material=d.Surface;
                int stride=material?.ExtraUV==true?64:40;
                gl.Uniform1f(terrainFlag,material?.Terrain==null?0:1);
                gl.Uniform1f(tileCount,material?.Tiles.Length??0);
                gl.Uniform1f(alphaLimit,material?.DepthCutoff??.46f);
                gl.Uniform1f(unlit,material?.Unlit==true?1:0);
                for(int j=0;j<d.Layers.Length;j++)
                {
                    gl.ActiveTexture(0x84C2+j);
                    gl.BindTexture(Texture2D,d.Layers[j]);
                    if(j>0&&material?.Tiles.Length>=j)
                    {
                        var tileScale=material.Tiles[j-1].Scale;
                        gl.Uniform1f(Loc("tx"+(j-1)),tileScale.X);
                        gl.Uniform1f(Loc("ty"+(j-1)),tileScale.Y);
                    }
                }
                if(d.Layers.Length>0)gl.ActiveTexture(0x84C0);
                gl.VertexAttribPointer(0,3,0x1406,0,stride,0);
                gl.VertexAttribPointer(1,3,0x1406,0,stride,12);
                gl.VertexAttribPointer(2,2,0x1406,0,stride,24);
                gl.VertexAttribPointer(3,2,0x1406,0,stride,32);
                gl.VertexAttribPointer(4,2,0x1406,0,stride,stride==64?40:0);
                gl.VertexAttribPointer(5,4,0x1406,0,stride,stride==64?48:0);
                gl.DrawArrays(4,0,d.Count);
            }
            ParticleVertices=0;
            for(int layer=-1;layer<ExtraEffects.Length;layer++)
            {
                var fx=layer<0?loadedFx:ExtraEffects[layer].Effect;
                float time=FxTime-(layer<0?0:ExtraEffects[layer].Delay);
                if(fx==null || time<0 || time>=fx.Duration)continue;
                fx.Build(time,rotation,layer<0?Placement:ExtraEffects[layer].Placement,ActorPose);
                ParticleVertices+=fx.Used/10;
                if(particleBuffer==0)particleBuffer=gl.GenBuffer();
                gl.BindBuffer(ArrayBuffer,particleBuffer);

                gl.VertexAttribPointer(0,3,0x1406,0,40,0);
                gl.VertexAttribPointer(1,3,0x1406,0,40,12);
                gl.VertexAttribPointer(2,2,0x1406,0,40,24);
                gl.VertexAttribPointer(3,2,0x1406,0,40,32);
                gl.VertexAttribPointer(4,2,0x1406,0,40,0);
                gl.VertexAttribPointer(5,4,0x1406,0,40,0);
                gl.Uniform1f(Loc("invWidth"),1f/w);
                gl.Uniform1f(Loc("invHeight"),1f/h);
                if(fx.ReferenceGrid&&model==fx.Stage)
                {
                    ScreenPass(gl,4);
                    gl.UniformMatrix4fv(Loc("projection"),1,false,&projection);
                }
                if(fx.Draws.Any(d=>d.Screen))CopyScene(gl,w,h);
                if(fx.Used>0)
                    fixed(float* v=fx.Stream)gl.BufferData(ArrayBuffer,fx.Used*4,(nint)v,0x88E0);
                int pass=Loc("particles"),warp=Loc("warp"),premul=Loc("premultiply");
                gl.ActiveTexture(0x84C0);gl.Enable(0x0BE2);
                var blend=(delegate* unmanaged[Stdcall]<int,int,void>)gl.GetProcAddress("glBlendFunc");
                var equation=(delegate* unmanaged[Stdcall]<int,void>)gl.GetProcAddress("glBlendEquation");
                foreach(var d in fx.Draws)
                {
                    if(d.Depth)gl.Enable(0x0B71);else gl.Disable(0x0B71);
                    gl.DepthMask(d.Write?1:0);
                    gl.Uniform1f(pass,d.Screen?2:1);
                    gl.Uniform1f(premul,d.Mode is 1 or 4 or 9 or 12?1:0);
                    gl.Uniform1f(Loc("tx0"),d.WrapU+4*d.WrapV);
                    gl.Uniform1f(Loc("ty0"),d.SecondU+4*d.SecondV);
                    gl.Uniform1f(Loc("tx1"),d.Ratio.X);gl.Uniform1f(Loc("ty1"),d.Ratio.Y);
                    gl.Uniform1f(Loc("tx2"),d.Bias.X);gl.Uniform1f(Loc("ty2"),d.Bias.Y);
                    gl.Uniform1f(tileCount,d.Second==null?0:d.Combine+1);gl.Uniform1f(terrainFlag,d.AlphaMode);
                    gl.ActiveTexture(0x84C2);gl.BindTexture(Texture2D,Upload(gl,d.Second));
                    gl.Uniform1f(warp,d.Distortion==null?0:d.Power);
                    gl.ActiveTexture(0x84C1);
                    gl.BindTexture(Texture2D,Upload(gl,d.Distortion));
                    gl.ActiveTexture(0x84C0);
                    gl.BindTexture(Texture2D,d.Screen?screenTexture:Upload(gl,d.Texture));
                    if(!d.Screen){
                        gl.TexParameteri(Texture2D,0x2802,d.WrapU==0?0x2901:0x812F);
                        gl.TexParameteri(Texture2D,0x2803,d.WrapV==0?0x2901:0x812F);
                    }
                    if(blend!=null)
                    {
                        if(equation!=null)equation(!d.Screen&&d.Mode is 3 or 11?0x800B:0x8006);
                        if(d.Screen)blend(0x302,0x303);
                        else if(d.Mode is 1 or 9)blend(0x306,0x303);
                        else if(d.Mode is 4 or 12)blend(1,0x301);
                        else blend(0x302,d.Mode is 2 or 3 or 10 or 11?1:0x303);
                    }
                    gl.DrawArrays(4,d.First,d.Count);
                }
                if(equation!=null)equation(0x8006);
                if(fx.HasFilters)
                {
                    var (blur,split)=fx.FilterAt(time);
                    CopyScene(gl,w,h);
                    gl.Uniform1f(Loc("blur"),blur);
                    gl.Uniform1f(Loc("split"),split);
                    ScreenPass(gl,3);
                }
                gl.Enable(0x0B71);
            }
            gl.DepthMask(1);gl.Disable(0x0BE2);
            if (capture != null)
            {
                var pixels = new byte[checked(w*h*4)];
                fixed (byte* b = pixels) gl.ReadPixels(0,0,w,h,Rgba,0x1401,(nint)b);
                var result = new byte[pixels.Length];
                for (int y=0;y<h;y++)
                    for (int x=0;x<w;x++)
                    {
                        int src = ((h-1-y)*w+x)*4, dst = (y*w+x)*4;
                        result[dst]=pixels[src+2]; result[dst+1]=pixels[src+1]; result[dst+2]=pixels[src]; result[dst+3]=255;
                    }
                capture.TrySetResult(new(w,h,result)); capture=null;
            }
        }
        catch (Exception ex) { Fail(ex); }
    }
}
