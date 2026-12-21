namespace Godbert.Studio.Rendering;

sealed partial class DirectRenderer
{
    const string PositionShader = """
        float4 ProjectPosition(float3 position) {
            float4 transformed=mul(float4(position,1),positionTransform);
            if (perspectiveMatrix[0][0]>0.)
                return mul(transformed,perspectiveMatrix);
            transformed.z=.5*(transformed.z+transformed.w);
            return transformed;
        }
        """;

    const string ShaderSource = $$"""
        cbuffer Draw : register(b0) {
            row_major float4x4 positionTransform, perspectiveMatrix, rotation;
            float hairCut,terrain,unlit,alphaLimit;
            float tileCount,tx0,ty0,tx1;
            float ty1,tx2,ty2,textured;
            float wire,exposure,lightAngle,cut;
            float transparent,useDetail,particles,premultiply;
            float invWidth,invHeight,warp,blur;
            float split, nativeKind, shadows, reflection;
            row_major float4x4 lightMatrix;
            float4 uvScale, gain;
            float actorVisibility,hasSpec,landscape,weatherEnabled;
            float4 weatherLight,sun,skyView,fog,air,wind;
            row_major float4x4 lamps,lampColors,harmonics;
            float4 haze,upper,cloudDiffuse,cloudAmbient,worldParams;
            row_major float4x4 waterData;
            float4 actorTint;
            row_major float4x4 lampMin,lampMax,quadraticHarmonics;
            float4 zonalHarmonics;
            row_major float4x4 underwater;
            float4 instanceOptions;
            float4 distortionOptions;
            row_major float4x4 thirdLayer, fourthLayer;
            float4 paletteOptions;
        };
        {{PositionShader}}

        cbuffer Placements : register(b11) { row_major float4x4 placements[32]; };
        Texture2D albedo,detail,layer0,layer1,layer2,layer3;
        Texture2D spec0 : register(t6);
        Texture2D spec1 : register(t7);
        Texture2D clientNormals : register(t9);
        Texture2D props : register(t10);
        Texture2D baseBuffer : register(t11);
        Texture2D shadowMap : register(t12);
        Texture2D sceneDepth : register(t13);
        Texture2D waterDepth : register(t14);
        Texture2D waveNormals : register(t15);
        Texture2D crystalLight : register(t16);
        SamplerState linearWrap,linearClamp;
        #define tex(a,b) a.Sample(linearWrap,b)
        #define screenTex(a,b) a.Sample(linearClamp,b)
        struct V {
            float4 coord:SV_Position;
            float4 fxColor:COLOR0;
            float3 N:NORMAL;
            float3 P:TEXCOORD0;
            float skyOcclusion:TEXCOORD4;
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
            o.coord=ProjectPosition(pos);
            o.color=tint; o.uv=st;
            return o;
        }
        struct ScreenVertex {float4 coord:SV_Position;float2 uv:TEXCOORD0;};
        ScreenVertex FogVS(float3 pos:POSITION) {
            ScreenVertex o;
            o.coord=float4(pos.xy,1,1);
            o.uv=pos.xy*float2(.5,-.5)+.5;
            return o;
        }
        ScreenVertex CopyVS(float3 pos:POSITION) {
            ScreenVertex o;
            o.coord=float4(pos,1);
            o.uv=pos.xy*float2(.5,-.5)+.5;
            return o;
        }
        V VS(float3 pos:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD0,float3 edge:TEXCOORD1,float2 st:TEXCOORD2,float4 tint:COLOR,float3 windWeights:COLOR1,uint instanceId:SV_InstanceID) {
            V o;
            o.skyOcclusion=edge.z;
        if (instanceOptions.x > .5) {
            float4x4 transform = placements[instanceId];
            pos = mul(float4(pos, 1), transform).xyz;
            n = normalize(mul(n, (float3x3)transform));
            o.skyOcclusion = transform[0].w;
        }
        if(particles==0 && wind.w>2.5)
                pos.xz+=wind.xy*windWeights.x*sin(6.283185*windWeights.y+wind.z*2.)+float2(-wind.y,wind.x)*windWeights.z*.025;
            else if(particles==0 && wind.w>1.5)
                pos.xz+=wind.xy*.07*sin(dot(pos.xz,float2(.31,.23))+wind.z*2.)*saturate(1.-uv.y);
            if(particles==0 && wind.w==1.)
                uv+=wind.z*waterData[2].xy*(float2(.023,.013)+wind.xy*.008)+.012*sin(pos.zx*.9+wind.z);
            o.coord=ProjectPosition(pos);
            o.fxColor=float4(n,edge.x);
            o.N=mul(n,(float3x3)rotation);
            o.P=mul(pos,(float3x3)rotation);
            o.T=uv; o.B=float3(edge.xy,1-edge.x-edge.y); o.S=st; o.C=tint;
            return o;
        }
        struct NativeVertex {
            float4 coord:SV_Position;
            float4 a:TEXCOORD0; float4 b:TEXCOORD1; float4 c:TEXCOORD2;
            float4 d:TEXCOORD3; float4 e:TEXCOORD4; float4 f:TEXCOORD5;
            float4 g:TEXCOORD6; float4 h:TEXCOORD7; float4 j:TEXCOORD8;
        };
        NativeVertex MaterialVS(float3 p:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD0,float2 edge:TEXCOORD1,float2 st:TEXCOORD2,float4 tint:COLOR) {
            NativeVertex o=(NativeVertex)0;
            o.coord=ProjectPosition(p);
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
            } else if(nativeKind==9 || nativeKind==10 || nativeKind==11) {
                o.a=float4(1,1,1,1);o.b=float4(uv,st);
                o.c=float4(normal,0);o.d=float4(tangent,0);o.e=float4(bitangent,0);
                o.f.w=1;o.g=o.h=o.coord;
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
            if(any(xy<0)||any(xy>1)||abs(lightPos.z)>=1.)return 1;
            float z=lightPos.z*.5+.5-(.0008+.002*(1-saturate(cosine)));
            float lit=0;
            [unroll] for(int y=-1;y<=1;y++)[unroll]for(int x=-1;x<=1;x++)
                lit+=step(z,shadowMap.SampleLevel(linearClamp,xy+float2(x,y)/1536.,0).x);
            float edgeFade=smoothstep(.8,1.,max(abs(lightPos.x),abs(lightPos.y)));
        return lerp(lerp(.32,1,lit/9),1.,edgeFade);
        }
        // Short contact shadows from the opaque G-buffer. A ray leaving the
        // viewport has no evidence of occlusion, so keep that light visible.
        float AmbientVisibility(float4 coord,float3 normal) {
            if(shadows<.5 || skyView.x<=0. || worldParams.w<=0. || transparent>.5) return 1.;
            float z=1./max(.00001,coord.w);
            float2 pixel=float2(invWidth,invHeight);
            float2 uv=coord.xy*pixel;
            float2 scale=float2(skyView.y,-1.)*skyView.x;
            float2 center=(uv*2.-1.)*scale;
            float radius=clamp(.45/(z*skyView.x*invHeight),2.,32.);
            float blocked=0.;
            [unroll]for(int tap=0;tap<8;tap++){
                float angle=tap*2.39996;
                float2 q=uv+float2(cos(angle),sin(angle))*pixel*(radius*(tap+1.)/8.);
                if(any(q<=0.)||any(q>=1.))continue;
                float sampleDepth=sceneDepth.Load(int3(q/pixel,0)).r;
                float neighborZ=worldParams.w/max(.00001,worldParams.w/z+coord.z-sampleDepth);
                float3 offset=float3((q*2.-1.)*scale*neighborZ-center*z,z-neighborZ);
                float distance=length(offset);
                blocked+=saturate(dot(normal,offset)/max(.001,distance)-.12)*saturate(1.-distance/1.4);
            }
            return 1.-min(.55,.15*blocked);
        }
        float LampVisibility(float4 coord, float3 delta, float3 normal) {
            if (shadows < .5 || skyView.x <= 0. || worldParams.w <= 0.) return 1.;
            float2 viewScale = float2(skyView.y, -1.) * skyView.x;
            float z = 1. / max(.00001, coord.w);
            float3 origin = float3((coord.xy * float2(invWidth, invHeight) * 2. - 1.) * viewScale * z, -z);
            float3 stepRay = delta * min(1., 4. / max(.001, length(delta)));
            float visibility = 1.;
            [loop] for (int k = 1; k <= 8; k++) {
                float t = k / 9.;
                float3 p = origin + normal * .035 + stepRay * t;
                if (-p.z <= worldParams.w) break;
                float2 uv = .5 + .5 * p.xy / (viewScale * -p.z);
                if (any(uv <= 0.) || any(uv >= 1.)) break;
                float sampleZ = sceneDepth.SampleLevel(linearClamp, uv, 0).x;
                float gap = (coord.z + worldParams.w * (1. / z + 1. / p.z) - sampleZ) * p.z * p.z / worldParams.w;
                if (gap > .035 && gap < .18 + .45 * t) visibility = min(visibility, .25 + .65 * t);
            }
            return visibility;
        }
        float3 Reflected(float3 ray,float rough,float4 coord) {
            float3 sky=lerp(float3(.08,.067,.056),float3(.33,.42,.56),saturate((landscape>.5?dot(ray,rotation[1].xyz):ray.y)*.65+.5));
            if(reflection<.5||rough>.65||ray.z>-.01)return sky;
            float2 uv=coord.xy*float2(invWidth,invHeight);
            [loop]for(int k=1;k<=14;k++){
                float t=k*.013;
                float2 q=uv+t*ray.xy*float2(positionTransform[0][0],-positionTransform[1][1])*.5*gain.w;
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
        float2 particleUv(float2 uv,float2 offset,float4x4 layer){
            return addressPair(uv*layer[0].xy+uv.yx*layer[1].xy+layer[0].zw+offset*layer[3].y,layer[3].x);
        }
        float4 combineParticle(float4 baseColor,float4 layerColor,float colorMode,float alphaMode){
            if(colorMode<1.5)baseColor.rgb*=layerColor.rgb;
            else if(colorMode<2.5)baseColor.rgb+=layerColor.rgb;
            else if(colorMode<3.5)baseColor.rgb-=layerColor.rgb;
            else if(colorMode<4.5)baseColor.rgb=max(baseColor.rgb,layerColor.rgb);
            else if(colorMode<5.5)baseColor.rgb=min(baseColor.rgb,layerColor.rgb);
            if(alphaMode<.5)baseColor.a*=layerColor.a;
            else if(alphaMode<1.5)baseColor.a=max(baseColor.a,layerColor.a);
            else if(alphaMode<2.5)baseColor.a=min(baseColor.a,layerColor.a);
            return baseColor;
        }
        float4 PS(V i):SV_Target {
            float4 coord=i.coord,fxColor=i.fxColor,C=i.C;
            float3 N=i.N,P=i.P,B=i.B;
            float2 T=i.T,S=i.S;

            if(particles<-.5){
                float2 d=abs(frac(T+.5)-.5)/max(fwidth(T),.0001);
                float2 m=abs(frac(T*.25+.5)-.5)*4/max(fwidth(T),.0001);
                float a=.36*saturate(1-min(d.x,d.y))+.34*saturate(1-min(m.x,m.y));
                return float4(.47,.55,.66,a*saturate((16-max(abs(T.x),abs(T.y)))*.25));
            }
            if(particles>.5){
                float2 screen=coord.xy*float2(invWidth,invHeight);
                if(particles>4.5){
                    float2 xy=(screen*2.-1.)*float2(skyView.y,-1.)*skyView.x;
                    float3 ray=mul(normalize(float3(xy,-1.)),(float3x3)transpose(rotation));
                    float2 st=float2(.5+.5*dot(ray,sun.xyz)*(1.-skyView.z),.5*skyView.w+(1.-saturate(ray.y))*(1.-skyView.w));
                    st.y=(st.y+floor(sun.w))/air.z;
                    float3 a=albedo.SampleLevel(linearClamp,st,0).bgr;
                    st.y=frac(st.y+1./air.z-24.*step(23.,sun.w)/air.z);
                    float3 skyColor=lerp(a,albedo.SampleLevel(linearClamp,st,0).bgr,frac(sun.w));
                    float2 drift=wind.xy*wind.z*.00055;
                    float2 bandUV=float2(.5+atan2(ray.z,ray.x+.000001)*.15915494+drift.x,
                        clamp(1.-ray.y*2.2,.002,.998));
                    float2 sheetUV=ray.xz/(max(.06,ray.y)*5.)+drift;
                    float4 side=tex(layer1,bandUV).bgra;
                    float4 sheet=tex(layer0,sheetUV).bgra;
                    float above=smoothstep(-.015,.045,ray.y);
                    float coverage=side.a*cloudAmbient.a*above*(1.-smoothstep(.32,.46,ray.y));
                    float high=sheet.a*cloudDiffuse.a*smoothstep(.025,.24,ray.y);
                    float lightness=lerp(side.b,sheet.b,high);
                    float forward=pow(max(0.,dot(ray,sun.xyz)),8.);
                    float3 clouds=cloudAmbient.rgb*.55+cloudDiffuse.rgb*(.32+.46*lightness+.36*forward);
                    skyColor=lerp(skyColor,clouds,clamp(coverage+high*(1.-coverage),0.,1.));
                    if(underwater[0].w>0.){
                        // Snell's window limits the sky visible through the surface.
                        float window=smoothstep(.62,.70,ray.y);
                        float travel=underwater[0].w/max(.1,ray.y);
                        float3 transmission=pow(max(float3(.001,.001,.001),underwater[0].rgb),float3(.12,.12,.12)*travel);
                        skyColor=lerp(underwater[1].rgb,skyColor,transmission*window);
                    }
                    return float4(skyColor,1.);
                }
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
                if(warp!=0.)offset=(tex(detail,addressPair(T*uvScale.xy+T.yx*gain.zw+uvScale.zw,distortionOptions.z)).bg-.5)*warp;
                float2 primary=addressPair(T+offset*distortionOptions.x,tx0);
                float4 c=particles>1.5?float4(screenTex(albedo,screen+offset*float2(1,-1)).rgb,1.):
                    (tx0>=5.?screenTex(albedo,primary):tex(albedo,primary)).bgra;
                if(blur>.5)c.rgb=1.;
                if(split>.5)c.a=1.;
                if(paletteOptions.x>.5){
                    float4 lookup=c+paletteOptions.yyyy;
                    float4 channels=float4(addressUV(lookup.x,paletteOptions.x-1.),addressUV(lookup.y,paletteOptions.x-1.),
                                        addressUV(lookup.z,paletteOptions.x-1.),addressUV(lookup.w,paletteOptions.x-1.));
                    c=float4(tex(layer3,channels.xx).b,tex(layer3,channels.yy).g,
                           tex(layer3,channels.zz).r,tex(layer3,channels.ww).a);
                }
                if(tileCount>.5){
                    float4 layerColor=tex(layer0,addressPair(T*float2(tx1,ty1)+T.yx*gain.xy+float2(tx2,ty2)+offset*distortionOptions.y,ty0)).bgra;
                    c=combineParticle(c,layerColor,tileCount,terrain);
                }
                if(thirdLayer[3].z>.5){
                    float4 layerColor=tex(layer1,particleUv(T,offset,thirdLayer)).bgra;
                    c=combineParticle(c,layerColor,thirdLayer[3].z,thirdLayer[3].w);
                }
                if(fourthLayer[3].z>.5){
                    float4 layerColor=tex(layer2,particleUv(T,offset,fourthLayer)).bgra;
                    c=combineParticle(c,layerColor,fourthLayer[3].z,fourthLayer[3].w);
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
            if(wind.w==1. && useDetail>.5){
                float2 crossing=tex(detail,T.yx*1.87+float2(.021,-.033)*wind.z).bg;
                map.rg=.5+((map.rg-.5)*.22+(crossing-.5)*.12)*waterData[0].w;
            }
            if(wind.w==1. && worldParams.y>.5){
                float2 otherWave=tex(layer0,T*1.63-wind.z*float2(.044,.029)).bg;
                map.rg=.5+(map.rg-.5)*.68+(otherWave-.5)*.14;
            }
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
            // The client and the preview vertex shaders project the same
            // positions in different multiplication orders. Allow subpixel
            // rounding proportional to the triangle's depth gradient.
            float depthTolerance=1.e-6+(landscape<.5?min(1.e-4,fwidth(coord.z)/256.):0.);
            if(actorVisibility<1.&&frac(52.982*frac(dot(floor(coord.xy),float2(.06711056,.00583715))))>=actorVisibility)discard;
            if (coord.z<cut || surface.a<(transparent>.5?(hairCut>0.?.12:.015):alphaLimit)) discard;
            if(nativeKind==-1) {
                float4 wave=waveNormals.Load(int3(coord.xy,0));
                if(wave.w>.5) {
                    float3 local=wave.xyz*2-1;
                    n=normalize(mul(local,(float3x3)rotation));
                    map.rg=.5+n.xy*.5;
                }
            }
            float3 emission=0.;
            if(nativeKind>0) {
                int3 uv=int3(coord.xy,0);
                float4 base=baseBuffer.Load(uv);
                float4 material=props.Load(uv);
                if(base.a>.5 && abs(sceneDepth.Load(uv).r-coord.z)<depthTolerance) {
                    surface.rgb=base.rgb;
                    if(nativeKind==12) {
                        float4 contribution=crystalLight.Load(uv);
                        emission=contribution.rgb*contribution.rgb;
                        glow=0.;
                    }
                float3 mappedNormal=clientNormals.Load(uv).xyz*2.-1.;
                if(useDetail>.5 && dot(mappedNormal,mappedNormal)>.25)n=normalize(mappedNormal);
                    // Only use verified G-buffer channels from the landscape passes.
                    if(useDetail>.5&&nativeKind>=3&&nativeKind<=6) {
                        rough=clamp(material.y,.12,1.);
                        response.a=material.z;
                    }
                }
            }
            if (landscape<.5 && n.z < 0.0) n = -n;
            float3 key=normalize(float3(sin(lightAngle),.85,cos(lightAngle)));
            if(weatherEnabled>.5 && landscape>.5)key=sun.xyz*(sun.y<0?-1.:1.);
            float3 fill=normalize(float3(-key.x,.15,.48));
            float skyNormal=n.y;
            if(landscape>.5){
                key=mul(key,(float3x3)rotation);
                fill=mul(fill,(float3x3)rotation);
                skyNormal=dot(n,rotation[1].xyz);
            }
            float3 ambient=lerp(float3(.17,.14,.12),float3(.36,.38,.41),skyNormal*.5+.5);
            float visibility=shadows>.5?Visibility(P,dot(n,key)):1;
            if(landscape>.5 && harmonics[3].w>.5)
                {
                float3 worldNormal=mul(n,(float3x3)transpose(rotation));
                float4 products=float4(worldNormal.xyx*worldNormal.yzz,worldNormal.x*worldNormal.x-worldNormal.y*worldNormal.y);
                ambient=max(0.,mul(harmonics,float4(worldNormal,1.)).xyz+mul(quadraticHarmonics,products).xyz+
                    zonalHarmonics.xyz*(3.*worldNormal.z*worldNormal.z-1.));
            }
            if(landscape>.5)ambient*=AmbientVisibility(coord,n);
            if(hasSpec>1.5)ambient*=tex(spec1,T).b;
            float3 light=ambient+visibility*float3(1.04,.98,.93)*max(dot(n,key),0.)+.27*max(dot(n,fill),0.);
            if(weatherEnabled>.5 && landscape>.5)
                light=ambient*weatherLight.w+visibility*weatherLight.rgb*max(dot(n,key),0.);
            if(landscape>.5) {
                light*=1.-i.skyOcclusion;
                float3 worldPoint=mul(P,(float3x3)transpose(rotation));
                [unroll] for(int lamp=0;lamp<4;lamp++){
                    if(lamps[lamp].w<=0.)continue;
                if(lampMin[lamp].w>.5 && (any(worldPoint<lampMin[lamp].xyz)||any(worldPoint>lampMax[lamp].xyz)))continue;
                    float3 delta=lamps[lamp].xyz-P;
                    float d=max(length(delta),.001), fall=saturate(1.-d/lamps[lamp].w);
                    float energy=fall*fall*max(0.,dot(n,delta/d));
        if(energy>.001)light+=lampColors[lamp].rgb*energy*LampVisibility(coord,delta,n);
                }
            }
            float3 baseColor=pow(surface.rgb,float3(2.2,2.2,2.2));
            float3 strength=response.rgb*lerp(float3(1.,1.,1.),baseColor*3.,response.a);
            float smoothness=1.-rough;
            float gloss=smoothness*smoothness;
            float3 toEye=skyView.x>0.?normalize(float3((1.-2.*coord.x*invWidth)*skyView.x*skyView.y,(2.*coord.y*invHeight-1.)*skyView.x,1.)):float3(0.,0.,1.);
            float3 halfDir=normalize(key+toEye);
            float spec=pow(max(dot(n,halfDir),0.),lerp(10.,180.,gloss));
            float rim=pow(1.-clamp(dot(n,toEye),0.,1.),4.);
            float3 c=baseColor*(light+glow)+strength*(.009*rim+visibility*(.007+.15*gloss)*spec);
            if(gloss>.01) {
                float3 reflected=Reflected(reflect(-toEye,n),rough,coord);
                c+=reflected*strength*(.04+.38*rim)*gloss;
            }
            if(hairCut>0.) {
                float sheen=pow(max(dot(n,halfDir),0.),lerp(65.,14.,rough));
                c=baseColor*light+strength*(.01*rim+visibility*.055*sheen);
            }
            if(unlit>.5)c=pow(surface.rgb,2.2);
            c=(c+emission)*exposure*actorTint.rgb;
            c=pow(c/(1.+.26*c),(1./2.2));
            if (wire > 0.5) c = lerp(float3(0.35,0.95,0.86),c*0.28,smoothstep(0.012,0.034,min(B.x,min(B.y,B.z))));
            if(skyView.x>0. && weatherEnabled>.5) {
                if(wind.w==1. && air.z>=24.) {
                    float3 ray=mul(reflect(-toEye,n),(float3x3)transpose(rotation));
                    float2 st=float2(.5+.5*dot(ray,sun.xyz)*(1.-skyView.z),.5*skyView.w+(1.-saturate(ray.y))*(1.-skyView.w));
                    st.y=(st.y+floor(sun.w))/air.z;
                    float3 a=spec1.SampleLevel(linearClamp,st,0).bgr;
                    st.y=frac(st.y+(1.-24.*step(23.,sun.w))/air.z);
                    float3 skyLight=lerp(a,spec1.SampleLevel(linearClamp,st,0).bgr,frac(sun.w));
                    // Below the surface a reflected ray stays in the water.
                    // Off-screen hits should return the deep colour, never the sky.
                    if(underwater[0].w>0.)skyLight=underwater[1].rgb;
                    float2 screenUV=coord.xy*float2(invWidth,invHeight);
                    float waterZ=1./max(.00001,coord.w);
                    // Intersect the reflected view ray with the opaque depth buffer.
                    // Use the sky wherever the ray leaves the frame or misses the depth surface.
                    float3 origin=-toEye*(waterZ/max(.001,toEye.z));
                    float3 reflectedRay=reflect(-toEye,n);
                    float lastGap=0.;
                    [loop] for(int k=1;k<=16;k++)
                    {
                        float3 samplePoint=origin+reflectedRay*(.18*k*k);
                        float z=-samplePoint.z;
                        if(z<=worldParams.w)break;
                        float2 q=.5+.5*samplePoint.xy/(float2(skyView.y,-1.)*skyView.x*z);
                        if(any(q<=0.)||any(q>=1.))break;
                        float bufferZ=waterDepth.SampleLevel(linearClamp,q,0).r;
                        float gap=worldParams.w*(1./waterZ-1./z)+coord.z-bufferZ;
                        if(gap>0. && lastGap<=0. && bufferZ<1.)
                        {
                            // Refine the first intersection. Coarse steps can cross thin silhouettes.
        float low=.18*(k-1)*(k-1),high=.18*k*k;
        [unroll] for(int j=0;j<5;j++){
        float mid=.5*(low+high);
        float3 candidate=origin+reflectedRay*mid;
        float2 at=.5+.5*candidate.xy/(float2(skyView.y,-1.)*skyView.x*(-candidate.z));
        float dz=coord.z+worldParams.w*(1./waterZ+1./candidate.z)-waterDepth.SampleLevel(linearClamp,at,0).r;
        if(dz>0.){high=mid;q=at;gap=dz;z=-candidate.z;}else low=mid;
        }
        float2 edge=min(q,1.-q);
                            float confidence=saturate(14.*min(edge.x,edge.y))*saturate(1.-gap*z*z/(worldParams.w*(.4*k+.1)));
                            // Blur along the reflected footprint without dragging foreground edges into the water.
                            float2 footprint=float2(invWidth,invHeight)*clamp(high*.12*waterData[0].w,.5,3.);
                            float3 reflectionColor=layer2.SampleLevel(linearClamp,q,0).rgb;
                            float weight=1.;
                            float centerDepth=waterDepth.SampleLevel(linearClamp,q,0).r;
                            [unroll]for(int tap=0;tap<4;tap++){
                                float2 sampleUV=q+footprint*float2(tap&1?1.:-1.,tap&2?1.:-1.);
                                float neighbor=waterDepth.SampleLevel(linearClamp,sampleUV,0).r;
                                float similarity=saturate(1.-abs(neighbor-centerDepth)*z*z/max(.001,worldParams.w));
                                reflectionColor+=layer2.SampleLevel(linearClamp,sampleUV,0).rgb*similarity;
                                weight+=similarity;
                            }
                            confidence*=smoothstep(.03,.23,high)*saturate(1.-high/70.);
                            skyLight=lerp(skyLight,reflectionColor/weight,confidence);
                            break;
                        }
                        lastGap=gap;
                    }
                    // Follow Snell's law in view space. The depth texture was captured before
                    // translucent water, so reject foreground hits at silhouettes.
                    float3 interfaceNormal=faceforward(n,-toEye,n);
                    float3 transmittedRay=refract(-toEye,interfaceNormal,underwater[0].w>0.?1.333:1./1.333);
                    float2 offsetUV=screenUV;
                    float thickness=0.;
                    float opaque=waterDepth.SampleLevel(linearClamp,screenUV,0).r;
                    [unroll] for(int iteration=0;iteration<3;iteration++) {
                        float dz=max(0.,opaque-coord.z);
                        float separation=waterZ*waterZ*dz/max(.0001,worldParams.w-waterZ*dz);
                        thickness=clamp(separation/max(.05,-transmittedRay.z),0.,48.);
                        float3 hit=origin+transmittedRay*thickness;
                        float2 candidate=.5+.5*hit.xy/(float2(skyView.y,-1.)*skyView.x*max(.001,-hit.z));
                        if(any(candidate<=0.)||any(candidate>=1.))break;
                        float sampleDepth=waterDepth.SampleLevel(linearClamp,candidate,0).r;
                        if(sampleDepth<=coord.z)break;
                        offsetUV=candidate;
                        opaque=sampleDepth;
                    }
                    float3 bottom=layer2.SampleLevel(linearClamp,offsetUV,0).rgb;
                    float3 transmission=pow(max(waterData[0].rgb,.001),thickness);
                    // On exit, the segment beyond the interface is air. The common
                    // attenuation below already accounts for the path to the eye.
                    if(underwater[0].w>0.)transmission=float3(1.,1.,1.);
                    float absorb=1.-dot(transmission,float3(.2126,.7152,.0722));
                    float foam=worldParams.z>.5?smoothstep(.84,.99,tex(layer1,T).a)*smoothstep(.62,.96,tex(layer1,T.yx*1.91).a):0.;
                    float3 transmitted=bottom*transmission+c*(1.-transmission);
                    float fresnel=.0204+.9796*pow(1.-saturate(dot(interfaceNormal,toEye)),5.);
                    if(dot(transmittedRay,transmittedRay)<.00001)fresnel=1.;
                    c=lerp(lerp(transmitted,skyLight,fresnel),skyLight*.34+waterData[1].rgb,foam*.26*waterData[1].w);
                    surface.a=clamp(.24+absorb*.7+fresnel+foam,0.,1.);
                }
                float dist=1./max(.00001,coord.w*toEye.z);
                float dy=-dist*dot(toEye,rotation[1].xyz);
                float2 falloff=float2(haze.x,upper.x);
                float2 density=float2(haze.y,upper.y)*exp2(clamp((float2(haze.z,upper.z)-upper.w)*falloff,-16.,8.));
                float2 delta=clamp(dy*falloff*.69314718,-12.,12.);
                float2 integral=(1.-exp(-delta))/max(abs(delta),.0001)*sign(delta);
                integral=lerp(float2(1.,1.),integral,smoothstep(.0001,.001,abs(delta)));
                float depth=max(0.,dist-air.x)*air.y+max(0.,dist-haze.w)*dot(density,integral);
                float fade=smoothstep(air.x,max(air.x+1.,worldParams.x),dist);
                float amount=min(fog.a,lerp(1.-exp(-depth),fade,clamp(air.w,0.,1.)));
                c=lerp(c,clamp(fog.rgb,0.,1.),amount);
                if(underwater[0].w>0.){
                    float vertical=1.-smoothstep(underwater[2].y,max(underwater[2].y+.001,underwater[2].x),dy/max(dist,.001));
                    float densityScale=1.+vertical*underwater[2].z+underwater[1].w;
                    float2 ripple=(mul(P,(float3x3)transpose(rotation))).xz/max(underwater[3].xy,float2(.01,.01));
                    float caustics=sin(ripple.x*6.28+underwater[3].z)*sin(ripple.y*6.28-underwater[3].z);
                    c*=1.+(underwater[2].w+caustics*underwater[3].w)*(1.-underwater[1].w);
                    float pathLength=dy>0.?dist*saturate(underwater[0].w/dy):dist;
                    float3 passThrough=pow(max(.001,underwater[0].rgb),.12*pathLength*densityScale);
                    c=lerp(underwater[1].rgb,c,passThrough);
                }
            }
            return float4(c,transparent>.5?surface.a:1.);
        }
        """;
}
