# Filling the world: sky, things and bigger gas

Agreed 2026-12-15. More to see and find between the asteroid fields and the gas clouds.

## Decided: the sky is the real galaxy

- The sky is not a painting. It is the generated galaxy seen from where the player is.
- The galaxy band comes from the real arm shape and the player's position. Inside an arm it is bright and wide;
  above the disc the spiral shows; at the rim half the sky is empty.
- Near stars are the real stars of the sectors around the player, in their class colours. They shift after a jump.
- Far gas clouds stay as they are drawn today: they already are the real clouds.
- It must be cheap: baked off the frame, rebaked after a jump, never worked out per frame.

## Built: rogue giants

- A lone asteroid 10–12 km across, with 65–70% ore by mass at default settings.
- Chart the sector to see its diameter on the map card. Scan the rock for its ores.
- See [world generation](../world-generation.md#rogue-giants) for placement and tuning.

## Decided: the sky's structure

- The core is a warm bulge that rises above the disc. It is light only: no rock matches it.
- Structure (knots, lanes, clouds, warmth, glow) comes from the arms and the seed, never from where the camera is.

## Built: the sky

What exists. Figures are client data in `content/visuals/sky.json`.

- **Far galaxy.** Light gathered along each direction through `GalaxyShape.Density` and `LayerFalloff`, the shape
  the map and the rock use. Baked into a cube map on workers.
- **Structure.** The same matter, broken up by the galaxy's own arms and its seed:
  - Young blue stars along each arm's crest, most in knots; a faint pink glow round the brightest knots.
  - Dust lanes on each arm's inner edge, dark clouds and filaments, in a thin layer that wanders off the plane.
  - The thin layer comes in puffs: its middle rises and falls and it swells and thins from place to place, so the
    dark rift and the band's edges are ragged, not straight lines.
  - Young and thin-layer stars lie in a layer of their own, thicker than the dust. The dust cuts a dark rift
    through them instead of the far thin layer piling up into one bright line.
  - Dust reddens what lies behind it: thin dust warms the light, thick dust blackens it.
  - Star clouds and gaps in the thin layer; older, warmer stars between the arms and toward the core.
  - A warm bulge round the core that rises above the disc.
  - Noise keyed by the seed in the galaxy's plane: the same for every player, fixed as you fly. Half a sector of
    travel changes under 12 % of the light: near dust and star clouds move against the far band.
- **Pink is not where the gas clouds are.** Cloud candidates occur in 6% of sectors everywhere, whatever the matter. The glow
  follows the young knots instead.
- **Near the eye** the glow fades out within about 10 sectors and the dust within 12: the stars drawn as points
  are the galaxy there. Dust from 12 sectors on is in front of the band, so it has dark clouds in front of it.
- **Grain.** The background pass sprinkles unresolved stars over the band, a fixed pattern on the sky. Its mean is
  the baked light, so the band keeps its brightness. How many cells hold a point follows the light: dense over the
  bright band, few and faint beside it. Gone where a point would be smaller than a pixel.
- **Stars.** The star of every sector near enough to show, each at a place inside its own sector, in its class's
  colour, paled toward white (`saturation`). At most 8,000; in the densest space about 6,900 are held.
- **Exposure.** A bake is shown against how bright its own sky is: the mean of its brightest 1 % of directions.
  Light is drawn by doublings over a black floor, so the band has dark sky beside it from inside, and the spiral
  reads from above with dark between its arms.
- **Star light.** A star is drawn by magnitude: its shown brightness to a power under 1. A sharp core a pixel or so
  across; the brighter ones a larger sprite with a soft halo that fades to nothing at its rim. In a jump the halo goes, the core makes the line.
- **Moving.** A new bake after half a sector of travel, cross-faded over 1.5 s. Stars are positions: they shift as
  you fly, stream past in a jump and fade in as they are neared.
- **Jumping.** One bake and one set of stars for where the jump ends, made while the drive charges. They are
  swapped in while the tunnel hides the sky, so the far side's sky is there the moment it opens. Through a wormhole
  or a rift they are swapped in while the exit is still a point. Nothing is baked for the way.
- **Cost.** A frame reads one cube map, adds the grain (four hashed points, no texture) and draws the stars.
  A bake costs about a third more worker time than the sky before the thin-star layer and the puffs (about 1.4 s
  on one core instead of 1.05 s, the mean of five places), most of it a third layer read each step. Its tables
  are built once a galaxy: about a second on one core, the first bake only.
- **Workers.** A bake is made in slices of a few milliseconds on at most half the workers, never all of them,
  so nothing else waits behind it. One no longer wanted is dropped.
- **The sector's own star** is still the sun: light and disc as before, from the sector's star class.

Not built, and not decided:

- A star as a place. A sector's star is a point until you enter its sector, then the sun at no distance.

## Decided: things

- Every thing gives a reason to fly there: a resource, a hazard or a sensor effect. Anything else is backdrop.
- Next, in this order:
  1. Dust lanes: thin haze between fields. Depth and a sense of speed.
  2. Comets: an ice body with a tail pointing away from the star.
  3. Ice belts: fields of ice outside cold clouds.
- Stations and wrecks come after the [ship rework](ships-rework.md) has a parts list.

## Built: gas clouds

- Ordinary diameters doubled to 64–90 km. Normal, cold and lightning clouds all use the same size draw.
- Both endpoints still clamp to one sector width. The default 80 km sectors give 64–80 km.
- Each sector now proposes a cloud with 6% probability, up from 4%. Separation still removes some.
- Generation 11 requires new worlds. See [world generation](../world-generation.md#decided-gas-clouds).

## Deferred

- Storm or radiation zones, crystal or exotic fields.
- Planets and stars as places.

## Open

Not decided. Ask; do not guess and build.

1. Planets: none, sky only (seen at real positions, never reached), or real places with gravity.
2. How large a huge cloud may get: today a cloud must stay within one sector of its anchor.
3. Whether to change the cap on rocks in gas (6,000 today).
4. What dust lanes do to sensors, if anything.
5. What a comet carries, and whether it moves.

## Open: the sky

Not decided. Ask; do not guess and build.

1. Where a sector's star is. The sky puts it at a place of its own inside the sector; the sun's direction in that
   sector is a separate draw. Leaving a sector, its star appears as a point somewhere else than the sun was.
2. How bright one star is beside another of its class. The sky draws it from the seed on the client; nothing else
   in the game knows it.
