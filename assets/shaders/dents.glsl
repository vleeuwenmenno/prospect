// The dents of a ship's parts (DentRecord in C#), in the frame of the part each one bends. A part's records lie one
// after another; record 0 is the look's figures: x how much of the depth is creases, y how far apart they lie as a
// share of the reach, z how much paint is lost.
// place: the struck point, w how far the dent reaches across the blow, below zero when the part has another after it.
// into: the way of the blow, w its depth in metres. across: a direction across it, w a whole number that seeds the
// creases plus how hard the blow was, under one.
struct DentRecord { vec4 place; vec4 into; vec4 across; };
layout(std430, set = 0, binding = 4) readonly buffer DentRecords { DentRecord records[]; } dents;

float dentHash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float dentNoise(vec3 x)
{
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(mix(dentHash(i), dentHash(i + vec3(1, 0, 0)), f.x), mix(dentHash(i + vec3(0, 1, 0)), dentHash(i + vec3(1, 1, 0)), f.x), f.y),
        mix(mix(dentHash(i + vec3(0, 0, 1)), dentHash(i + vec3(1, 0, 1)), f.x), mix(dentHash(i + vec3(0, 1, 1)), dentHash(i + vec3(1, 1, 1)), f.x), f.y),
        f.z);
}

// How far a point of a part moves, in the part's frame. struck: x how hard it was struck there, 0 to 1, y how much of
// that lies on a crease that stands out rather than in a fold beside one. Everything is worked out
// from the point's place about the dent, so a neighbour that has the same dent moves the same point alike.
// Dents that overlap share a point by how near it is to each, so together they are never deeper than the deepest.
vec3 dentAt(int first, vec3 point, out vec2 struck)
{
    vec4 look = dents.records[0].place;
    vec3 moved = vec3(0.0);
    float weight = 0.0;
    struck = vec2(0.0);
    for (int i = first; i < first + 16; i++)
    {
        DentRecord d = dents.records[i];
        float reach = abs(d.place.w);
        vec3 from = (point - d.place.xyz) / reach;
        // One and a half times as far along the blow as across it (Dent.Length).
        vec3 at = vec3(dot(from, d.across.xyz), dot(from, cross(d.into.xyz, d.across.xyz)), dot(from, d.into.xyz) / 1.5);
        float inside = 1.0 - dot(at, at);
        if (inside > 0.0)
        {
            float share = inside * inside;
            float crease = 1.0 - abs(2.0 * dentNoise(at / look.y + floor(d.across.w) * 7.31) - 1.0);
            moved += d.into.xyz * (share * share * d.into.w * (1.0 - look.x * crease));
            struck += share * share * fract(d.across.w) * vec2(1.0, crease);
            weight += share;
        }
        if (d.place.w > 0.0) break;
    }
    if (weight > 0.0)
    {
        moved /= weight;
        struck /= weight;
    }
    return moved;
}
