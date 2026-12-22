// Draws a decoded picture into another one: turned upright, scaled, and in the target's own colours.
// Video keeps brightness apart from colour, and has only one colour for every four points.
// With EASY defined it leaves out what most pictures don't need: two halves, richer colours, and getting bigger. With BIGGER they always do.

cbuffer Settings : register(b0)
{
    float2 Across, Down;    // how far to move in the stored picture for one point to the right and one down
    float2 Origin, Unit;    // where the target's top left corner lies in it, and the size of one point when all of it is 1
    float4 Inside;          // the middles of its outermost visible points: left, top, right, bottom
    row_major float3x4 Mix;     // turns stored numbers into red, green and blue, or straight into what the target stores
    row_major float3x4 Back;    // turns red, green and blue into what the target stores
    row_major float3x4 Gamut;   // turns the camera's red, green and blue into ordinary ones
    int2 Taps;              // how many places to average, so that nothing flickers when the picture gets smaller
    int Light;              // 0: Mix is all it takes. Otherwise how bright the numbers are: 1 HLG, 2 PQ, 3 as usual
    int Tinted;             // what the target stores as brightness depends on the stored colour, too
    int Enlarge;
    int Weave;              // the picture was recorded as two halves, a moment apart
};

Texture2D<float> Bright : register(t0);
Texture2D<float2> Tint : register(t1);
SamplerState Smooth : register(s0);

// One triangle that covers everything.
float4 Everywhere(uint i : SV_VertexID) : SV_Position
{
    return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1);
}

float Stored(float2 p) { return Bright.SampleLevel(Smooth, clamp(p, Inside.xy, Inside.zw) * Unit, 0); }

float BrightAt(float2 p)
{
#ifndef EASY
    [branch] if (Weave) return (Stored(p - float2(0, 0.5)) + Stored(p + float2(0, 0.5))) / 2;
#endif
    return Stored(p);
}

// A colour sits level with the left one of its two columns, and between its two rows.
float2 TintAt(float2 p)
{
    float2 q = clamp(p / 2 + float2(0.25, 0), Inside.xy / 2 + 0.25, Inside.zw / 2 - 0.25);
    return Tint.SampleLevel(Smooth, q * 2 * Unit, 0);
}

// Catmull-Rom: keeps edges crisp when the picture gets bigger. Without the four corners, because they hardly count.
float Sharp(float2 p)
{
    float2 c = floor(p - 0.5) + 0.5, f = p - c;
    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f)), w1 = 1 + f * f * (1.5 * f - 2.5), w3 = f * f * (0.5 * f - 0.5);
    float2 w2 = 1 - w0 - w1 - w3, w12 = w1 + w2;
    float2 a = c - 1, b = c + w2 / w12, d = c + 2;
    float4 sides = float4(w12.x * w0.y, w0.x * w12.y, w3.x * w12.y, w12.x * w3.y);
    float middle = w12.x * w12.y;
    return (BrightAt(b) * middle + BrightAt(float2(b.x, a.y)) * sides.x + BrightAt(float2(a.x, b.y)) * sides.y
          + BrightAt(float2(d.x, b.y)) * sides.z + BrightAt(float2(b.x, d.y)) * sides.w) / (middle + dot(sides, 1));
}

float2 Offset(int x, int y, int2 taps, float2 across, float2 down)
{
    return ((x + 0.5) / taps.x - 0.5) * across + ((y + 0.5) / taps.y - 0.5) * down;
}

float Brightness(float2 p, float2 across, float2 down, int2 taps)
{
#ifdef BIGGER
    return Sharp(p);
#else
#ifndef EASY
    [branch] if (Enlarge) return Sharp(p);
#endif
    float sum = 0;
    for (int y = 0; y < taps.y; y++)
        for (int x = 0; x < taps.x; x++) sum += BrightAt(p + Offset(x, y, taps, across, down));
    return sum / (taps.x * taps.y);
#endif
}

float2 Colouring(float2 p, float2 across, float2 down, int2 taps)
{
    float2 sum = 0;
    for (int y = 0; y < taps.y; y++)
        for (int x = 0; x < taps.x; x++) sum += TintAt(p + Offset(x, y, taps, across, down));
    return sum / (taps.x * taps.y);
}

// How much light a screen would give for these numbers. 1 is white paper.
float3 Shine(float3 c)
{
    c = max(c, 0);
    if (Light == 1)
    {
        float3 s = c <= 0.5 ? c * c / 3 : (exp((c - 0.55991073) / 0.17883277) + 0.28466892) / 12;
        return s * pow(max(dot(s, float3(0.2627, 0.6780, 0.0593)), 1e-6), 0.2) * (1000.0 / 203);
    }
    if (Light == 2)
    {
        float3 e = pow(c, 1 / 78.84375);
        return pow(max(e - 0.8359375, 0) / (18.8515625 - 18.6875 * e), 1 / 0.1593017578125) * (10000.0 / 203);
    }
    return pow(c, 2.4);
}

// Bright lights are squeezed into what an ordinary screen can show. Skin and grass stay as they are.
float3 Calm(float3 light)
{
    const float from = 0.6, top = (1000.0 / 203 - from) / (1 - from);
    float most = max(light.r, max(light.g, light.b));
    if (most <= from) return light;
    float t = (most - from) / (1 - from);
    return light * ((from + (1 - from) * t * (1 + t / (top * top)) / (1 + t)) / most);
}

float3 Convert(float brightness, float2 tint)
{
    float3 c = mul(Mix, float4(brightness, tint, 1));
#ifndef EASY
    [branch] if (Light != 0)
    {
        c = Shine(c);
        if (Light != 3) c = Calm(c);
        c = pow(saturate(mul(Gamut, float4(c, 1))), 1 / 2.4);
        c = mul(Back, float4(c, 1));
    }
#endif
    return c;
}

float2 Place(float2 at) { return Origin + at.x * Across + at.y * Down; }

// For pictures of whole colours, as screens use them.
float4 Whole(float4 at : SV_Position) : SV_Target
{
    float2 p = Place(at.xy);
    return float4(Convert(Brightness(p, Across, Down, Taps), Colouring(p, Across, Down, (Taps + 1) / 2)), 1);
}

// The two halves of a picture for the encoder.
float Dark(float4 at : SV_Position) : SV_Target
{
    float2 p = Place(at.xy);
    float2 tint = 0.5;
    [branch] if (Tinted) tint = Colouring(p, Across, Down, (Taps + 1) / 2);
    return Convert(Brightness(p, Across, Down, Taps), tint).x;
}

float2 Hue(float4 at : SV_Position) : SV_Target
{
    float2 p = Place(float2(2 * at.x - 0.5, 2 * at.y));
    float brightness = 0;
#ifndef EASY
    [branch] if (Light != 0) brightness = Brightness(p, 2 * Across, 2 * Down, 2 * Taps);
#endif
    return Convert(brightness, Colouring(p, 2 * Across, 2 * Down, Taps)).yz;
}
