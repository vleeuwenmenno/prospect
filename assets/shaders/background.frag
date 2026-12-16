#version 450
#include "frame.glsl"

// The far galaxy as it is seen from where the camera is: light gathered along every direction through the galaxy's
// real shape, baked into a cube map on a worker (GalaxySkyBake) and baked again when the camera has moved far enough.
// Two cube maps, so a new bake fades in over the old one; at rest only one is read.
layout(set = 1, binding = 0) uniform samplerCube skyFirst;
layout(set = 1, binding = 1) uniform samplerCube skySecond;

layout(location = 0) in vec2 ndc;
layout(location = 0) out vec4 outColor;

uvec3 grainHash(uvec3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

// The far galaxy's unresolved stars: at most a point in each cell of a lattice fixed on the sky, so the baked light, a
// texel of which covers several pixels, reads as countless stars rather than a smooth glow. Each point has a
// brightness drawn for its cell, most faint and a few bright. How many cells hold their point follows the light: where
// the band is faint few do, each a little dimmer than where all do (the light to a power under one), so a faint
// stretch is mostly fewer stars, the dark sky beside the band is not sprinkled, and the grain is dense only where the
// band is bright. On average the whole is one: what it multiplies keeps its light.
// The lattice is a cube's faces, equal angles to equal steps, in the galaxy's axes, so it never moves with the camera.
// A pixel reads the four cells round it; where the points would be smaller than a pixel's share of a cell they are
// let go into the smooth light.
// One cell's point: placed in its cell, held by it with chance `held`, and given its brightness, over that chance, by
// the cell's hash; spread over sigma cells.
float grainPoint(vec2 p, vec2 cell, uint face, float spread, float sigma, float held)
{
    uvec3 h = grainHash(uvec3(uvec2(ivec2(cell)), face));
    if (float(h.z & 0xFFFFFu) * (1.0 / 1048576.0) >= held)
        return 0.0;
    vec2 d = p - cell - vec2(h.xy >> 8u) * (1.0 / 16777216.0);
    float draw = float((h.z >> 20u) + 1u) * (1.0 / 4096.0);
    return (1.0 - spread) * pow(draw, -spread) / held * exp(-dot(d, d) / (2.0 * sigma * sigma));
}

float skyGrain(vec3 dir, float light)
{
    vec3 a = abs(dir);
    vec2 uv;
    uint face;
    if (a.x >= a.y && a.x >= a.z) { uv = dir.yz / a.x; face = dir.x > 0.0 ? 0u : 1u; }
    else if (a.y >= a.z) { uv = dir.xz / a.y; face = dir.y > 0.0 ? 2u : 3u; }
    else { uv = dir.xy / a.z; face = dir.z > 0.0 ? 4u : 5u; }
    float cells = frame.skyGrain.x;
    vec2 p = (atan(uv) * (2.0 / 3.14159265) + 0.5) * cells;
    // A point's sigma in cells, from the angle a pixel spans: how far the direction turns to the next pixel, which,
    // unlike the lattice's own coordinates, has no seam at a face's edge.
    float sigma = frame.skyGrain.z * max(length(dFdx(dir)), length(dFdy(dir))) * cells * (2.0 / 3.14159265);
    if (sigma >= 0.3)
        return 1.0;
    float spread = frame.skyGrain.w;
    float held = clamp(pow(light / frame.skyPoints.x, frame.skyPoints.w), frame.skyPoints.y, 1.0);
    vec2 base = floor(p - 0.5);
    float sum = grainPoint(p, base, face, spread, sigma, held) + grainPoint(p, base + vec2(1.0, 0.0), face, spread, sigma, held)
        + grainPoint(p, base + vec2(0.0, 1.0), face, spread, sigma, held) + grainPoint(p, base + vec2(1.0, 1.0), face, spread, sigma, held);
    sum /= 6.2831853 * sigma * sigma;
    return mix(sum, 1.0, smoothstep(0.15, 0.3, sigma));
}

void main()
{
    vec3 dir = normalize(
        frame.cameraForward.xyz
        + frame.cameraRight.xyz * ndc.x * frame.lens.x * frame.lens.y
        - frame.cameraUp.xyz * ndc.y * frame.lens.x);

    vec3 color = vec3(0.0);
    float second = frame.skyBlend.x;
    if (frame.skyBlend.y > 0.0)
    {
        if (second <= 0.0)
            color = texture(skyFirst, dir).rgb;
        else if (second >= 1.0)
            color = texture(skySecond, dir).rgb;
        else
            color = mix(texture(skyFirst, dir).rgb, texture(skySecond, dir).rgb, second);
        color *= 1.0 - frame.skyGrain.y + frame.skyGrain.y * skyGrain(dir, dot(color, vec3(0.2126, 0.7152, 0.0722)));
    }

    // The sector's star: a hard disc with a wide glow.
    float toSun = dot(dir, frame.sunDirection.xyz);
    float disc = smoothstep(0.99985, 0.99994, toSun);
    float glow = pow(max(toSun, 0.0), 1400.0) * 0.9 + pow(max(toSun, 0.0), 90.0) * 0.03;
    color += frame.sunColor.rgb * (disc * 40.0 + glow);

    // The scene's alpha is the jump lens mask (see SceneRenderer); the sky starts it at zero.
    outColor = vec4(color, 0.0);
}
