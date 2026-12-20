# Ships at scale

How large ships stay fast. Ships are trees of parts (`roadmap/ships-rework.md`); the ships of blocks this page
used to plan were deleted in P11. Their stage notes and measurements are in the history before that change.

## Decided: data

- **A design never changes and is shared.** Many hulls point at one design.
- **A hull adds only two things:** which parts are alive (a bitset sized to its design) and, on the server, hit
  points per part.
- **A part is a stand-in block.** `HullDesign.OfParts` gives each part one entry, so a part's index is its block
  index in the alive bits, the block state store, the wire and the save.
- **Figures are read again from the live parts** each tick (`PartHull.Figures`); a hull that loses a part sheds the
  branch that hung on it (`PartBranches`).
- **Memory is taken when a hull appears, never at a loss.**

## Decided: limits

- **Parts a design:** at most `PartAdmission.MaxParts` (910, from the shield shell's vertex budget); the catalogue
  sets a lower limit for player designs.
- **Tanks and nozzles:** `PartAdmission.MaxTanks` 127, `MaxNozzles` 128.
- **Design bytes:** `partDesignBytes` in `content/net/editor.json` (3,869).
- **Catalogue:** 255 designs a server, growing only.

## Decided: network

- **Content must match to join.** Part catalogue, rules and evaluator version are hashed and compared at admission.
- **A design is named by the hash of its canonical bytes** and sent once per client. Hull records carry a short id.
- **Lost parts ride in the snapshot** next to the hull's position and repeat until the client confirms them. A gap
  asks for the full set on the bulk lane, which has its own byte budget.
- **A hull's pose is used only with the part set it belongs to.** A record the client cannot complete is held.

## Decided: collision

- **Each design has a search tree over its parts' oriented solids,** built once. Each hull knows which branches still
  have anything alive.
- **Work per contact is capped and the order is fixed:** server and client must pick the same contacts, so the cap is
  never a time limit.

## Decided: shields

- **A shield shell is the smooth closing of the parts' solids** (`PartShieldSurface`). Admission asks only whether it
  fits (`GeometryAdmission`, `PartShieldSurface.Fit`); the client builds the triangles on a worker.

## Open

- Large-hull tick performance is not yet measured for part ships.
- The slowest machine a full scene must run on. Working target until tested there: a MacBook Air M4 at 60 frames
  per second.
