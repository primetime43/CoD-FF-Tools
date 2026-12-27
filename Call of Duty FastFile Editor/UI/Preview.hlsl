// The vertex shader fetches a shared position stream. Animated poses only
// replace this stream. Static maps only change the camera during navigation.
cbuffer Camera : register(b0)
{
    float4 right;
    float4 down;
    float4 forward;
    float4 screen;
};

struct Face
{
    uint3 indices;
    uint color;
    uint light;
    uint flags; // 1 diffuse, 2 lightmap, 4 blend, 8 water
};

struct Attributes
{
    float2 uv;
    float2 lightUV;
    float alpha;
};

StructuredBuffer<float3> positions : register(t0);
StructuredBuffer<Attributes> attributes : register(t1);
StructuredBuffer<Face> faces : register(t2);
Texture2D diffuseMap : register(t3);
Texture2D lightMap : register(t4);
SamplerState tiled : register(s0);
SamplerState clamped : register(s1);

struct Fragment
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float2 lightUV : TEXCOORD1;
    float alpha : TEXCOORD2;
    nointerpolation float4 color : COLOR0;
    nointerpolation float4 lighting : COLOR1;
    nointerpolation uint flags : TEXCOORD3;
};

float4 unpackColor(uint argb)
{
    return float4((argb >> 16) & 255, (argb >> 8) & 255, argb & 255, argb >> 24) / 255.0;
}

float3 project(float3 p)
{
    return float3(dot(right.xyz,p), dot(down.xyz,p), dot(forward.xyz,p));
}

Fragment Vertex(uint id : SV_VertexID)
{
    Face face = faces[id / 3];
    uint index = face.indices[id % 3];
    Attributes input = attributes[index];
    float3 p = project(positions[index]);
    Fragment output;
    output.position = float4((p.xy - float2(right.w, down.w)) * screen.xy + screen.zw,
        0.5 - p.z * forward.w, 1);
    output.uv = input.uv;
    output.lightUV = input.lightUV;
    output.alpha = input.alpha;
    output.flags = face.flags;
    output.color = face.color == 0 ? 1 : unpackColor(face.color);
    output.lighting = unpackColor(face.light);
    if ((face.flags & 10) == 0 && face.light == 0)
    {
        float3 a = positions[face.indices.x];
        float3 ab = project(positions[face.indices.y] - a);
        float3 ac = project(positions[face.indices.z] - a);
        float3 normal = normalize(cross(ab,ac));
        if (normal.z < 0) normal = -normal;
        float diffuse = saturate(dot(normal,normalize(float3(-0.45,-0.65,0.75))));
        float intensity = (60 + floor(140 * diffuse));
        output.color.rgb *= intensity / (face.color == 0 && !(face.flags & 1) ? 255 : 200);
    }
    return output;
}

float3 applyLight(float3 c, float3 light)
{
    float3 lit = lerp(c / 12.92, pow((c + 0.055) / 1.055, 2.4), step(0.04045,c)) * light;
    return lerp(lit * 12.92, 1.055 * pow(lit,1.0 / 2.4) - 0.055, step(0.0031308,lit));
}

float4 Shade(Fragment input) : SV_Target
{
    float4 color = input.color;
    if (input.flags & 1) color *= diffuseMap.Sample(tiled, input.uv);
    if (input.flags & 2) color.rgb = applyLight(color.rgb, lightMap.Sample(clamped, input.lightUV).rgb);
    else if (input.lighting.a > 0) color.rgb = applyLight(color.rgb, input.lighting.rgb);

    if (input.flags & 12)
    {
        float alpha = color.a * input.alpha;
        clip(alpha - 0.001);
        return float4(color.rgb * alpha, alpha);
    }
    clip(color.a - 0.5);
    return float4(color.rgb,1);
}

// A full-screen triangle resolves the supersampled target before CPU readback.
float4 FullScreen(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
}

float4 Resolve(float4 p : SV_Position) : SV_Target
{
    int samples = (int)right.x;
    int2 origin = int2(p.xy) * samples;
    float3 color = 0;
    for (int y = 0; y < samples; y++)
        for (int x = 0; x < samples; x++)
            color += diffuseMap.Load(int3(origin + int2(x,y),0)).rgb;
    return float4(color / (samples * samples),1);
}
