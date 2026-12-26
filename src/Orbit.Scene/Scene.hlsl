// Row-vector transforms match System.Numerics. Units are metres.
cbuffer Scene : register(b0) {
    row_major float4x4 viewProjection;
    row_major float4x4 inverseVP;
    row_major float4x4 world[5];
    float4 eye;    // xyz camera position, w = 1 for dark, 0 for light
    float4 guide;  // reference Y, grid spacing, visible count, ring radius in metres
    float4 color[5];
}
Texture2D baseColor : register(t0);
Texture2D specular : register(t1);
SamplerState material : register(s0);

struct Background { float4 position:SV_POSITION; float2 ndc:TEXCOORD; };
Background RoomVS(uint id:SV_VertexID) {
    Background b;
    b.ndc=float2(id==1?3:-1, id==2?3:-1);
    b.position=float4(b.ndc,1,1);
    return b;
}

float lines(float2 uv) {
    float2 delta=abs(frac(uv-.5)-.5)/max(fwidth(uv),1e-5);
    return 1-saturate(min(delta.x,delta.y)-.05);
}
float4 RoomPS(Background b) : SV_TARGET {
    float4 unprojected=mul(float4(b.ndc,.5,1),inverseVP);
    float3 ray=normalize(unprojected.xyz/unprojected.w-eye.xyz);
    float t=(guide.x-eye.y)/min(ray.y,-.0001);
    float2 ground=(eye.xyz+t*ray).xz;
    float2 uv=ground/guide.y;
    float falloff=saturate(-ray.y*5)*saturate(1-t/(guide.y*55));
    bool light=eye.w<.5;
    float3 sky=light ? float3(.981,.987,.995) : float3(.048,.068,.096);
    float3 floorTint=light ? float3(.892,.923,.957) : float3(.105,.145,.19);
    float3 c=lerp(sky,floorTint,saturate(.5-b.ndc.y*.4));
    float side=1-(light ? .014 : .15)*dot(b.ndc,b.ndc);
    float grid=max(lines(uv)*.48,lines(uv/5)*.93);
    c+=(light ? float3(-.235,-.208,-.166) : float3(.096,.139,.185))*grid*falloff;
    [unroll] for(int j=0;j<5;j++) {
        if(j>=guide.z) break;
        float2 delta=ground-world[j][3].xz;
        float r=length(delta);
        float radius=min(guide.y*.42,guide.w);
        float ring=1-smoothstep(.0,max(fwidth(r)*(light ? 1.7 : 1.25),.00005),abs(r-radius));
        float d=r/max(radius,.001);
        float glow=exp(-2*d*d)*falloff;
        c=lerp(c,color[j].rgb,(light ? 1.0 : .64)*ring*falloff);
        c+=(light ? (color[j].rgb-c)*.14 : color[j].rgb*.17)*glow;
    }
    return float4(c*side,1);
}

struct Vertex { float3 p:POSITION; float3 n:NORMAL; float2 uv:TEXCOORD; };
struct Surface { float4 position:SV_POSITION; float3 normal:NORMAL; float3 view:TEXCOORD1; float2 uv:TEXCOORD0; };
Surface BodyVS(Vertex v,uint id:SV_InstanceID) {
    Surface o;
    float4 pos=mul(float4(v.p,1),world[id]);
    o.position=mul(pos,viewProjection);
    o.view=eye.xyz-pos.xyz;
    o.normal=mul(float4(v.n,0),world[id]).xyz;
    o.uv=v.uv;
    return o;
}
float4 BodyPS(Surface v) : SV_TARGET {
    float3 n=normalize(v.normal), view=normalize(v.view);
    float3 l=normalize(float3(-.48,.88,.42));
    float3 albedo=baseColor.Sample(material,v.uv).rgb;
    float shine=specular.Sample(material,v.uv).r;
    float soft=saturate(dot(n,l));
    float rim=pow(1-saturate(dot(n,view)),3);
    float3 ambient=lerp(float3(.57,.61,.70),float3(.95,1,1.06),.5+n.y*.5);
    float3 diffuse=albedo*(ambient+.62*soft+.24*saturate(dot(n,view)));
    float gloss=pow(saturate(dot(n,normalize(l+view))),24);
    float3 rgb=diffuse+(.09+.34*shine)*gloss+float3(.145,.18,.24)*rim+.038*soft;
    return float4(saturate(rgb),1);
}
