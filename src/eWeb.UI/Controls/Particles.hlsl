// The background of the new tab page. Compile with tools\Compile-Shader.ps1 after every change.
// Lengths are in device-independent pixels.
float2 Area : register(c0);
float2 Center : register(c1);
float4 Look : register(c2);      // radius, spacing, physical pixels per unit, unused
float4 Wave : register(c3);      // sine and cosine of the two wobbles of the ring
float4 RippleA : register(c4);   // centre, distance travelled, strength
float4 RippleB : register(c5);
float4 ColorA : register(c6);
float4 ColorB : register(c7);
float4 ColorC : register(c8);
sampler2D Input : register(s0);

// Whole numbers only. The compiler rearranges the sums differently for each neighbour, and with anything inexact
// a cell would get another dash depending on the side it is seen from.
float Shuffle(float x)
{
    x = (34 * x + 1) * x;
    return x - floor((x + 0.5) / 289) * 289;
}

float4 Dash(float2 p, float2 cell)
{
    float n = Shuffle(Shuffle(cell.x + 2) + cell.y + 2);
    float h = (n + 0.5) / 289;
    float k = (Shuffle(n + 1) + 0.5) / 289;
    float2 q = (cell + 0.15 + 0.7 * float2(h, k)) * Look.y;
    float2 d = q - Center;
    float away = max(length(d), 1);
    float2 u = d / away;

    // sin(3a + t) and cos(2a + s) without computing the angle.
    float wobble = 0.12 * (u.y * (3 - 4 * u.y * u.y) * Wave.y + u.x * (4 * u.x * u.x - 3) * Wave.x) + 0.08 * ((u.x * u.x - u.y * u.y) * Wave.w - 2 * u.x * u.y * Wave.z);
    float edge = Look.x * (1 + wobble);
    float o = (away - edge) / (Look.x * (away < edge ? 0.42 : 0.28));
    float glow = exp(-o * o);
    float2 w = float2(distance(q, RippleA.xy) - RippleA.z, distance(q, RippleB.xy) - RippleB.z) / 44;
    w = exp(-w * w) * float2(RippleA.w, RippleB.w);
    glow = max(glow, max(w.x, w.y));

    float2 r = p - q - u * glow * Look.y * 0.28;
    float2 local = float2(max(abs(dot(r, u)) - 2.6 * glow, 0), dot(r, float2(-u.y, u.x)));
    float inside = saturate((0.55 + 1.0 * glow - length(local)) * Look.z + 0.5);
    float alpha = inside * (0.16 + 0.8 * glow);
    float3 color = k < 0.5 ? lerp(ColorA.rgb, ColorB.rgb, k * 2) : lerp(ColorB.rgb, ColorC.rgb, k * 2 - 1);
    return float4(color * alpha, alpha);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 p = uv * Area;
    // Every dash stays within half a cell of where it started, so the four nearest cells are enough.
    float2 cell = floor(p / Look.y - 0.5);
    float4 result = Dash(p, cell);
    result = max(result, Dash(p, cell + float2(1, 0)));
    result = max(result, Dash(p, cell + float2(0, 1)));
    result = max(result, Dash(p, cell + float2(1, 1)));
    // Text stands in the middle of the page, so the dashes step back there.
    float2 middle = (p - Area / 2 + float2(0, 20)) / float2(400, 130);
    return result * lerp(0.3, 1, smoothstep(0.6, 1.5, length(middle))) * tex2D(Input, uv).a;
}
