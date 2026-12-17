// Runs the production .cginc as C++ scalar math, with only the GPU fetch boundary
// supplied by this fixture. This is a CPU contract check, not a shader/GPU test.
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <vector>

struct float2
{
    float x, y;
    float2(float x_ = 0, float y_ = 0) : x(x_), y(y_) {}
};
struct float3
{
    float x, y, z;
    float3(float x_ = 0, float y_ = 0, float z_ = 0) : x(x_), y(y_), z(z_) {}
    float3& operator=(float s) { x = y = z = s; return *this; }
    float3& operator*=(float s) { x *= s; y *= s; z *= s; return *this; }
    float3 operator*(float s) const { return float3(x * s, y * s, z * s); }
    float3 operator+(float s) const { return float3(x + s, y + s, z + s); }
    float3 operator+(float3 o) const { return float3(x + o.x, y + o.y, z + o.z); }
    float3 operator/(float s) const { return float3(x / s, y / s, z / s); }
    float3 operator*(float3 o) const { return float3(x * o.x, y * o.y, z * o.z); }
};
inline float3 operator*(float s, float3 v) { return float3(s * v.x, s * v.y, s * v.z); }
struct float4
{
    union {
        struct { float r, g, b, a; };
        struct { float x, y, z, w; };
        float3 rgb;
        float2 xy;
    };
    float4(float r_ = 0, float g_ = 0, float b_ = 0, float a_ = 0) : r(r_), g(g_), b(b_), a(a_) {}
};
struct int3 { int x, y, z; int3(int x_, int y_, int z_) : x(x_), y(y_), z(z_) {} };
struct SamplerState {};
float saturate(float v) { return std::clamp(v, 0.0f, 1.0f); }
float frac(float v) { return v - std::floor(v); }
int clamp(int v, int lo, int hi) { return std::clamp(v, lo, hi); }
int min(int a, int b) { return std::min(a, b); }
int max(int a, int b) { return std::max(a, b); }
float4 lerp(float4 a, float4 b, float t)
{
    return float4(a.r + (b.r-a.r)*t, a.g + (b.g-a.g)*t,
                  a.b + (b.b-a.b)*t, a.a + (b.a-a.a)*t);
}
float referenceDecode(float v)
{
    return v <= 0.04045f ? v / 12.92f : std::pow((v + 0.055f) / 1.055f, 2.4f);
}
struct Texture2D
{
    int width = 1, height = 1, loads = 0, samples = 0;
    bool srgb = false;
    std::vector<float4> pixels {float4(1,1,1,1)};
    float4 Load(int3 p)
    {
        if (p.x < 0 || p.x >= width || p.y < 0 || p.y >= height || p.z != 0)
        {
            std::fprintf(stderr, "FAIL: fetch must clamp coordinates and use mip zero\n");
            std::exit(1);
        }
        ++loads;
        auto value = pixels[p.y * width + p.x];
        if (srgb)
        {
            value.r = referenceDecode(value.r);
            value.g = referenceDecode(value.g);
            value.b = referenceDecode(value.b);
        }
        return value;
    }
    float4 SampleLevel(SamplerState, float2, float)
    {
        ++samples;
        return float4(0.2f,0.3f,0.4f,0.5f);
    }
};

#include "PremultipliedColor.cginc"
#include "BorrowedTextureSampling.cginc"

int checks = 0;
void near(float actual, float expected, const char* reason, float tolerance = 0.00001f)
{
    ++checks;
    if (std::abs(actual - expected) > tolerance)
    {
        std::fprintf(stderr, "FAIL: %s: got %.9g, expected %.9g\n", reason, actual, expected);
        std::exit(1);
    }
}
void color(float4 actual, float4 expected, const char* reason)
{
    near(actual.r,expected.r,reason); near(actual.g,expected.g,reason);
    near(actual.b,expected.b,reason); near(actual.a,expected.a,reason);
}
void source(int width, int height, bool srgb, std::vector<float4> pixels, float kind = 1.0f)
{
    _UruiBorrowedTexture = kind;
    _UruiSourceSize = {float(width),float(height),1.0f/width,1.0f/height};
    _MainTex.width = width; _MainTex.height = height; _MainTex.srgb = srgb;
    _MainTex.pixels = pixels; _MainTex.loads = _MainTex.samples = 0;
}
int main()
{
    source(1,1,false,{float4(1,0,0,0.5f)},3.0f);
    color(UruiSampleMainTexture(float2(0,0)),float4(0.2f,0.3f,0.4f,0.5f),"owned path unchanged");
    near(float(_MainTex.loads),0,"owned path must not load borrowed texels");
    near(float(_MainTex.samples),1,"owned path uses caller-bound sampler");

    // Hidden green in a fully transparent texel must not bleed into red.
    // Post-filter premultiplication would return (0.25,0.25,0,0.5).
    source(2,1,false,{float4(1,0,0,1),float4(0,1,0,0)},1.0f);
    color(UruiSampleMainTexture(float2(0.5f,0.5f)),float4(0.5f,0,0,0.5f),"premultiply before interpolation");
    color(UruiSampleMainTexture(float2(-20,0.5f)),float4(1,0,0,1),"left clamp ignores repeat");
    color(UruiSampleMainTexture(float2(20,0.5f)),float4(0,0,0,0),"right clamp ignores repeat");

    // Texture2D data has its bottom row first; RmlUi UV zero names top row.
    source(2,2,false,{float4(0,0,1,1),float4(1,1,1,1),float4(1,0,0,1),float4(0,1,0,1)},1.0f);
    color(UruiSampleMainTexture(float2(0.25f,0.25f)),float4(1,0,0,1),"top-left row flip");
    color(UruiSampleMainTexture(float2(0.75f,0.75f)),float4(1,1,1,1),"bottom-right row flip");
    color(UruiSampleMainTexture(float2(0.375f,0.375f)),float4(0.625f,0.25f,0.25f,1),"four-tap bilinear weights");
    color(UruiSampleMainTexture(float2(-3,-3)),float4(1,0,0,1),"top clamp");
    color(UruiSampleMainTexture(float2(-3,3)),float4(0,0,1,1),"bottom clamp");

    // Compare every 8-bit channel with native's integer byte premultiply (uploaded linear=true -> kind=0).
    for (int alpha : {0,1,32,127,128,254,255})
    for (int channel = 0; channel <= 255; ++channel)
    {
        float premul = ((channel * alpha + 127) / 255) / 255.0f;
        source(1,1,false,{float4(premul,premul,premul,alpha/255.0f)},0.0f);
        auto value = UruiSampleMainTexture(float2(0.5f,0.5f));
        float expected = alpha > 0 ? referenceDecode(premul / (alpha / 255.0f)) * (alpha / 255.0f) : 0.0f;
        near(value.r,expected,"sRGB native-byte-premultiply equivalence",0.002f);
        near(value.a,alpha/255.0f,"alpha remains linear");
    }

    source(2,1,true,{float4(1,0,0,128.0f/255),float4(0,1,0,0)},1.0f);
    const float red = 0.250980392f;
    color(UruiSampleMainTexture(float2(0.5f,0.5f)),float4(red,0,0,64.0f/255),"sRGB transparent edge");

    // Linear/HDR source values must not be gamma-decoded or quantized to bytes.
    source(1,1,false,{float4(2,0.2f,0.12345f,0.5f)});
    color(UruiSampleMainTexture(float2(0.5f,0.5f)),float4(1,0.1f,0.061725f,0.5f),"linear source premultiplies in linear space");

    // Native top-row-first R8 monochrome glyph atlas (kind=6): no V-flip, R channel replicated to RGBA.
    source(2,2,false,{float4(0.25f,0,0,1),float4(0.5f,0,0,1),float4(0.75f,0,0,1),float4(1,0,0,1)},6.0f);
    color(UruiSampleMainTexture(float2(0.5f,0.5f)),float4(0.2f,0.2f,0.2f,0.2f),"R8 kind=6 fast sample reads R channel");
    color(UruiSampleTexture(_MainTex,SamplerState{},float2(2,2),6.0f,float2(0.25f,0.25f),1),float4(0.25f,0.25f,0.25f,0.25f),"R8 kind=6 fallback top-left no V-flip");
    std::printf("PASS: Linear shader CPU math contract (%d checks)\n",checks);
}
