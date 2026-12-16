// shape: fill, lumpiness, warp, lean; look: edge softness, knot density, wisp strength, veil density (GasCloudModule).
// halfSize.w: extinction per metre; motion.x: drift, y: weight of this draw (1: the whole cloud), z: wispiness (the
// world setting gasWispiness, 0 for solid clouds), w: distance (unused here); budget.x: view samples, y: level of
// detail (0 full, 1 middle, 2 far), z: fixture; tint.w: 1 when the far level leaves out the finest octave. fine: what
// a large cloud gains close to the camera (GasTiers), all zero for a cloud of ordinary size: x how strongly two
// further octaves break it into strands, y how far its steps are drawn toward the camera, z how far from the camera
// both reach, in x half-extents, w how much the nearest gas is thinned. motion.w: kind (0 normal, 1 cold, 2 lightning)
// plus four times one more than a slot: a lightning cloud's flash in gasFlashes, or the cloud a cold or normal one
// overlaps in gasPartners (GasConstants.KindCode).
struct GasData { vec4 center; vec4 halfSize; vec4 tint; vec4 motion; vec4 budget; vec4 shape; vec4 look; vec4 fine; };
// Per-frame constants shared by every scene shader. Positions are relative to the camera: the world is
// rebased around it every frame so single precision never has to represent a galactic coordinate.
layout(set = 0, binding = 0) uniform Frame
{
    mat4 viewProjection; // Camera-relative world to clip. Reverse depth: 1 at the near plane, 0 at infinity.
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraForward;
    vec4 lens;         // x: tan(half vertical field of view), y: aspect ratio, z: viewport width, w: viewport height
    vec4 sunDirection; // xyz: unit vector toward the sector's star
    vec4 sunColor;     // rgb: star light colour and intensity
    vec4 dust;         // xyz: camera position modulo the dust cell, w: time in seconds
    vec4 drift;        // xyz: camera velocity in m/s, w: speed
    vec4 grid;         // x, y: camera x and z modulo one kilometre; z, w: camera x and z modulo one sector
    vec4 gridPlane;    // x: plane height relative to the camera, y: sector size, z: opacity, w: exposure
    vec4 ftl;          // the viewer's own jump. x: drive kind (1 hyperspace, 2 wormhole, 3 rift), y: stage
                       // (1 drive working, 2 in transit, 3 arriving), z: progress through the stage 0..1, w: seed
    vec4 ftlAxis;      // xyz: the jump's axis, the hull's nose, in world space; w: how far the tunnel has streamed
    vec4 ftlUp;        // xyz: up across the axis; w: hyperspace, how much of the view the tunnel covers, 0..1;
                       // rift or wormhole, how far the camera is past the current opening, 0..1
    vec4 ftlEntry;     // the opening the hull flies into: xyz camera-relative centre, w radius in metres (0: none)
    vec4 ftlExit;      // the opening the hull comes out of: the same
    vec4 ftlShape;     // x: how far hyperspace stretches the stars, y: how far the entry is open, z: the exit,
                       // w: how much of the tunnel's or throat's light falls on the pilot's hull
    vec4 openings[16]; // rifts and wormholes seen from outside, four vectors each: xyz camera-relative centre and w
                       // radius fully open in metres; xyz the axis it faces (the hull's nose); xyz up across it; x
                       // drive kind (2 wormhole, 3 rift), y how far open 0..1, z seed
    vec4 clips[64];    // per followed jump (passage slot), two vectors: xyz a camera-relative point on the plane its
                       // opening cuts its own hull at, and xyz the plane's normal toward the hidden side (zero: none)
    GasData gas; // Nonzero sample budget only when gas is deferred to HDR portal composition.
    GasData gasPartners[8]; // The second cloud of each overlapping cold/normal pair (GasPartners).
    vec4 gasFlashes[8];     // Per lightning cloud: its deep stroke's place (box units) and light.
    vec4 gasBoltHeads[18];  // Per bolt (LightningBolts): bounds centre and radius; first segment, count, growth, slot;
                            // main channel light, fork light, light shed on the gas.
    vec4 gasBoltSegments[1536]; // Per segment: start and path length to it; end and fork depth.
    vec4 gasCold;           // Glints: brightness, cell edge in metres, share of cells, radius in metres.
    vec4 gasFlashLight;     // Flash colour; w its reach in x half-extents.
    vec4 gasBoltLight;      // Bolt colour; w its width in metres.
    vec4 gasBoltShape;      // Glow width in metres, glow amount, light reach in metres, tip brightness.
    vec4 gasFlashReach;     // x: the most a deep stroke's light reaches, in metres.
    vec4 gasKindTime;       // x: seconds, for glints to twinkle by; y: flash factor at the middle and far levels;
                            // z: cold halo strength; w: bolts in gasBoltHeads.
    vec4 gasQuality;        // The player's gas quality: x: pixels along a side one half-resolution texel covers (2 or 4);
                            // y: multiplies the full level's step count; z, w: x half-extents from the camera where the
                            // finest noise octave starts and ends fading out (equal: it never does).
    vec4 skyCamera;         // xyz: the camera in metres from the middle of the sector the sky's stars were made
                            // around (SkyDome); w: the edge of a sector in metres.
    vec4 skyStars;          // Stars: x the power of the distance in sector edges a star's brightness is divided by,
                            // y the brightness taken off it (at or under it a star is not drawn), z the brightest a
                            // star is drawn, w the distance in sector edges under which a star gets no brighter.
    vec4 skyStarSize;       // Stars: x the faintest one's size in pixels, y pixels gained per unit of the light it is
                            // drawn with (skyStarLight), z the largest size, w the sector edges over which the star of the sector
                            // the camera has just left fades in.
    vec4 skyBlend;          // The far galaxy: x how much of the second cube map shows over the first, 0..1; y 1 when a
                            // bake is shown, 0 while the far galaxy is left dark. Stars: z the distance in sector
                            // edges from which a star fades out, w the distance at which it is gone.
    vec4 skyStarLight;      // Stars: what is drawn is x times the shown brightness to the power y; z the width of a
                            // star's sharp core in pixels (its Gaussian's sigma); w how bright its halo is beside it.
    vec4 skyGrain;          // The far galaxy's unresolved stars: x cells of their lattice along a cube face's side, y the
                            // share of the baked light gathered into them, z a point's sigma in pixels, w how unequal.
    vec4 skyPoints;         // Grain: x the baked light at which every cell holds its point, y the least share of cells
                            // that do, w the power of the light that share follows. Stars: z how much of its class's
                            // colour a star keeps (0 white, 1 all).
} frame;
