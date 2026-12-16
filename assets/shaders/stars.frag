#version 450

layout(location = 0) in vec2 corner;
layout(location = 1) in vec3 color;
layout(location = 2) flat in float stretch;
// x the star's size in pixels, y the sigma of its core in sprite units, z its halo's share.
layout(location = 3) flat in vec3 shape;
layout(location = 0) out vec4 outColor;

void main()
{
    // Distance from the star's core in sprite sizes. A stretched star is a line: flat along its length, with the
    // sprite's round falloff at its ends and across it.
    float along = max(abs(corner.x) * stretch - (stretch - 1.0), 0.0);
    float r2 = along * along + corner.y * corner.y;
    // A sharp core a pixel or so across, whatever the star's size, so a star is a point and never a blot; and a soft
    // halo that fills the sprite, brightest at the core and falling away steeply, so it is a glow round the point and
    // never a disc with an edge. A brighter star is a larger sprite, so its glow reaches further. A line in a jump
    // keeps its core and loses its halo, or every bright star would be a broad bar.
    float core = exp(-0.5 * r2 / (shape.y * shape.y));
    float edge = max(1.0 - sqrt(r2), 0.0);
    edge *= edge;
    float halo = shape.z * edge * edge / (stretch * stretch);
    // A long line spreads the star's light along it: it dims, so a sky of lines stays a sky and not a white wall.
    outColor = vec4(color * (core + halo) / (1.0 + 0.05 * (stretch - 1.0)), 0.0);
}
