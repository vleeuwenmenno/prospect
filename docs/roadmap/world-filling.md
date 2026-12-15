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

## Decided: things

- Every thing gives a reason to fly there: a resource, a hazard or a sensor effect. Anything else is backdrop.
- Next, in this order:
  1. Dust lanes: thin haze between fields. Depth and a sense of speed.
  2. Comets: an ice body with a tail pointing away from the star.
  3. Ice belts: fields of ice outside cold clouds.
- Stations and wrecks come after the [ship rework](ships-rework.md) has a parts list.

## Decided: gas clouds

- Ordinary clouds become twice as large.
- Clouds become 1.5 times as common: 6% of sectors anchor one, up from 4%.
- First the cost of drawing a cold cloud and an overlapping pair from inside comes down. Size goes up after that.
- This changes what a seed generates. Saved worlds break; the ship rework breaks them anyway.

## Deferred

- Storm or radiation zones, crystal or exotic fields.
- Planets and stars as places.

## Open

Not decided. Ask; do not guess and build.

1. Planets: none, sky only (seen at real positions, never reached), or real places with gravity.
2. How large a huge cloud may get: today a cloud must stay within one sector of its anchor.
3. The cap on rocks in gas (6,000 today) once clouds have eight times the volume.
4. What dust lanes do to sensors, if anything.
5. What a comet carries, and whether it moves.
