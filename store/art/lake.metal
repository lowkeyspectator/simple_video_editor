#include <metal_stdlib>
using namespace metal;

// "Evening at the lake" from the demo footage (scene 3), framed for still pictures:
// a bigger sun, a darker sky and a finer boat that sails across the sun.
// Lengths are in scene units. (0,0) is the waterline right under the sun, y points up.
struct Args {
    float2 size;   // picture size in pixels
    float2 at;     // where (0,0) lies in the picture, in pixels from the top left
    float unit;    // pixels in one scene unit
    float boat;    // how far the boat is past the middle of the sun
    float t;       // moves clouds and ripples
    float vignette;
    float dusk;    // how much further the evening is along away from the sun
};

constant float2 SUN = float2(0, .165);
constant float R = .165;
constant float BOAT = .235;

float h21(float2 p) { float3 q = fract(float3(p.xyx) * .1031); q += dot(q, q.yzx + 33.33); return fract((q.x + q.y) * q.z); }
float vn(float2 p) {
    float2 i = floor(p), f = fract(p); f = f * f * (3 - 2 * f);
    return mix(mix(h21(i), h21(i + float2(1, 0)), f.x), mix(h21(i + float2(0, 1)), h21(i + float2(1, 1)), f.x), f.y);
}
float fbm(float2 p, int o) {
    float a = .5, s = 0; float2x2 m = float2x2(float2(1.6, 1.2), float2(-1.2, 1.6));
    for (int i = 0; i < o; i++) { s += a * vn(p); p = m * p; a *= .5; }
    return s;
}
float ridge(float x, float seed, float f, int o) { return fbm(float2(x * f + seed * 17.3, seed * 5.1), o); }
// 1 inside (e > 0), 0 outside, one pixel wide in between.
float inside(float e, float px) { return smoothstep(-.5 * px, .5 * px, e); }

float3 sky(float2 p, float t, float px, float dusk, bool sun) {
    float y = p.y + dusk * smoothstep(.16, 1.10, abs(p.x));
    float3 c = mix(float3(1., .56, .20), float3(.93, .33, .30), smoothstep(.02, .21, y));
    c = mix(c, float3(.47, .19, .44), smoothstep(.15, .38, y));
    c = mix(c, float3(.17, .11, .34), smoothstep(.32, .60, y));
    c = mix(c, float3(.06, .06, .21), smoothstep(.55, 1.05, y));
    float d = length(p - SUN);
    c += float3(1., .50, .16) * exp(-max(0., d - R) * 5.5) * .42;
    float n = fbm(float2(p.x * 1.15 + 1.38 - t * .007, (p.y + .37) * 8.), 7);
    float k = smoothstep(.50, .74, n) * smoothstep(.10, .26, y);
    float3 lit = mix(float3(1., .55, .30), float3(.46, .19, .42), smoothstep(.13, .52, y));
    c = mix(c, lit * (1.12 - .55 * smoothstep(.55, .85, n)), k * .75);
    float3 disc = mix(float3(1., .74, .22), float3(1., .94, .64), smoothstep(-R, R * .7, p.y - SUN.y));
    return sun ? mix(c, disc, inside(R - d, px)) : c;
}

float3 land(float2 p, float t, float px, float dusk, bool sun) {
    float3 c = sky(p, t, px, dusk, sun);
    float low = mix(.16, 1., smoothstep(.10, .80, abs(p.x)));   // the hills step aside for the sun
    for (int i = 0; i < 3; i++) {
        float b = (.040 - .012 * i + (.23 - .05 * i) * (ridge(p.x + 1.07 + i * 2., 11. + i, 1.2 + .6 * i, 7) - .36)) * low;
        float3 hc = mix(float3(.58, .24, .34), float3(.12, .07, .17), i / 2.);
        hc = mix(hc, float3(.20, .10, .27), min(1., 2.3 * dusk * smoothstep(.16, 1.10, abs(p.x))) * (1. - .5 * i));
        hc += float3(.55, .24, .08) * exp(-abs(p.x) * 2.4) * (.42 - .14 * i);
        c = mix(c, hc, inside(b - p.y, px));
    }
    return c;
}

// The boat in its own units: the mast stands at x = 0, the waterline is y = 0, the bow points right.
float4 boat(float2 q, float px) {
    if (q.y < -.02 || q.y > 1.2 || abs(q.x) > .7) return 0;
    float y = q.y, x = q.x;
    float deck = .070 + .030 * pow((x + .05) / .45, 2.);
    float bow = .37 + .15 * pow(clamp(y / .12, 0., 1.), .75), stern = -.41 + (.09 - y) * .45;
    float hull = inside(y, px) * inside(deck - y, px) * inside(x - stern, px) * inside(bow - x, px);
    float cabin = inside(y - .04, px) * inside(deck + .042 - y, px) * inside(x + .13 - (y - deck) * .35, px) * inside(.15 - (y - deck) * 1.4 - x, px);
    float mast = inside(.0075 - abs(x), px) * inside(1.13 - y, px) * inside(y - .05, px);
    float boom = inside(.0070 - abs(y - .176), px) * inside(.0 - x, px) * inside(x + .385, px);
    float stay = inside(.0028 - abs(x - .515 * (1.06 - y) / .945) * .88, px) * inside(1.06 - y, px) * inside(y - .115, px);
    float v = clamp((y - .19) / .89, 0., 1.);
    float leech = mix(.365, .018, v) + .050 * sin(3.14159 * v);
    float main = inside(-.012 - x, px) * inside(x + leech, px) * inside(y - .195, px) * inside(1.08 - y, px);
    float w = clamp((y - .17) / .80, 0., 1.);
    float jib = inside(.470 * (1.02 - y) / .85 - x, px) * inside(x - .030 - .045 * sin(3.14159 * w), px) * inside(y - .175 - .05 * (.45 - x) * step(x, .45), px) * inside(1.0 - y, px);
    float3 dark = float3(.105, .040, .110);
    float3 cloth = mix(float3(.50, .13, .17), float3(.27, .075, .15), clamp(-x / .36, 0., 1.));
    float3 front = mix(float3(.62, .19, .17), float3(.38, .10, .16), clamp(x / .40, 0., 1.));
    float4 c = 0;
    c = mix(c, float4(dark, 1), stay);
    c = mix(c, float4(front, 1), jib);
    c = mix(c, float4(cloth, 1), main);
    c = mix(c, float4(dark, 1), max(max(hull, cabin), max(mast, boom)));
    return c;
}

float3 lake(float2 p, constant Args &a) {
    float px = 1. / a.unit, t = a.t;
    float2 b = float2(a.boat, -.022);   // the boat floats a little in front of the far shore
    float3 c;
    if (p.y >= 0) c = land(p, t, px, a.dusk, true);
    else {
        float d = -p.y, z = 1. / (d + .035);
        float r = fbm(float2((p.x + 1.23) * z * 1.6, z * 2.4 + t * .55), 4) - .47;
        c = land(float2(p.x + r * .05 * (1. + 3. * d), d * .95 + abs(r) * .10), t, px, a.dusk, false) * float3(.84, .68, .78) * max(.22, 1. - .95 * d);
        // The sun's path: closed at the horizon, breaking into glints towards the viewer.
        float x = abs(p.x + r * .06 * (1. + 4. * d)) / (R * (.92 + .55 * d));
        float2 w = float2((p.x + 1.23) * 4.6 / (d + .10), 40. * log(d + .03) + t * .9);
        float ripple = .5 * fbm(w, 3) + .5 * fbm(w * float2(1.7, 1.45) + 31., 3);   // two sets of waves leave no large gaps
        float need = .22 + .24 * smoothstep(.0, .26, d) + .065 * smoothstep(.2, .55, d) + .11 * x * x;
        float gold = smoothstep(need - .03, need + .03, ripple) * smoothstep(1.7, 1.1, x);
        c = mix(c, mix(float3(1., .80, .34), float3(1., .56, .27), smoothstep(.02, .55, d)), gold * .92);
        // The boat's reflection breaks up in the same ripples.
        if (p.y < b.y) {
            float2 m = float2(p.x + r * .10 * (1. + 5. * d) - b.x, (b.y - p.y) * 1.02);
            c = mix(c, float3(.17, .05, .13), boat(m / BOAT, px / BOAT * 3.).a * .75 * smoothstep(.13, .03, b.y - p.y));
        }
    }
    float4 s = boat((p - b) / BOAT, px / BOAT);
    return mix(c, s.rgb, s.a);
}

kernel void draw(texture2d<float, access::write> out [[texture(0)]], constant Args &a [[buffer(0)]], uint2 g [[thread_position_in_grid]]) {
    const int N = 5;
    float3 sum = 0;
    for (int s = 0; s < N * N; s++) {
        float2 at = float2(g) + (float2(s % N, s / N) + .5) / N;
        float3 c = max(lake(float2(at.x - a.at.x, a.at.y - at.y) / a.unit, a), 0.);
        sum += c / (1. + max(0., max(c.r, max(c.g, c.b)) - 1.) * .8);
    }
    float2 v = (float2(g) + .5) / a.size - .5;
    sum *= (1. - a.vignette * dot(v, v)) / (N * N);
    out.write(float4(clamp(sum, 0., 1.), 1.), g);
}
