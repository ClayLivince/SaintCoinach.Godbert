namespace Godbert;

sealed partial class DirectRenderer
{
    const string ShaderSource="""
        cbuffer Draw : register(b0) {
            row_major float4x4 projection, rotation;
            float hairCut,terrain,unlit,alphaLimit;
            float tileCount,tx0,ty0,tx1;
            float ty1,tx2,ty2,textured;
            float wire,exposure,lightAngle,cut;
            float transparent,useDetail,particles,premultiply;
            float invWidth,invHeight,warp,blur;
            float split, nativeKind, shadows, reflection;
            row_major float4x4 lightMatrix;
            float4 uvScale, gain;
            float actorVisibility,hasSpec;

        };
        Texture2D albedo,detail,layer0,layer1,layer2,layer3;
        Texture2D spec0 : register(t6);
        Texture2D spec1 : register(t7);
        Texture2D props : register(t10);
        Texture2D baseBuffer : register(t11);
        Texture2D shadowMap : register(t12);
        Texture2D sceneDepth : register(t13);
        SamplerState linearWrap,linearClamp;
        #define tex(a,b) a.Sample(linearWrap,b)
        #define screenTex(a,b) a.Sample(linearClamp,b)
        struct V {
            float4 coord:SV_Position;
            float4 fxColor:COLOR0;
            float3 N:NORMAL;
            float3 P:TEXCOORD0;
            float2 T:TEXCOORD1;
            float3 B:TEXCOORD2;
            float2 S:TEXCOORD3;
            float4 C:COLOR1;
        };
        struct Coverage {
            float4 coord:SV_Position;
            float4 color:COLOR0;
            float2 uv:TEXCOORD0;
        };
        Coverage HairVS(float3 pos:POSITION,float2 st:TEXCOORD2,float4 tint:COLOR) {
            Coverage o;
            o.coord=mul(float4(pos,1),projection);
            o.coord.z=.5*(o.coord.z+o.coord.w);
            o.color=tint; o.uv=st;
            return o;
        }
        struct ScreenVertex {float4 coord:SV_Position;float2 uv:TEXCOORD0;};
        ScreenVertex CopyVS(float3 pos:POSITION) {
            ScreenVertex o;
            o.coord=float4(pos,1);
            o.uv=pos.xy*float2(.5,-.5)+.5;
            return o;
        }
        V VS(float3 pos:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD0,float2 edge:TEXCOORD1,float2 st:TEXCOORD2,float4 tint:COLOR) {
            V o;
            o.coord=mul(float4(pos,1),projection);
            o.coord.z=.5*(o.coord.z+o.coord.w);
            o.fxColor=float4(n,edge.x);
            o.N=mul(n,(float3x3)rotation);
            o.P=mul(pos,(float3x3)rotation);
            o.T=uv; o.B=float3(edge,1-edge.x-edge.y); o.S=st; o.C=tint;
            return o;
        }
        // Keep full register widths. SM5 client pixel shaders consume the
        // interpolants by register, independent of their semantic names.
        struct NativeVertex {
            float4 coord:SV_Position;
            float4 a:TEXCOORD0; float4 b:TEXCOORD1; float4 c:TEXCOORD2;
            float4 d:TEXCOORD3; float4 e:TEXCOORD4; float4 f:TEXCOORD5;
            float4 g:TEXCOORD6; float4 h:TEXCOORD7; float4 j:TEXCOORD8;
        };
        NativeVertex MaterialVS(float3 p:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD0,float2 edge:TEXCOORD1,float2 st:TEXCOORD2,float4 tint:COLOR) {
            NativeVertex o=(NativeVertex)0;
            o.coord=mul(float4(p,1),projection);
            o.coord.z=.5*(o.coord.z+o.coord.w);
            float3 normal=normalize(mul(n,(float3x3)rotation));
            float3 tangent=normalize(cross(abs(normal.y)>.98?float3(1,0,0):float3(0,1,0),normal));
            float3 bitangent=cross(normal,tangent);
            if(nativeKind==1) {
                o.a=float4(1,1,1,tint.a);
                o.b=float4(uv,st);
                o.c=float4(normal,0);o.d=float4(tangent,0);o.e=float4(bitangent,0);
                o.f.w=1;o.g=float4(bitangent,0);o.h=o.j=o.coord;
            } else if(nativeKind==2) {
                o.a=float4(uv,st);o.b=float4(normal,0);o.c=float4(tangent,0);o.d=float4(bitangent,0);
                o.e.w=1;o.f=o.g=o.coord;
            } else if(nativeKind>=7) {
                float side=step(.5,uv.x);
                o.a=float4(1-side,side,0,0);o.b=float4(uv.x*2-side,uv.y,0,0);
                o.c=float4(normal,0);o.d=float4(tangent,0);o.e=float4(bitangent,0);
                // Iris refraction divides by dot(refracted, -viewToCamera).
                // The orthographic camera is on the positive Z side.
                o.f=nativeKind==7?float4(0,0,1,0):o.coord;o.g=o.h=o.coord;
            } else if(nativeKind==6) {
                o.a=float4(normal,0);o.b=float4(tangent,1);
                o.c=float4(uv/uvScale.xy,0,0);o.d.w=1;
            } else {
                o.a=float4(normal,0);o.b=float4(uv,st)/uvScale;
                o.c.w=1;o.d.w=nativeKind==5?tint.w:1-tint.w;
            }
            return o;
        }
        float DepthPS(V i):SV_Target {
            if(textured>.5 && albedo.Sample(linearWrap,hairCut>0?i.S:i.T).a<alphaLimit) discard;
            return i.coord.z;
        }
        float Visibility(float3 p,float cosine) {
            float3 lightPos=mul(float4(p,1),lightMatrix).xyz;
            float2 xy=lightPos.xy*float2(.5,-.5)+.5;
            if(any(xy<0)||any(xy>1))return 1;
            float z=lightPos.z*.5+.5-(.0008+.002*(1-saturate(cosine)));
            float lit=0;
            [unroll] for(int y=-1;y<=1;y++)[unroll]for(int x=-1;x<=1;x++)
                lit+=step(z,shadowMap.SampleLevel(linearClamp,xy+float2(x,y)/1536.,0).x);
            return lerp(.32,1,lit/9);
        }
        float3 Reflected(float3 ray,float rough,float4 coord) {
            float3 sky=lerp(float3(.08,.067,.056),float3(.33,.42,.56),saturate(ray.y*.65+.5));
            if(reflection<.5||rough>.65||ray.z>-.01)return sky;
            float2 uv=coord.xy*float2(invWidth,invHeight);
            [loop]for(int k=1;k<=14;k++){
                float t=k*.013;
                float2 q=uv+t*ray.xy*float2(projection[0][0],-projection[1][1])*.5*gain.w;
                if(any(q<0)||any(q>=1))break;
                float delta=coord.z-t*ray.z*reflection-sceneDepth.SampleLevel(linearClamp,q,0).r;
                if(delta>0&&delta<.015) {
                    float4 hit=baseBuffer.SampleLevel(linearClamp,q,0);
                    return lerp(sky,hit.rgb*hit.rgb,hit.a*.7);
                }
            }
            return sky;
        }
        float addressUV(float u,float mode){
            if(mode<.5)return u;
            if(mode<1.5)return clamp(u,.0005,.9995);
            return clamp(1.-abs(frac(u*.5)*2.-1.),.0005,.9995);
        }
        float2 addressPair(float2 uv,float mode){
            float v=floor(mode/4.);
            return float2(addressUV(uv.x,mode-4.*v),addressUV(uv.y,v));
        }
        float4 PS(V i):SV_Target {
            float4 coord=i.coord,fxColor=i.fxColor,C=i.C;
            float3 N=i.N,P=i.P,B=i.B;
            float2 T=i.T,S=i.S;

            if(particles>.5){
                float2 screen=coord.xy*float2(invWidth,invHeight);
                if(particles>3.5){
                    float2 cell=abs(frac(coord.xy/32.)-.5);
                    float grid=smoothstep(.45,.5,max(cell.x,cell.y));
                    return float4(lerp(float3(.067,.09,.13),float3(.26,.42,.58),grid),1.);

                }
                if(particles>2.5){
                    float2 axis=screen-.5;
                    float falloff=smoothstep(.0,.5,length(axis));
                    float2 shift=axis*split*falloff;
                    float3 sum=float3(0,0,0);
                    for(int j=0;j<8;j++){
                        float2 p=screen-axis*blur*falloff*float(j)/7.;
                        sum+=float3(screenTex(albedo,p+shift).r,screenTex(albedo,p).g,screenTex(albedo,p-shift).b);
                    }
                    return float4(sum/8.,1.);

                }
                float2 offset=float2(0,0);
                if(warp!=0.)offset=(tex(detail,T).bg*2.-1.)*warp;
                float2 primary=addressPair(T+offset,tx0);
                float4 c=particles>1.5?float4(screenTex(albedo,screen+offset*float2(1,-1)).rgb,1.):
                    (tx0>=5.?screenTex(albedo,primary):tex(albedo,primary)).bgra;
                if(tileCount>.5){
                    float4 b=tex(layer0,addressPair(T*float2(tx1,ty1)+float2(tx2,ty2)+offset,ty0)).bgra;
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
                return clamp(c,0.,1.);

            }
            float4 surface = textured > 0.5 ? tex(albedo,T).bgra : float4(.69,.68,.66,1.);
            if(hairCut>0.) {
                surface=tex(albedo,S).bgra*C;
                surface.rgb*=tex(detail,T).a;
            }
            float3 n = normalize(N);
            float rough = .62;
            float4 response=hasSpec>.5?tex(spec0,T).bgra:float4(.45,.45,.45,0.);
            float glow = 0.;
            float4 map = tex(detail,T).bgra;
            if(terrain>.5) {
                float4 other = tex(layer1,S).bgra;
                float factor=clamp(lerp(map.a,other.a,.5)+1.-2.*C.a,0.,1.);
                surface.rgb=lerp(surface.rgb,tex(layer0,S).bgr*C.rgb,factor);
                map=lerp(map,other,factor);
                if(hasSpec>.5)response=lerp(response,tex(spec1,S).bgra,factor);
                map.a=0.;
            }
            if (useDetail > .5) {
                if(tileCount>.5) {
                    float3 weights=tex(layer0,T).bgr;
                    float3 tile=float3(0,0,0);
                    tile+=weights.x*(tex(layer1,S*float2(tx0,ty0)).bgr-.5);
                    if(tileCount>1.5)tile+=weights.y*(tex(layer2,S*float2(tx1,ty1)).bgr-.5);
                    if(tileCount>2.5)tile+=weights.z*(tex(layer3,S*float2(tx2,ty2)).bgr-.5);
                    map.rg=clamp(map.rg+tile.rg*.55,0.,1.);
                    map.b=clamp(map.b+tile.b*.55,.12,1.);
                }
                rough = clamp(map.b,.12,1.);
                glow = hairCut>0.?0.:map.a;

                float3 dx = ddx(P), dy = -ddy(P);
                float2 u = ddx(T), v = -ddy(T);
                float3 t = dx*v.y-dy*u.y;
                float3 b = dy*u.x-dx*v.x;
                float handed = sign(u.x*v.y-v.x*u.y);
                if (length(t)>1.e-10 && length(b)>1.e-10) {
                    float2 xy = map.rg*2.-1.;
                    n=normalize(n*sqrt(max(.06,1.-dot(xy,xy))) + .78*handed*(normalize(t)*xy.x+normalize(b)*xy.y));
                }

            }
            if(actorVisibility<1.&&frac(52.982*frac(dot(floor(coord.xy),float2(.06711056,.00583715))))>=actorVisibility)discard;
            if (coord.z<cut || surface.a<(transparent>.5?(hairCut>0.?.12:.015):alphaLimit)) discard;
            if(nativeKind>0) {
                int3 uv=int3(coord.xy,0);
                float4 base=baseBuffer.Load(uv);
                float4 material=props.Load(uv);
                if(base.a>.5 && abs(sceneDepth.Load(uv).r-coord.z)<.00001) {
                    surface.rgb=base.rgb;
                    // Only use verified G-buffer channels from the landscape passes.
                    if(useDetail>.5&&nativeKind>=3&&nativeKind<=6) {
                        rough=clamp(material.y,.12,1.);
                        response.a=material.z;
                    }
                }
            }
            if (n.z < 0.0) n = -n;
            float3 key=normalize(float3(sin(lightAngle),.85,cos(lightAngle)));
            float3 fill=normalize(float3(-key.x,.15,.48));
            float3 ambient=lerp(float3(.17,.14,.12),float3(.36,.38,.41),n.y*.5+.5);
            float visibility=shadows>.5?Visibility(P,dot(n,key)):1;
            float3 light=ambient+visibility*float3(1.04,.98,.93)*max(dot(n,key),0.)+.27*max(dot(n,fill),0.);
            float3 baseColor=pow(surface.rgb,float3(2.2,2.2,2.2));
            float3 strength=response.rgb*lerp(float3(1.,1.,1.),baseColor*3.,response.a);
            float smoothness=1.-rough;
            float gloss=smoothness*smoothness;
            float3 halfDir=normalize(key+float3(0.,0.,1.));
            float spec=pow(max(dot(n,halfDir),0.),lerp(10.,180.,gloss));
            float rim=pow(1.-clamp(n.z,0.,1.),4.);
            float3 c=baseColor*(light+glow)+strength*(.009*rim+visibility*(.007+.15*gloss)*spec);
            if(gloss>.01) {
                float3 reflected=Reflected(reflect(float3(0,0,-1),n),rough,coord);
                c+=reflected*strength*(.04+.38*rim)*gloss;
            }
            if(hairCut>0.) {
                float sheen=pow(max(dot(n,halfDir),0.),lerp(65.,14.,rough));
                c=baseColor*light+strength*(.01*rim+visibility*.055*sheen);
            }
            if(unlit>.5)c=pow(surface.rgb,2.2);
            c*=exposure;
            c=pow(c/(1.+.26*c),(1./2.2));
            if (wire > 0.5) c = lerp(float3(0.35,0.95,0.86),c*0.28,smoothstep(0.012,0.034,min(B.x,min(B.y,B.z))));
            return float4(c,transparent>.5?surface.a:1.);
        }
        """;
}
