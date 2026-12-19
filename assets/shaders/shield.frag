#version 450
#include "frame.glsl"
#include "hull_clip.glsl"
#include "gas.glsl"
layout(constant_id = 1) const bool maskOnly = false;
layout(constant_id = 3) const bool clearSpace = false;

// What the scene held just before the shields were drawn, colour and depth, copied for this pass alone. The shell
// bends the view through it a little; where the bent lookup would land on something in front of the shield, it
// does not bend there, so nothing in front is ever pulled onto the shield.
layout(set = 1, binding = 0) uniform sampler2D behind;
layout(set = 1, binding = 1) uniform sampler2D behindDepth;

layout(location = 0) in vec3 worldNormal;
layout(location = 1) in vec3 worldPosition;
layout(location = 2) in vec3 localPosition;
layout(location = 3) flat in vec4 look;
layout(location = 4) flat in vec4 ripples[4];
layout(location = 8) flat in vec4 rippleStrength;
layout(location = 9) flat in int cut;
layout(location = 10) flat in int own;
layout(location = 12) flat in vec4 patches[4];
layout(location = 11) flat in vec4 recovering;  // see ShieldInstance.Recovery
layout(location = 0) out vec4 outColor;
layout(location = 16) flat in int exhaustIndex;
layout(std430, set = 0, binding = 2) readonly buffer Exhaust { vec4 exhaust[]; };

// How shields look, from content/visuals/shields.json (ShieldLookConstants).
layout(push_constant) uniform Look
{
    vec4 calm;      // rgb: the calm colour; a: the rim's glow
    vec4 strained;  // rgb: the colour near breaking; a: pixels the rim bends what is behind
    vec4 collapse;  // rgb: the collapse's colour; a: how strongly a recovering shield's bands show
    vec4 ripple;    // speed, width, life, peak glow
    vec4 impact;    // contact patch radius, life, peak glow, minimum contact strength
} shieldLook;

float hash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise(vec3 x)
{
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
        mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y),
        f.z);
}

vec2 ripple(vec4 at, float strength, vec4 contactPatch)
{
    float age = at.w;
    float seconds = shieldLook.ripple.z;
    if (strength <= 0.0 || age < 0.0 || age >= seconds)
        return vec2(0.0);
    vec3 delta = localPosition - at.xyz;
    float d = length(delta);
    float spot = d / shieldLook.impact.x;
    float contactMask = 1.0;
    if (contactPatch.w > 0.0) {
        vec3 normal = normalize(contactPatch.xyz);
        float plane = dot(delta, normal);
        float edge = max(0.0, length(delta - plane * normal) - contactPatch.w);
        // A contact wave travels along the touching side, never through the hull to its back.
        // Keep the plane band for both the flash and its waves as the disk expands tangentially.
        contactMask = 1.0 - smoothstep(1.0, 2.0, abs(plane) * length(contactPatch.xyz));
        d = edge;
        spot = edge / shieldLook.impact.x;
    }
    float ring = (d - age * shieldLook.ripple.x) / shieldLook.ripple.y;
    float life = 1.0 - age / seconds;
    // A bright contact patch and two narrow wavefronts share the authoritative hit clock.
    float echo = ring + 1.8;
    float flashLife = max(0.0, 1.0 - age / shieldLook.impact.y);
    return strength * contactMask * vec2(life * life * (exp(-ring * ring) + 0.3 * exp(-echo * echo * 2.0)),
        flashLife * flashLife * exp(-spot * spot));
}

void main()
{
    if (hullCut(cut, own != 0, worldPosition))
        discard;

    float time = frame.dust.w;
    float online = look.x;
    float unstable = look.y;
    float collapse = look.z;

    // A fully online field covers every surviving fragment, regardless of the noise.
    if (maskOnly && online >= 1.0) {
        outColor = vec4(0.0, 0.0, 0.0, own != 0 ? 0.4375 : 0.375);
        return;
    }

    vec3 n = normalize(worldNormal);
    vec3 view = normalize(-worldPosition);
    float facing = abs(dot(n, view));
    float rim = pow(1.0 - facing, 2.5);

    // A slow drift of noise over the shell: the shimmer of the field.
    float drift = noise(localPosition * 0.8 + vec3(0.0, time * 0.3, time * 0.17));
    float fine = noise(localPosition * 2.6 - vec3(time * 0.5, 0.0, time * 0.4));
    float field = drift * 0.65 + fine * 0.35;

    vec2 hit = ripple(ripples[0], rippleStrength.x, patches[0]) + ripple(ripples[1], rippleStrength.y, patches[1])
        + ripple(ripples[2], rippleStrength.z, patches[2]) + ripple(ripples[3], rippleStrength.w, patches[3]);

    // Near breaking, broad slow waves roll across the whole shell, never a flicker.
    float wave = 0.5 + 0.5 * sin(dot(localPosition, vec3(0.55, 0.9, 0.4)) * 1.1 - time * 1.6 + field * 2.5);
    float waver = unstable * (0.35 + 0.65 * wave);

    // Charging back up, faint bands drift across the field: a quiet sign of the charge, never a flash.
    float bands = 0.5 + 0.5 * sin(dot(localPosition, vec3(1.7, 2.3, 1.1)) * 1.6 - time * recovering.z * 6.2831853 + field * 3.0);
    float shiver = recovering.y * bands * shieldLook.collapse.a;

    // Coming online, the field fills in through the noise; collapsing, it burns away through it.
    float present = online > 0.0 ? smoothstep(0.0, 0.25, online - (1.0 - field) * 0.75) : 0.0;
    float burning = collapse > 0.0 ? (1.0 - smoothstep(collapse - 0.15, collapse + 0.05, field)) * (1.0 - collapse) : 0.0;

    // Where the shield is not there at all (not yet faded in, or burnt away) nothing is written: no light, no
    // bend, no depth and no lens mark, so nothing drawn later and no jump lens takes it for something solid.
    if (max(present, burning) <= 0.001)
        discard;

    if(maskOnly) {
        outColor=vec4(0.0,0.0,0.0,own != 0 ? 0.4375 : 0.375);
        return;
    }

    // Charge falls gradually from neutral through amber to the red of a collapsing field.
    vec3 tint = mix(shieldLook.calm.rgb, shieldLook.strained.rgb, min(unstable * 2.0, 1.0));
    tint = mix(tint, shieldLook.collapse.rgb, smoothstep(0.55, 1.0, unstable));
    float glow = present * (0.008 + shieldLook.calm.a * rim + 0.025 * field * rim + 0.10 * waver * (0.4 + rim) + 0.05 * shiver * (0.5 + rim)) + present * hit.x * shieldLook.ripple.w;
    vec3 flashTint = mix(tint, vec3(1.0, 0.95, 0.8), 0.65);
    vec3 light = tint * glow + present * flashTint * hit.y * shieldLook.impact.z + shieldLook.collapse.rgb * burning * (0.35 + 0.8 * rim) * 1.4;

    // A contact exists only where the plume axis hit this shell. Nothing behind that entry is lit.
    int base = exhaustIndex * 25;
    int count = int(exhaust[base].x);
    if (count > 0) {
        vec3 streamLight = vec3(0.0);
        for (int i = 0; i < count; i++) {
            vec4 hit = exhaust[base + 1 + i * 3];
            vec4 normalStrength = exhaust[base + 2 + i * 3];
            vec3 color = exhaust[base + 3 + i * 3].rgb;
            vec3 delta = (worldPosition - hit.xyz) / hit.w;
            float plane = dot(delta, normalStrength.xyz);
            float radial = max(0.0, dot(delta, delta) - plane * plane);
            if (radial > 6.0 || abs(plane) > 1.5) continue;
            float flow = noise(delta * 2.5 + vec3(time * 0.35, -time * 0.45, time * 0.2));
            float splash = (exp(-radial * 3.0) + 0.35 * exp(-radial * 0.7)) * exp(-plane * plane * 2.0);
            streamLight += color * normalStrength.w * splash * (0.65 + 0.35 * flow);
        }
        light += present * streamLight / (1.0 + max(streamLight.r, max(streamLight.g, streamLight.b)) * 0.5);
    }

    // The bend: along the shell's normal as seen on screen, strongest at the rim and in a ripple, a few pixels at most.
    vec2 size = frame.lens.zw;
    vec2 across = vec2(dot(n, frame.cameraRight.xyz), -dot(n, frame.cameraUp.xyz));
    float pixels = (0.2 + shieldLook.strained.a * rim + 3.0 * min(hit.x + hit.y, 1.0) + 1.5 * waver + 1.2 * shiver) * (field - 0.35) * 2.0 * max(present, burning);
    vec2 here = gl_FragCoord.xy / size;
    vec2 there = (gl_FragCoord.xy + across * pixels) / size;
    // Reverse depth: greater is nearer. Any of the four texels the lookup blends that is in front of the shell
    // cancels the bend here.
    vec4 nearer = textureGather(behindDepth, there, 0);
    if (max(max(nearer.x, nearer.y), max(nearer.z, nearer.w)) > gl_FragCoord.z)
        there = here;
    vec3 bent = texture(behind, there).rgb - texture(behind, here).rgb;
    if(!clearSpace && frame.gas.budget.x>0.0 && there!=here) {
        float at=gasViewDepth(gl_FragCoord.z);
        float angle=2.0*frame.lens.x/frame.lens.w;
        // Ice glints stay where composition draws them, unbent (see gasGlintsOn).
        gasGlintsOn=false;
        vec4 thereGas=gasSegment(frame.gas,gasRay(there),at,gasViewDepth(texture(behindDepth,there).r),angle);
        vec4 hereGas=gasSegment(frame.gas,gasRay(here),at,gasViewDepth(texture(behindDepth,here).r),angle);
        bent=gasOver(thereGas,texture(behind,there).rgb)-gasOver(hereGas,texture(behind,here).rgb);
    }

    // The pilot's own shield in their hyperspace tunnel bends the old world only as much as the tunnel still lets
    // it be seen, by the coverage the tone mapper tunnels with, so the light it keeps there is its own.
    if (own != 0 && int(frame.ftl.x + 0.5) == 1)
        bent *= 1.0 - frame.ftlUp.w;

    // Added onto the scene: the bend's difference moves what is behind, the light adds on top. The alpha is the
    // lens mask, which only the second pass writes, by maximum and with the pilot's own shield drawn last: so it is
    // the nearest shield's, 0.375 another hull's and 0.4375 the pilot's own (ShieldComposite.OwnShieldMask), and the
    // own hull's 0.5 under it stays. Below 0.44 both count as "not the pilot's own hull" for the lenses.
    outColor = vec4(bent + light, own != 0 ? 0.4375 : 0.375);
}
