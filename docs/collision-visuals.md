# Collision visuals

What a crash looks like: dents in the parts and short sparks at the contact.
Both come from what the server records. No collider, picking shape, shield shell or figure reads them.

## Dents

- A dent bends the parts it reaches, on the GPU, from records the frame hands the shader. No mesh is rebuilt.
- The rule, the figures, the bounds and the cost: `docs/roadmap/ships-rework.md`, "P12c as built".
- The wire and the save: `docs/hosting.md`, "Dents"; `docs/save-foundation.md`, "Dents of parts (codec 28)".
- How to work on it: `AGENTS.md`, "Dents (P12c)".

## Sparks

- Hull against hull and hull against rock. The newest contact of a tick, sent with every hull record.
- `content/visuals/collision.json`: distances, pixel sizes and the spark budget. No settings-menu slider.
- Full within 400 m of the hull's bounding sphere, none beyond 800 m. From nothing at 8 pixels across to full at 16.
- At most 128 bursts at once, 0.35 seconds each, six streaks each. A full pool drops new bursts.
- A burst follows the contact's surface and the hull's velocity, worked out from time; nothing is simulated.
- Events take a baseline for a hull first seen, use up their sequence even when culled and end by server tick.
- They are opaque glowing ribbons that shrink, drawn with the world's depth. They do not follow a jump's clipping.

## Memory

- Sparks share the frame's dynamic triangle buffer with containers, ore chunks and a drone's lights:
  `frameVertices` (2,000,000) a frame slot. One draw is always kept for the sparks.
- The spark pool reserves 9,216 vertices for up to twelve streaks a burst; the default takes at most 4,608.

## Not checked by a test

- How a crash feels, and Windows.
