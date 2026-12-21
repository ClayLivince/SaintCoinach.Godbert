namespace Godbert.Studio.Rendering;

sealed partial class GpuView
{
    const string Vertex = """
        attribute vec3 position;
        attribute vec3 normal;
        attribute vec2 uv;
        attribute vec3 edge;
        attribute vec3 windWeights;
        attribute vec2 strand;
        attribute vec4 tint;
        varying vec2 S;
        varying vec4 C;
        uniform mat4 projection;
        uniform mat4 waterData;
        uniform float windX,windY,clockTime,flow;
        uniform mat4 rotation;
        varying vec4 fxColor;
        varying vec3 N;
        varying vec3 P;
        varying vec2 T;
        varying vec3 B;
        varying float skyOcclusion;
        void main() {
            vec3 pos=position;
            if(flow>2.5)pos.xz+=vec2(windX,windY)*windWeights.x*sin(6.283185*windWeights.y+clockTime*2.)+vec2(-windY,windX)*windWeights.z*.025;
            else if(flow>1.5)pos.xz+=vec2(windX,windY)*.07*sin(dot(pos.xz,vec2(.31,.23))+clockTime*2.)*clamp(1.-uv.y,0.,1.);
            gl_Position = projection * vec4(pos,1.0);
            fxColor=vec4(normal,edge.x);
            N = mat3(rotation) * normal;
            P = mat3(rotation) * position;
            T = uv; S = strand; C = tint;
            if(flow==1.)T+=clockTime*waterData[2].xy*(vec2(.023,.013)+vec2(windX,windY)*.008)+.012*sin(pos.zx*.9+clockTime);
            B = vec3(edge.xy,1.0-edge.x-edge.y);
            skyOcclusion=edge.z;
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
        varying float skyOcclusion;
        varying vec2 S;
        varying vec4 C;
        uniform mat4 rotation;
        uniform float landscape;
        uniform float weatherR,weatherG,weatherB,weatherScale;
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
        uniform float actorRed,actorGreen,actorBlue;
        uniform float exposure;
        uniform float lightAngle;
        uniform float cut;
        uniform float transparent;
        uniform float useDetail;
        uniform sampler2D detail;
        uniform float particles;
        uniform mat4 atmosphere,lamps,lampColors,harmonics,haze,lampMin,lampMax,quadraticHarmonics;
        uniform float zonalRed,zonalGreen,zonalBlue;

        uniform mat4 waterData;
        uniform mat4 underwater;
        uniform float flow,windX,windY,clockTime,hasWaves,hasFoam,fogFade;
        uniform float premultiply;
        uniform float invWidth;
        uniform float invHeight;
        uniform float ignoreRgb,ignoreAlpha;
        uniform mat4 thirdLayer,fourthLayer;
        uniform float paletteMode,paletteOffset;
        uniform float crossU,crossV,warpCrossU,warpCrossV;
        uniform float warp,warpX,warpY,warpU,warpV;
        uniform float distortPrimary,distortSecondary,distortionAddress;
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
        vec2 particleUv(vec2 uv,vec2 offset,mat4 layer){
            return addressPair(uv*layer[0].xy+uv.yx*layer[1].xy+layer[0].zw+offset*layer[3].y,layer[3].x);
        }
        vec4 combineParticle(vec4 baseColor,vec4 layerColor,float colorMode,float alphaMode){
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
        void main() {
            if(particles<-.5){
                #if defined(GL_ES) && !defined(GL_OES_standard_derivatives) && __VERSION__ < 300
                vec2 pixel=vec2(.025);
                #else
                vec2 pixel=max(fwidth(T),vec2(.0001));
                #endif
                vec2 d=abs(fract(T+.5)-.5)/pixel;
                vec2 m=abs(fract(T*.25+.5)-.5)*4./pixel;
                float a=.36*max(0.,1.-min(d.x,d.y))+.34*max(0.,1.-min(m.x,m.y));
                gl_FragColor=vec4(.47,.55,.66,a*clamp((16.-max(abs(T.x),abs(T.y)))*.25,0.,1.));
                return;
            }
            if(particles>.5){
                vec2 screen=gl_FragCoord.xy*vec2(invWidth,invHeight);
                if(particles>4.5){
                    vec4 sun=atmosphere[0], skyView=atmosphere[1];
                    vec2 xy=(screen*2.-1.)*vec2(skyView.y,1.)*skyView.x;
                    vec3 ray=normalize(vec3(xy,-1.))*mat3(rotation);
                    vec2 st=vec2(.5+.5*dot(ray,sun.xyz)*(1.-skyView.z),.5*skyView.w+(1.-clamp(ray.y,0.,1.))*(1.-skyView.w));
                    st.y=(st.y+floor(sun.w))/atmosphere[3].z;
                    vec3 a=texture2D(albedo,st).bgr;
                    st.y=fract(st.y+(1.-24.*step(23.,sun.w))/atmosphere[3].z);
                    vec3 skyColor=mix(a,texture2D(albedo,st).bgr,fract(sun.w));
                    vec2 drift=vec2(windX,windY)*clockTime*.00055;
                    vec2 bandUV=vec2(.5+atan(ray.z,ray.x+.000001)*.15915494+drift.x,
                        clamp(1.-ray.y*2.2,.002,.998));
                    vec2 sheetUV=ray.xz/(max(.06,ray.y)*5.)+drift;
                    vec4 side=texture2D(layer1,bandUV).bgra;
                    vec4 sheet=texture2D(layer0,sheetUV).bgra;
                    float above=smoothstep(-.015,.045,ray.y);
                    float coverage=side.a*haze[3].a*above*(1.-smoothstep(.32,.46,ray.y));
                    float high=sheet.a*haze[2].a*smoothstep(.025,.24,ray.y);
                    float lightness=mix(side.b,sheet.b,high);
                    float forward=pow(max(0.,dot(ray,sun.xyz)),8.);
                    vec3 clouds=haze[3].rgb*.55+haze[2].rgb*(.32+.46*lightness+.36*forward);
                    skyColor=mix(skyColor,clouds,clamp(coverage+high*(1.-coverage),0.,1.));
                    if(underwater[0].w>0.){
                        // Snell's window limits the sky visible through the surface.
                        float window=smoothstep(.62,.70,ray.y);
                        float travel=underwater[0].w/max(.1,ray.y);
                        vec3 transmission=pow(max(vec3(.001,.001,.001),underwater[0].rgb),vec3(.12,.12,.12)*travel);
                        skyColor=mix(underwater[1].rgb,skyColor,transmission*window);
                    }
                    gl_FragColor=vec4(skyColor*sqrt(exposure),1.);
                    return;
                }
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
                if(warp!=0.)offset=(texture2D(detail,addressPair(T*vec2(warpX,warpY)+T.yx*vec2(warpCrossU,warpCrossV)+vec2(warpU,warpV),distortionAddress)).bg-vec2(.5))*warp;
                vec4 c=particles>1.5?vec4(texture2D(albedo,screen+offset).rgb,1.):texture2D(albedo,addressPair(T+offset*distortPrimary,tx0)).bgra;
                if(ignoreRgb>.5)c.rgb=vec3(1.);
                if(ignoreAlpha>.5)c.a=1.;
                if(paletteMode>.5){
                    vec4 lookup=c+vec4(paletteOffset);
                    vec4 channels=vec4(addressUV(lookup.x,paletteMode-1.),addressUV(lookup.y,paletteMode-1.),
                                        addressUV(lookup.z,paletteMode-1.),addressUV(lookup.w,paletteMode-1.));
                    c=vec4(texture2D(layer3,channels.xx).b,texture2D(layer3,channels.yy).g,
                           texture2D(layer3,channels.zz).r,texture2D(layer3,channels.ww).a);
                }
                if(tileCount>.5){
                    vec4 layerColor=texture2D(layer0,addressPair(T*vec2(tx1,ty1)+T.yx*vec2(crossU,crossV)+vec2(tx2,ty2)+offset*distortSecondary,ty0)).bgra;
                    c=combineParticle(c,layerColor,tileCount,terrain);
                }
                if(thirdLayer[3].z>.5){
                    vec4 layerColor=texture2D(layer1,particleUv(T,offset,thirdLayer)).bgra;
                    c=combineParticle(c,layerColor,thirdLayer[3].z,thirdLayer[3].w);
                }
                if(fourthLayer[3].z>.5){
                    vec4 layerColor=texture2D(layer2,particleUv(T,offset,fourthLayer)).bgra;
                    c=combineParticle(c,layerColor,fourthLayer[3].z,fourthLayer[3].w);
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
            if(flow==1. && useDetail>.5){
                vec2 crossing=texture2D(detail,T.yx*1.87+vec2(.021,-.033)*clockTime).bg;
                map.rg=.5+((map.rg-.5)*.22+(crossing-.5)*.12)*waterData[0].w;
            }
            if(flow==1. && hasWaves>.5){
                vec2 otherWave=texture2D(layer0,T*1.63-clockTime*vec2(.044,.029)).bg;
                map.rg=.5+(map.rg-.5)*.68+(otherWave-.5)*.14;
            }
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
            if (landscape<.5 && n.z < 0.0) n = -n;
            vec3 key=normalize(vec3(sin(lightAngle),.85,cos(lightAngle)));
            if(weatherScale>=0. && landscape>.5)key=atmosphere[0].xyz*(atmosphere[0].y<0.?-1.:1.);
            vec3 fill=normalize(vec3(-key.x,.15,.48));
            float skyNormal=n.y;
            if(landscape>.5){
                key=mat3(rotation)*key;
                fill=mat3(rotation)*fill;
                skyNormal=dot(n,rotation[1].xyz);
            }
            vec3 ambient=mix(vec3(.17,.14,.12),vec3(.36,.38,.41),skyNormal*.5+.5);
            if(landscape>.5 && harmonics[3].w>.5)
                {
                vec3 worldNormal=n*mat3(rotation);
                vec4 products=vec4(worldNormal.xyx*worldNormal.yzz,worldNormal.x*worldNormal.x-worldNormal.y*worldNormal.y);
                ambient=max(vec3(0.),(vec4(worldNormal,1.)*harmonics).xyz+(products*quadraticHarmonics).xyz+
                    vec3(zonalRed,zonalGreen,zonalBlue)*(3.*worldNormal.z*worldNormal.z-1.));
            }
            if(hasSpec>1.5)ambient*=texture2D(spec1,T).b;
            vec3 light=ambient+vec3(1.04,.98,.93)*max(dot(n,key),0.)+.27*max(dot(n,fill),0.);
            if(weatherScale>=0. && landscape>.5)
                light=ambient*weatherScale+vec3(weatherR,weatherG,weatherB)*max(dot(n,key),0.);
            if(landscape>.5)light*=1.-skyOcclusion;
            vec3 worldPoint=P*mat3(rotation);
            if(landscape>.5)for(int i=0;i<4;i++){
                if(lamps[i].w<=0.)continue;
                if(lampMin[i].w>.5 && (any(lessThan(worldPoint,lampMin[i].xyz))||any(greaterThan(worldPoint,lampMax[i].xyz))))continue;
                vec3 delta=lamps[i].xyz-P;
                float d=max(length(delta),.001), fall=max(0.,1.-d/lamps[i].w);
                light+=lampColors[i].rgb*fall*fall*max(0.,dot(n,delta/d));
            }
            vec3 baseColor=pow(surface.rgb,vec3(2.2,2.2,2.2));
            vec3 strength=response.rgb*mix(vec3(1.,1.,1.),baseColor*3.,response.a);
            float smoothness=1.-rough;
            float gloss=smoothness*smoothness;
            vec3 toEye=atmosphere[1].x>0.?normalize(vec3((1.-2.*gl_FragCoord.xy*vec2(invWidth,invHeight))*atmosphere[1].x*vec2(atmosphere[1].y,1.),1.)):vec3(0.,0.,1.);
            vec3 halfDir=normalize(key+toEye);
            float spec=pow(max(dot(n,halfDir),0.),mix(10.,180.,gloss));
            float rim=pow(1.-clamp(dot(n,toEye),0.,1.),4.);
            vec3 c=baseColor*(light+glow)+strength*(.009*rim+(.007+.15*gloss)*spec);
            if(hairCut>0.) {
                float sheen=pow(max(dot(n,halfDir),0.),mix(65.,14.,rough));
                c=baseColor*light+strength*(.01*rim+.055*sheen);
            }
            if(unlit>.5)c=pow(surface.rgb,vec3(2.2));
            bool weatherScene=atmosphere[1].x>0. && weatherScale>=0.;
            c*=(weatherScene?1.:exposure)*vec3(actorRed,actorGreen,actorBlue);
            c=pow(c/(1.+.26*c),vec3(1./2.2));
            if (wire > 0.5) c = mix(vec3(0.35,0.95,0.86),c*0.28,smoothstep(0.012,0.034,min(B.x,min(B.y,B.z))));
            if(weatherScene) {
                vec4 air=atmosphere[3];
                if(flow==1. && air.z>=24.) {
                    vec4 sun=atmosphere[0],skyView=atmosphere[1];
                    vec3 ray=reflect(-toEye,n)*mat3(rotation);
                    vec2 st=vec2(.5+.5*dot(ray,sun.xyz)*(1.-skyView.z),.5*skyView.w+(1.-clamp(ray.y,0.,1.))*(1.-skyView.w));
                    st.y=(st.y+floor(sun.w))/air.z;
                    vec3 a=texture2D(spec1,st).bgr;
                    st.y=fract(st.y+(1.-24.*step(23.,sun.w))/air.z);
                    vec3 skyLight=mix(a,texture2D(spec1,st).bgr,fract(sun.w));
                    // Below the surface a reflected ray stays in the water.
                    // Off-screen hits should return the deep colour, never the sky.
                    if(underwater[0].w>0.)skyLight=underwater[1].rgb;
                    vec2 screenUV=gl_FragCoord.xy*vec2(invWidth,invHeight);
                    vec3 interfaceNormal=faceforward(n,-toEye,n);
                    vec3 transmittedRay=refract(-toEye,interfaceNormal,underwater[0].w>0.?1.333:1./1.333);
                    // The GL fallback has no readable opaque depth. Use a unit optical path.
                    float thickness=1./max(.25,abs(dot(interfaceNormal,transmittedRay)));
                    vec3 transmission=pow(max(waterData[0].rgb,vec3(.001)),vec3(thickness));
                    // On exit, the segment beyond the interface is air. The common
                    // attenuation below already accounts for the path to the eye.
                    if(underwater[0].w>0.)transmission=vec3(1.);
                    float absorb=1.-dot(transmission,vec3(.2126,.7152,.0722));
                    float waterZ=1./max(.00001,gl_FragCoord.w);
                    vec3 hit=-toEye*waterZ/max(.001,toEye.z)+transmittedRay*thickness;
                    vec2 refractedUV=.5+.5*hit.xy/(vec2(skyView.y,1.)*skyView.x*max(.001,-hit.z));
                    // The refraction copy already includes the manual exposure.
                    vec3 bottom=texture2D(layer2,clamp(refractedUV,0.,1.)).rgb/sqrt(max(exposure,.0001));
                    float foam=hasFoam>.5?smoothstep(.84,.99,texture2D(layer1,T).a)*smoothstep(.62,.96,texture2D(layer1,T.yx*1.91).a):0.;
                    vec3 transmitted=bottom*transmission+c*(1.-transmission);
                    float fresnel=.0204+.9796*pow(1.-clamp(dot(interfaceNormal,toEye),0.,1.),5.);
                    if(dot(transmittedRay,transmittedRay)<.00001)fresnel=1.;
                    c=mix(mix(transmitted,skyLight,fresnel),skyLight*.34+waterData[1].rgb,foam*.26*waterData[1].w);
                    surface.a=clamp(.24+absorb*.7+fresnel+foam,0.,1.);
                }
                float dist=1./max(.00001,gl_FragCoord.w*toEye.z);
                float dy=-dist*dot(toEye,rotation[1].xyz);
                vec2 falloff=vec2(haze[0].x,haze[1].x);
                vec2 density=vec2(haze[0].y,haze[1].y)*exp2(clamp((vec2(haze[0].z,haze[1].z)-haze[1].w)*falloff,-16.,8.));
                vec2 delta=clamp(dy*falloff*.69314718,-12.,12.);
                vec2 integral=(1.-exp(-delta))/max(abs(delta),.0001)*sign(delta);
                integral=mix(vec2(1.,1.),integral,smoothstep(.0001,.001,abs(delta)));
                float depth=max(0.,dist-air.x)*air.y+max(0.,dist-haze[0].w)*dot(density,integral);
                float fade=smoothstep(air.x,max(air.x+1.,fogFade),dist);
                float amount=min(atmosphere[2].a,mix(1.-exp(-depth),fade,clamp(air.w,0.,1.)));
                c=mix(c,clamp(atmosphere[2].rgb,0.,1.),amount);
                if(underwater[0].w>0.){
                    float vertical=1.-smoothstep(underwater[2].y,max(underwater[2].y+.001,underwater[2].x),dy/max(dist,.001));
                    float densityScale=1.+vertical*underwater[2].z+underwater[1].w;
                    vec2 ripple=(P*mat3(rotation)).xz/max(underwater[3].xy,vec2(.01,.01));
                    float caustics=sin(ripple.x*6.28+underwater[3].z)*sin(ripple.y*6.28-underwater[3].z);
                    c*=1.+(underwater[2].w+caustics*underwater[3].w)*(1.-underwater[1].w);
                    float pathLength=dy>0.?dist*clamp(underwater[0].w/dy,0.,1.):dist;
                    vec3 passThrough=pow(max(vec3(.001),underwater[0].rgb),vec3(.12*pathLength*densityScale));
                    c=mix(underwater[1].rgb,c,passThrough); c*=1.-underwater[1].w*.6;
                }
            }
            if(weatherScene)c*=sqrt(exposure);
            gl_FragColor = vec4(c,transparent>.5?surface.a:1.);
        }
        """;
}
