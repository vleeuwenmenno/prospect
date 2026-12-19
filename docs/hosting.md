# Hosting and joining

How a game is opened to other players, how a password works, and what the game does with the listing server.
The listing server's own contract is in [listing-server.md](listing-server.md).

- Code: `src/Prospect.Game/Server/ServerHost.cs` (visibility, handshake, limits),
  `src/Prospect.Game/Protocol/Passwords.cs`, `src/Prospect.Game/Server/ConnectionLimits.cs`,
  `src/Prospect.Game/World/ContentIdentity.cs`, `src/Prospect.Game/Lobby` (announcer, server browser).
- Screens: New Game (hosting), Join Server (browser, direct connect, password prompt), the session-ended panel
  (password prompt) and the in-game menu (listed or not). All in `src/Prospect.Client/Screens`.

## Visibility

| Visibility | UDP listener | On the list | Who can join |
| --- | --- | --- | --- |
| `private` | none | no | Nobody. The host alone. A local game's default. |
| `unlisted` | yes | no | Anyone with the address. A dedicated server's default. |
| `public` | yes | yes | Anyone; it shows in the server browser. |

- A private game opens no socket. There is nothing to connect to.
- Unlisted and public can have a password.
- A dedicated server cannot be private.

## Hosting from the client

A hosted local game is the same server a local game always runs, with a UDP listener beside the in-process link.

- The host plays over the in-process link and is never asked for the password.
- Others join over UDP, by address or from the list.
- **The host needs a UDP port that others can reach** (default 27420): a public address, or a port forwarded
  on the router. There is no NAT traversal.
- The listing server does not check that a listed game can be reached.

In the client: New Game, then "Who can join". Unlisted and Public show the name, password, player slots and port,
and need a Discord sign-in before Start ([accounts](accounts.md)). Private does not. Join Server needs it too.
A start that fails (port busy, a name or password that cannot be used) comes back to the screen with the reason. In the
game, the `Esc` menu says whether a public game is listed right now.

A hosted game is not saved, and the screen says so. A private game is a saved world
([save-foundation](save-foundation.md)); a saved world lets in no remote player until the server can verify one.

The same from the command line:

```sh
make run ARGS="--host unlisted --host-name 'Ceres Station'"                 # joined by address
make run ARGS="--host public --host-name 'Ceres Station' --host-players 8"  # also on the list
PROSPECT_PASSWORD='open sesame' make run ARGS="--host public"               # with a password
PROSPECT_PASSWORD='open sesame' make run ARGS="--join 203.0.113.7:27420"    # join one
```

- Give the password in `PROSPECT_PASSWORD`. Arguments show in process lists; the environment does not.
- `--password <text>` still works. `make run` and `make server` then print none of the arguments, so the
  password stays out of the scroll-back and out of a captured launch log.
- `make -n` and `make --trace` print commands as they are. Do not use them with `--password`.

## Dedicated server

```sh
make server ARGS="--name 'Ceres Station' --visibility public"
PROSPECT_PASSWORD='open sesame' make server ARGS="--visibility public"
make server ARGS="--settings my-server.json"
```

The settings file may hold the server's own values under `"server"`, beside the world settings:

```json
{
  "hullStrength": 2,
  "server": {
    "name": "Ceres Station",
    "visibility": "public",
    "port": 27420,
    "maxPlayers": 16,
    "password": "open sesame",
    "listing": "https://prospect.mvl.sh",
    "limits": { "pendingPerAddress": 8, "pendingTotal": 32 }
  }
}
```

- An argument wins over `PROSPECT_PASSWORD`, which wins over the file.
- Prefer the environment variable or the file for the password: arguments show in process lists.
- A file with a password in it should be readable by the server's user only.
- A name is 1 to 48 characters after cleaning, the listing server's own rule.
- `limits` is optional; what it can hold is under [Connection limits](#connection-limits).
- Every new player starts in the starter, a ship built of parts. There is no flag for it. See
  [Part ships](#part-ships-protocol-82).

## The hello

The first message on a connection. Three fields, in this order:

| Field | Size | What |
| --- | --- | --- |
| Protocol version | 4 bytes | First in every version, so two builds can always say they differ. |
| Player name | 1 length byte, up to 48 bytes of UTF-8 | Cleaned on arrival. |
| Content identity | 16 bytes | What the client's shared content comes to. |

The server checks a hello in this order and stops at the first that fails:

1. The version is the server's. Else "game versions do not match".
2. A player slot is free. Else "server full".
3. With a password: the address is not locked out. Else "too many attempts", with the wait.
4. The name and the identity are both there. Else the connection is refused as a bad handshake.
5. The identity is the server's. Else "game files do not match" (`ContentMismatch`).

Then the player is let in, or, with a password, challenged.

- A hello that is refused costs the server no memory and no log line. Refusals are counted; see
  [Connection limits](#connection-limits).
- The host's own client, on the in-process link, goes through the same checks.

## Content must match

A client joins only with the same shared content as the server. The same version is not enough.
Both sides simulate from their own `content/`: with other block figures the same hull flies differently on each.

The identity covers:

- `content/blocks/cargo.json`: container unit edge, sizes, shapes and hull points.
- `content/blocks/blocks.json`: block types, flight rules, size rules, design limits and fixed collision budgets.
- `content/blocks/drones.json`: how drones leave a bay, hold, come home, fetch containers, and how many a player may have out.
- `content/rules/settings.json`: which world settings exist, their ranges and defaults.
- `content/rules/exploration.json`: jump, sensor and scan rules.
- `content/rules/rock_edits.json`: what a scrape of a rock may be, the cell size of its bricks, and how many edits
  and bricks a rock and a world hold.
- `content/rules/mining.json`: how a mining laser's beam turns into scrapes, when the ore it frees breaks off as a
  chunk, and how loose chunks behave.
- `content/galaxy/galaxy.json`: the galaxy rules and sector modules.
- `content/galaxy/interiors.json`: what is inside every asteroid (crust, veins, pockets).
- `content/net/blocks.json`: block recovery and bulk transfer bounds.
- `content/parts/industrial.json`: the part catalogue a ship built of parts is made from: boxes, nodes, mass and
  figures. It is in the save identity too: a saved part ship only fits the parts as they were.

It also includes the evaluator version, `ContentIdentity.EvaluatorVersion`, a number in code.

It leaves out:

- `content/visuals` and `content/input`: only the client reads them.
- `content/net/listing.json`: where the list is. A host may point at their own.
- `content/net/social.json` and `content/net/editor.json`: the server enforces its own limits and tells a
  client what it refused. A client's copy only shapes its interface.
- A world's settings: the server sends them in the welcome.
- Fleet mappings and all design files: the server supplies its catalogue after welcome.

How it is made:

- Each file is parsed and counts for what it says. Line endings, indentation and string escapes do not matter.
- A changed value or name, an added or removed entry, and the order of entries or properties all do.
- A number counts as written: `1` and `1.0` are different content.
- Each file goes in with its name and length, in the order the game loads them.
- The identity is the first 16 bytes of the SHA-256 of that, computed once when content is loaded.

What it gives:

- It catches accidents: a stale checkout, a retuned file, a mod on one side only.
- A refusal for content is not a wrong password. Nothing is counted against the address.
- With a password, other content is refused before any challenge. No password would help.
- The server logs its identity when it starts. A client that is refused logs its own. Compare the two.

What it does **not** give:

- **It is not a proof.** A changed client can send any identity. The server still decides everything.
- It is not part of the password proof. It is not secret, and the proof protects the password only.
- Shared rules are not sent. Ship designs are sent by canonical SHA-256 hash after welcome.

Bump `ContentIdentity.EvaluatorVersion` when the arithmetic that turns blocks into figures changes what comes
out and the files stay the same.

## Password

The password is never sent. It is not replayable.

1. The server makes a random 16-byte **salt** when it starts and derives its **key** once: PBKDF2-HMAC-SHA256 of
   the password (UTF-8) with that salt, 200,000 rounds, 32 bytes.
2. It answers every `Hello` that passes [its checks](#the-hello) with a `Challenge`: the salt and 32 fresh
   random bytes for that one connection.
3. The client derives the same key and sends a `Proof`: HMAC-SHA256, keyed with the key, of the text
   `PROSPECT password proof v1`, the protocol version (4 bytes, little-endian), the salt and the challenge.
4. The server computes the same and compares in constant time. One proof per connection.

What that gives:

- A proof answers one challenge. Overheard, it opens no other connection and no other server.
- A client without a password ends with "password required"; a wrong one with "wrong password".
- Wrong passwords are counted per address. Three are free; then each further one locks the address out for
  twice as long: 2, 4, 8 seconds, up to 5 minutes. A count is forgotten 15 minutes after the last one.
- The table holds 256 addresses. When it is full, addresses without a row share one.
- A handshake that goes silent is not a wrong password. It is ended by the clock; see
  [Connection limits](#connection-limits).

What it does **not** give:

- **It protects the password, not the traffic.** Game packets are not encrypted or signed. Anyone on the path
  can read and change them.
- Someone who relays a live handshake between a player and the server gets in with it.
- A weak password can be guessed offline by anyone who overhears one handshake. Use a long one.
- The bytes typed are compared. The composed and the decomposed form of one accented letter are two
  different passwords.

What stays in memory:

- The server keeps the key derived from the password, never the password. The key is cleared when the server
  is disposed.
- A client session lets go of the password once it has answered the challenge, been let in or ended.
- The client's launch options let go of it once the game has started. A hosted game's password stays in its
  hosting options, where the next game takes it from.
- That is all managed memory allows. The text itself cannot be overwritten: it stays until the collector frees
  it, and the command line, the environment or the settings file it came from still holds it.

## Connection limits

A connection is **pending** from the moment it is made until its player is let in or turned away.
One address cannot keep the door shut to others, and no amount of network input holds up a tick.

| Limit | Default | In the settings file, under `"server"`, `"limits"` |
| --- | --- | --- |
| Pending connections from one address | 8 | `pendingPerAddress` |
| Pending connections in all | 32 | `pendingTotal` |
| Connections one address may open | 20 at once, then 1 a second | `connectionBurst`, `connectionsPerSecond` |
| Time for the whole handshake | 5 seconds, by the clock | `handshakeSeconds` |

At the door:

- A pending connection has a slot of its own. It never holds a player's slot.
- The limits are checked before a connection gets a slot and before anything it sent is read.
- Over a limit, the connection is told how long to wait and closed.
- A pending connection may send its hello, then its proof. Anything else, an empty message too, closes it.
- The host's own client, on the in-process link, is not counted.

Players behind one address (a household, a LAN party):

- Eight can be in the handshake at the same moment. A handshake takes a tick, or a fraction of a second with a password.
- Twenty connections at once covers ten players who are each first told a password is needed.
- The listener starts one connection per address every 100 ms. A client told to wait asks again by itself.

Reading the network, every tick:

1. Handshakes that are out of time end. A server that is running slow gives nobody longer.
2. Each listener is read up to a budget: 1,024 packets and 256 KiB, plus 32 packets and 8 KiB per player slot.
3. What is still waiting stays queued, in order, for the next tick. Nothing is dropped by the budget.
4. A legitimate player's packets behind a burst are read a tick later. The simulation runs on time either way.
5. Each player gets separate unreliable and reliable allowances of 32 messages and 8 KiB per tick.
   Excess unreliable input is dropped; half a second of it removes the player.
   Reliable messages execute in arrival order, even after an input burst. Exceeding either reliable allowance
   disconnects immediately: one-shot commands are never silently dropped while the player stays connected.
   The listener's total budget is unchanged; packets beyond it wait in transport order for the next tick.

Refusals are counted, not logged one by one: one line in the log every 5 seconds says how many and why.
Refusing a connection allocates nothing.

What one address can still do:

- Hold up to 8 of the 32 pending slots, for as long as it keeps connecting.
- Lock out everyone else behind the same address, who share its limits.
- On a server without a password, join like anyone, once per connection, until the player slots are full.
  There is no limit on players per address: a LAN party needs them. Use a password to keep strangers out.
- Send more than the link can carry. Nothing in the game helps against that.

What many addresses can still do (a thousand, or one sender that forges them):

- Fill the door: a handful of addresses hold all 32 pending slots. Newcomers are told to wait. Players already
  in stay in.
- Use up the table of 256 addresses the connection rate is counted in. The rest then share one allowance.
- Fill the network layer's own table. RakNet gives a slot to anyone who sends the first datagram of its
  handshake and keeps it for 10 seconds; the game never sees these. One address is held to about 100 of them
  and the listener has 512 to spare. Some fifty forged datagrams a second fill it, and nobody new connects.
- Fill the budget every tick. Players' input is then read late, for as long as the flood lasts.

A host who needs more than this needs a firewall or a provider that filters floods in front of the server.

## The listing server, from the game's side

- The default address is in `content/net/listing.json` (`https://prospect.mvl.sh`). `--listing <url>` replaces it,
  `--listing off` turns it off, on the client and on the server.
- HTTPS is required. Plain HTTP is accepted only for this machine (`make listing`).
- Every request has a time-out and a size limit. Redirects are not followed.

A public server (dedicated, or a hosted local game):

1. Announces itself, then refreshes every 30 seconds with its token.
2. On a 409 (an entry from a crashed run) keeps asking every 30 seconds until that entry expires.
3. On a failure waits 5 seconds, then twice as long each time, up to 5 minutes. One log line per change.
4. Removes its entry on a clean shutdown, waiting at most 3 seconds for it.
5. Announces over IPv4 only: the list shows the address the announcement came from, and the game's transport
   is IPv4.

The server browser (`ServerBrowser`, shown by Join Server):

- Fetches the list for the game's own protocol version, off the render thread.
- Trusts nothing: at most 200 entries, names cleaned, lengths checked again.
- An address must be a literal IPv4 address in its normal form. Host names, IPv6 and odd spellings are dropped.
- Private and loopback addresses are dropped unless the listing server itself is on this machine.
- Nothing is sent to a listed game until the player picks it.

The browser screen:

- A name is drawn as text only, clipped to its column with "...". It is never a widget label, an id or a format
  string; a row's id is its index in the list. `##`, `###` and `%` show as typed.
- Japanese (kana, kanji, CJK punctuation, full and half width forms) draws with the bundled Noto Sans JP, merged
  behind every interface font.
- Any other character the interface font lacks shows as `?`, the font's fallback glyph, with that glyph's width.
  Emoji are not drawn.
- The list is sorted once per fetch: games with room first, then the busiest, then by name.
- Nothing marks any game as official.
- With the listing server turned off, the screen says so and shows only direct connect.

## Known limits

- No NAT traversal and no reachability check.
- IPv4 only: BRUTAL's RakNet binding carries no IPv6 addresses.
- The announced port is the port the game listens on. A router that maps another outside port lists the wrong one.
- The list takes at most 255 players per server; a larger server reports 255.
- The lock-out and the connection limits count by address, so players behind one address share them.
- A flood from many addresses, or with forged addresses, can keep newcomers out; see
  [Connection limits](#connection-limits).
- Game traffic is not encrypted or signed.
- Shared rules are compared and the list does not show them. Different ships are downloaded at admission.

## Optional central accounts

The optional [account backend](accounts.md) stores Discord accounts and friends beside the listing service.
The official client asks for a sign-in before joining or hosting unlisted/public; that is client policy only.
The game handshake does not attest an account; servers admit as before and roster names are not verified.
Party and chat keep session identities. A dedicated server needs no account service.

## Block state replication (protocol 22)

A pose names its block revision. Losses name the preceding revision and up to 16 block ids.
The receiver applies only contiguous new losses; duplicates do nothing. Gaps request the complete alive set.
Applied acknowledgements are explicit, per hull. Queuing a snapshot never acknowledges its damage.

- `HullRecord.MaxWireSize` is 218 B; loss-free records omit the 64 B of loss ids.
  A block acknowledgement datagram is at most 578 B (64 entries). It uses the unreliable receive allowance,
  after admission and the existing packet/byte limits; social and reliable command budgets are unchanged.
- Full-state chunks use `NetChannel.Bulk`, ordered independently on RakNet stream 1 (gameplay uses stream 0).
  Each chunk has 20 B of envelope and whole 8-B words; sends cost the per-client byte allowance, including headers.
- Shared defaults: 32,768 B per transfer, two simultaneous transfers, 65,536 B held recovery data per peer,
  one new request per 30 ticks, 600 ticks to finish and 1,024 outgoing bulk bytes per server tick.
  Failed sends retain their offset. Expired transfers release their slot; repeated requests restart recovery.
- Client storage holds at most 256 received hull states and 256 latest incomplete poses. Only known shared designs
  allocate state, sized by that design. Chunk size, offsets, revision, alive count and unused tail bits are validated.
  Published states remain separate until a matching pose arrives; no partial block set enters prediction.
- Loss history reserves four bytes per block when a hull is created, and lasts until the hull is released.
  It bounds retries without allocating on damage. Repairs and changing a hull's design are not part of this protocol.

## Admission catalogue (protocol 23)

Welcome enters `SessionState.Downloading`; no poses enter prediction until catalogue completion.
The client requests manifest id 255 after welcome, avoiding ordering assumptions between reliable streams.
The manifest carries count, pod, drone, starting-fleet indices, then each index's byte length and SHA-256.
At most 255 designs and 255 starting-fleet entries are admitted. Conflicting hash lengths fail.

- `DesignData` uses the bulk lane: 12-byte envelope (id, design byte, total length, offset, ushort chunk length).
  Manifest and design bytes share `BlockSender` slots, request throttling and outgoing byte budget with block recovery.
  Defaults remain 32,768 bytes, two slots, 65,536 held bytes, 30 request ticks, 600 timeout ticks and 1,024 bytes/tick.
- Validated configurable ceilings are 8 MiB per transfer and 64 MiB held; defaults are unchanged.
  Admission has one receive buffer and one decode worker; block recovery only starts afterwards.
  Refused sends keep offsets. Admission has a fixed hard deadline computed from aggregate bytes, request spacing and bounded retry slack.
- Cache matches use canonical hashes, regardless of local index order. Missing bytes are hashed, decoded and
  evaluated on one task worker. Bad hashes, malformed geometry and nonfinite figures fail admission.
  Shutdown cancels and joins this bounded worker. No arbitrary mid-session catalogue changes are supported.
- Successful admission creates a new `GameContent`; existing content and snapshot arrays are never rebound.
  `CatalogueReady` reliably unlocks server snapshots, initial rock deltas and roster publication.

The loader and canonical decoder both enforce the same shield admission before publication: the intact hull's
smooth shield shell must fit `surfaceVertices` and `surfaceIndices` within the builder's work limits, and is kept
with the design.
`blocks/blocks.json` includes surfaceVertices, surfaceIndices, geometryPairTests, shieldRoundness and shieldBlend; `net/blocks.json` includes catalogueBytes
and catalogueBoxes. Both files are hashed as shared content. Manifest totals include cache hits and duplicates.
Defaults: 196,608 encoded catalogue bytes, conservatively at most 8,192 decoded boxes (26 minimum bytes/box).
Admission deadline: timeoutTicks + 256 * (requestTicks + 1) + 4 * (catalogueBytes + 9500) / min(bytesPerTick - 24, 1000).
Transfer deadline: timeoutTicks + 4 * transfers * maxBytes / min(bytesPerTick - 24, 1000).
Integer divisions round down; timeoutTicks provides additional slack. Headers are included in the throughput
allowance. These fixed deadlines never extend with peer progress, so stalled peers cannot hold admission forever.

## Ship editor (protocol 26)

A player edits the hull they fly, in space. The server decides when, checks the design and replaces the hull.
`content/net/editor.json` holds the server's limits. It is not part of the content identity.
The client's editor (`B`) drives it through `PlayerInputBridge` and reads `SessionSnapshot.Editor`.

The edit:

- **Begin** names the player's own hull. Allowed when it is alive, piloted, not jumping and has gone
  `quietSeconds` (30) without damage. A refusal carries the reason and the seconds to wait.
- **Damage ends it.** So do leaving the hull, losing it, a jump order, cancelling and disconnecting.
  Other players do not block an edit. The hull is not protected while it is edited.
- **Commit** announces a design: its byte count and SHA-256. Chunks of at most 1,024 B follow on the bulk lane,
  each at exactly the offset the server has reached.
- **A damaged hull is refused** (`RepairFirst`, protocol 28) before a buffer, a check or the catalogue is
  touched, cached designs included: lost blocks or hull points, by `HullDesign.NeedsRepair`. The edit stays open
  for a repair. Asked again before a checked design is published.
- **Checked off the tick** by `DesignBytes.Decode`, the proof admission uses: hash, canonical form, limits,
  one kind of FTL drive, geometry admission, finite figures. Name, class, block size and colour must be the
  edited hull's.
- **Applied** when the owner's client can show the design. Every stage is checked again before it.

What a design need not have:

- **Thrust, torque or power.** A design needs a core. Without thrusters it lies still, without a gyro it does not
  turn, without a generator nothing runs. The server builds it all the same; the editor warns.
- **Thrust every way, or a tank for every part.** A direction no part faces away from cannot be pushed, and a part
  with no tank of its fuel never fires. Built all the same; the editor warns of both.
- **A shield with nothing to feed it** has a capacity and no charge. Nothing makes energy or shield from no power.
- **An FTL drive.** Without one the hull does not jump. Any number of drives of one kind (hyperspace, wormhole,
  rift) is fine, normal and compact alike; drives of two kinds are refused, in design files and the editor too.
- **A size the part's type allows** is required: `maxSide` in `content/blocks/blocks.json`, where a type has one.
  A larger block is refused like any size over the limits.
- **Room for every mounted thruster** is required: each on a whole face of a block that is there, clear of every
  block and every other mount, at most `maxMounts` (1,024) a design. A thruster sent as a block, or a block sent
  as a mount, is refused. Rules: [propulsion](roadmap/propulsion.md), "Face mounts".
- **At most 255 tanks** (`maxTanks`): a snapshot tells the pilot of every tank. One more is refused. A tank can
  be any size, so this bounds separate tanks, not fuel. Rules: [propulsion](roadmap/propulsion.md), "Fuel per tank".
- **At most 64 ore bins and 16 ore hoppers** (`maxBins`, `maxHoppers`): the pilot is told of every bin. One more is
  refused. A bin can be any size, so this bounds separate bins, not ore.
- Shipped design files still must fly (`HullDesign.Parse`): that check is for content, not for players.

Saved designs (client only):

- **Nothing on the wire.** A design saved on the player's computer is loaded into the draft and goes through Apply
  and every check above as any draft does.
- **Files are not trusted.** At most 8 MiB each, no links, at most 200 listed; anything wrong is "unreadable".
- **Names** become file names through `DesignStore.FileStem` only; writes go to a temporary file, then a rename.

Repair:

- **`Repair` names an open edit by its token** and carries nothing else. The server has the design.
- **The hull is rebuilt as the design it has**: every block back and whole, at the blueprint's hull points.
- **Same design number.** No upload, no check, no catalogue entry, no `DesignNotice`.
- **Same gates as a commit**, except that it is the one request a damaged hull is allowed: stale token, damage
  since the edit began, a jump, leaving the hull, `commitSeconds`.
- **A whole hull is refused** (`NoChange`). A shield that is down is not hull damage. `HullDesign.NeedsRepair`
  is the one test, for the server and for a client asking beforehand.
- **Free for now**, as building is. Shield and battery charge is kept, not refilled.
- The game side is `PlayerInputBridge.RepairEdit(token)`, behind the editor's **Repair ship** button. On a
  damaged ship the editor only shows, selects and repairs until the ship is whole.

What a server holds:

- `uploads` (2) designs at a time, over all players, in buffers taken at start: within `heldBytes`.
- Size, room in the catalogue and a free buffer are checked before a byte is copied.
- Chunks count against the sender's unreliable allowance. A dropped or misplaced chunk fails that upload.
- One check per held design on the thread pool. An edit that ends keeps its buffer until its check is done.
  Shutdown waits for the checks.
- `commitSeconds` (2) between a player's accepted commits, including cached designs; `uploadSeconds` (20) to arrive, `readySeconds` (20) for
  the owner's client, `peerWaitSeconds` (3) more for the other clients.

The catalogue grows:

- **Append-only.** A new design takes the next number, 255 at most. A number's bytes never change.
- **Same bytes, same number.** A design the catalogue has is not sent again and takes no number.
- **The hull's own design again is refused** (`NoChange`): it is no edit. A repair is asked for by name.
- **A full catalogue refuses the whole design** (`CatalogueFull`). The budgets are `catalogueBytes`,
  `catalogueBoxes` and the 255 numbers; every entry counts.
- **Nothing is removed** until the server stops, used or not.

Clients:

- `DesignNotice` (number, size, hash) goes to every admitted client, in order. A refused send is repeated.
- Missing bytes are asked for with `DesignRequest` and come on the existing bulk slots and budget. A client
  does not fetch the design it committed, or one in its own files. A partial download with no progress for
  `AdmissionTicks` restarts through the same rate-limited request path.
- One worker checks and decodes. The design goes at the end; known designs keep their numbers and objects.
- `DesignReady` is sent when the design is decoded **and** the renderer has installed its mesh
  (`PlayerInputBridge.ReportInstalledDesigns`). A client that could do neither says so.
- Until then the server sends that client no hull of the design. Nobody is paused and nothing reconnects.

Joining meanwhile:

- A manifest lists the designs of the moment the client asked for it, and never changes afterwards.
- Designs added later are announced after admission, like to anyone else.

The replacement:

- **A new hull with a new id.** The old one is removed only after the new one exists.
- Owner, pilot, heading, velocity and spin are kept. The grid stays where it was in space.
- Blocks are new and whole: building is free. Shield and battery keep their charge, up to the new capacity.
- A repair is this same replacement, by the design the hull already has.
- A jump order effective in this interval cancels the edit before replacement. Otherwise queued inputs are dropped.
  `EditorState` gives the old and the new id.
- The time without damage carries over, also into a drone a player steps out in. Editing an escape drone
  preserves its temporary identity: no further ejection, cleanup on leaving, and respawn at the spawn point.

Debug fill (protocol 54, temporary): `EditorRequestKind.FillTank` names up to 32 block indices of the edited hull's design
(`Editor`, at most 135 B) and the server fills each tank among them to capacity, then adds the hull's fuel up again.
It is on only when `ServerConfig.AllowDebugFill` is: a private local game sets it, a dedicated server needs
`--debug-fill`, and a hosted (unlisted or public) game from the client never has it. Every `EditorState` carries the flag, so
the editor shows the button only where it works. The edit must be the sender's and open, the token current, and every
block in range and a live tank, or nothing is filled (`FillRefused`); a player may fill once per quarter second
(`TooSoon`); where it is off the answer is `FillOff`. Remove with the button.

Sizes (protocol 54): `Editor` 135 B at most (a repair is 6 B), `EditorData` 11 B and its chunk, `EditorState` 19 B, `DesignNotice` 38 B,
`DesignReady` 3 B. A client sends one editor request and one `DesignReady` a tick; both are reserved in its
reliable allowance.

Known limits:

- The catalogue fills up. About 190 kB of designs fit beside the shipped ones, and then every new design is
  refused until the server restarts. Numbers are not reused.
- One client can fill it alone: nothing counts designs per player, only one commit every `commitSeconds`.
- The commit cooldown is kept per connection. A client that leaves and joins again may commit at once.
- A session without a renderer never reports a mesh, so it is sent no edited hull and cannot edit.
- A client that cannot take one design takes none after it: designs are numbered by their place.
- Inputs already on their way when the hull is replaced fly the new hull, as after a change of hull.
- For `peerWaitSeconds` at most, a client that is not ready does not see the rebuilt ship; it can still be hit by it.


### Internal shape encoding (protocol 27)

Canonical design bytes version 2 append one shape byte per block (0 box, 1–12 canonical wedges).
The minimum record is now 27 bytes; catalogue allocation checks use that bound.
Evaluator identity 4 includes half-volume statistics and shape-aware collision.
JSON version 3 carries canonical shape names; old JSON 1/2 files remain boxes.
Wedges are playable through the editor and take the smooth shield like any block; see
[wedges](blocks-at-scale.md#wedges-protocol-27).

## World generation settings (protocol 33)

The welcome carries asteroid settings by id through the existing world settings catalogue.
Server and client apply them before creating their seeded galaxy or generating any rocks.
`GameContent.WithSettings` applies `Galaxy.Under` and `AsteroidFieldsModule.Under` from original rules,
alongside `FlightRules.Under`; repeated applications never compound and other sessions stay unchanged.

- Controls and ranges: [World settings](../README.md#world-settings). They also work through `--set` and settings files.
- Missing entries in older settings files use catalogue defaults. The shared content identity covers this catalogue.
- The cap never raises the content's `maxPerSector`; settings do not raise placement attempts or field budgets.
- Changed geometry uses bounded placement: failed placements are omitted. Map counts are estimates;
  generated sector summaries use actual counts. Arrival clearance and resource availability remain enforced.
- Live defaults use the former maximum asteroid multiplier preset as 1×; seven multipliers accept up to 5×.
  Content and the absolute count maximum now allow 20,480 rocks per sector. Dense defaults may exceed old clipping.
  Radius stays within 0.75–6,000 m controls and field fit; occurrence and ore share cap at 100%, a rock's ore at `ore.maxOre` (70%).
  Placement has ten attempts per rock and can omit crowded rocks, even below the requested minimum.
  Protocol 33 separates this retuning; the frozen legacy fixture and block evaluator are unchanged.

World settings now have 48 slots (38 shipped); the maximum settings payload is 1,777 bytes.
Welcome's maximum grows from that constant; the server has a 64 KiB send buffer and RakNet grows its receive scratch buffer.
Shared sanitization bounds every endpoint and lowers a crossed minimum to its maximum before generation and after network reads.
The paired ranges and per-material rules are listed in the README. Material abundance weights only existing availability;
zero removes the material consistently from sector character and asteroid picks.

Protocol 36 and generation version 4 identify fields and clouds in world space; saves of older generation versions are refused, untouched.
The rules are in [world generation](world-generation.md): a field is anchored in the sector its centre lies in and reaches the sectors around it.
Field support follows four seeded transverse sections with smooth bends, varying widths and tapered ends.
Sparse outskirts follow that support rather than filling an enclosing ellipsoid.
`distribution.outskirts`, `width`, `bend`, `fade` and `jitter` tune this shape in galaxy content; `density` and `inGas` tune thinning and rocks in gas.
Field envelopes may overlap, but every rock passes its sector's bounds, arrival clearance and spacing against all rocks placed before it in that sector.
No rock is moved after acceptance. The frozen generation hash and live retuning hashes record this algorithm.

## Visual collision damage backend (protocol 33)

- The server retains at most 16 dents per hull, one strongest quantized profile per blueprint block.
  New blocks are dropped at capacity; existing profiles remain, and destruction frees slots. Physical damage is unchanged.
- Threshold, full-depth damage fraction and maximum inward fraction are shared content in `blocks/blocks.json`.
  Dents require post-shield collision damage. Asteroids and collision shapes never deform. Repair replaces the hull and clears dents and spark ownership.
- Cosmetic revisions are independent of loss revisions and input sequences. Each pose adds 26 bytes: visual version (4), spark sequence (4), authoritative tick (8), contact profile (10).
  A full dent payload is 161 bytes maximum, zero-padded to 168 bytes for the existing word transfer envelope (20 bytes); one chunk costs 188 bytes.
- `VisualState` uses the existing bulk slots, byte budget, timeout and request spacing. Transfers freeze bytes/version; acknowledgements request the latest missing revision again.
  Loss recovery preempts cosmetic transfers. Client installation is atomic; poses never wait for dents. Each acknowledgement is 13 bytes, at most 32 entries (418 bytes including header).
- Defaults remain two slots, 32,768 bytes per slot, 65,536 held bytes, 1,024 bytes per tick and one new request per 30 ticks.
  Two dirty hulls normally recover within two request intervals after catalogue admission; many dirty hulls share this finite service rate. Retries have no guaranteed latency under sustained congestion.

### Renderer contract (backend only)

`HullView.Visual` is an inline value copy owned by each `SessionSnapshot`; no simulation arrays are borrowed.
`Version` names the installed full state, not necessarily the latest advertised version. Read only `Dents[0..Count]`.
Profiles retain blueprint block indices; use the view's live block mask to hide destroyed blocks while a newer cosmetic revision is in flight.

- `DentProfile.Point(design)` returns hull-local coordinates relative to the immutable design pivot.
  `Face` uses `BlockShapes.Face` sides: +X, -X, +Y, -Y, +Z, -Z. Wedge slants use `BlockShapes.SlantSide`; absent faces are rejected.
- `U/65535` and `V/65535` multiply the face edges from corner 0 to corner 1 and corner 0 to the last corner.
  Triangles require U+V <= 65535. `BlockShapes.FaceNormal` supplies the outward normal.
- `Depth/255 * Content.Rules.DentMaxDepth` is the inward fraction toward the original solid centroid; geometry, pivots and physics remain unchanged in this slice.
  Equal quantized strength keeps the earlier profile. Versions saturate at uint.MaxValue; all profile writes then stop; the live mask still hides destroyed blocks.
- `Visual.Spark` carries independent sequence, authoritative world tick and localized contact/strength (`Contact.Depth`). Coalesced to the strongest hit per tick.
  First observation establishes a baseline, recovery never creates events, and publication suppresses events older than 30 ticks or ahead of the estimated server clock.
  Renderers must remember sequences by hull id and never replay the same sequence; a same-sequence stronger sample can refine an existing effect.
- Far clients retain all received profiles. The renderer culls detail by distance and projected size, independently of replication.
  Nearby dents and sparks are drawn from replicated profiles; `NeedsRepair` and the editor include dent-only damage.

Inline storage is 12 bytes per profile and 232 bytes per visual state on the tested runtime.
Contact records are 28 bytes: two 4,096-entry scratch arrays (229,376 bytes), plus 64 deferred 4,096-entry arrays (7,340,032 bytes) and 256 count bytes per field.
These are allocated when the field is provisioned, never during a contact. Transfer buffers reuse existing allocations; each replica reserves 256 inline visual states, and every hull view owns its copy (14,848 additional bytes for a 64-view snapshot, plus the same for the client's previous-view array).

## Pilot interval contract (protocol 33)

A snapshot at T contains state after world interval T; T also closes input acceptance through T.
Every eligible hull advances one HullSim.Dt per interval, regardless of packets or player count.

- Before the round, resolve control changes and orders effective in T, then editor lifecycle work.
- Capture participant handles, including generation. A drone created during the round waits until the next interval.
- Step hulls and collision candidates in authoritative slot order. Prediction retains that order for its known subset.
- Missing input means zero axes, boost off and dampeners on; the standing order, physics, jumps and cooldowns continue.

Input packets carry a server-issued control epoch and up to four complete records.
Each record carries a signed 64-bit target tick, diagnostic sequence, order id and full order definition.

- The server retains 32 target-tagged slots and accepts T through T+31 while preparing T.
- Older targets are discarded without retargeting; unseen future targets are accepted even after higher targets arrived.
- Validate the whole packet before mutation. Identical duplicates are harmless; conflicting targets mark the existing abuse budget.
- Receive limits remain unchanged. Packet arrival never advances simulation time.

A control change, ejection, destruction or editor replacement increments the epoch and clears input/order state.
Returning to an earlier hull still uses a new epoch. A usable authoritative pose resets client prediction.
The snapshot includes the epoch and applied order id.
Order ids use ushort serial comparison: forward differences below 32768 are newer, including rollover.
Repeated definitions do not restart completed orders or jumps.

The client samples at 60 Hz and retains 256 tick-tagged history slots.
Initial lead is ceil(smoothed RTT / 2 / Dt) + 3, clamped to 3–16 intervals.
These limits are fixed by this protocol, not independently configurable.
Lead increases leave explicit fallback gaps; decreases pause assignment while retaining current controls and order intent.
Transmitted targets never change.

Reconciliation restores authoritative T and replays every interval through the prediction horizon.
Assignment stops at the 32-slot window; silence for 256 client ticks requires a fresh usable pose.
Phase drift beyond eight intervals triggers bounded gap/wait correction.
Render-time estimation is separate from physics interval ticks; session clocks can be injected in tests.
Server late/fallback counters and client fallback/phase-reset counters are diagnostic state.

Unknown remote controls and omitted remote poses remain correction sources.
This contract does not promise exact prediction of another player's undisclosed intent.


### Damage during prediction lead

Protocol 33 snapshots include complete sparse health for each hull record: live damaged block ids and remaining HP.
Unlisted live blocks have intact HP; lost blocks still come through the existing revision/loss recovery contract.
Ids are sorted, unique and bounded by the design; values must be finite, positive and below intact HP.
A record carries at most 910 entries, derived from GeometryAdmission.MaxBlocks.

The client retains this health with the authoritative block state and copies it into a separate prediction store.
The same HullField/HullSim damage path may remove predicted blocks there.
Reconciliation restores the entire copy, including blocks, health, sums, collision branch counts and loss history.
Speculative losses never change published block sets, revision acknowledgements or the recovery replica.

A record without complete health uses aggregate-only prediction.
The server always supplies complete health; the flag also permits bounded parser/test fixtures without inventing block HP.

Health adds three fixed bytes plus six per damaged live block.
HullRecord.MaxWireSize is 5,712 bytes including visual metadata; actual sparse records are normally much smaller.
Snapshots remain at most 65,536 bytes and 255 hulls; the own hull is serialized first.
A full-health worst-case record allows at most eleven hulls in that packet.
Each connection resumes at its first unsent remote slot, draining overflow on intervening ticks as well.
A refused transport send does not advance that cursor; a new connection starts a fresh sweep.
With 50 ready hulls and successful delivery, a complete sweep takes five packets, plus at most two ticks
waiting for the next regular remote snapshot, below the 12-tick collision freshness window.
Larger fleets or packet loss can still exceed that window; this is not interest management or compression.
Client prediction therefore still cannot promise exact remote motion when poses or intent are missing.

Memory now includes independent prediction block states, not borrowed published blocks.
Each uses BlockStateStore.BytesFor(design, true), with pooled unmanaged storage reused during replay.
The fixed 256 held recovery poses also retain the inline sparse health payload (about 1.4 MiB).

## Dedicated saved worlds

Saved dedicated worlds are not joinable yet: every remote admission is refused until verified ownership exists.
This preserves state, but does not provide playable persistent multiplayer or portable owner identities.

- Without `--world`, the dedicated server remains unsaved.
- `--world <folder>` opens an existing world. A missing save is an error, never an implicit new game.
- `--world <folder> --create-world` creates only when no world exists. An existing compatible world is opened;
  conflicting seed/settings, damaged files and busy leases are refused, never overwritten.
- `--autosave <seconds>` requires `--world`: 1–3600 seconds, default 30, only while dirty. There is no manual-save option.
- The saved seed and settings are authoritative. Explicit `--seed`, file settings and `--set` must agree;
  omitted settings retain saved values. Normal setting parsing/clamping and last-assignment precedence apply.

### Startup and refusal

Launch seed/settings are validated against the decoded snapshot under the world's lease, before writable open
clears the clean-close mark. The same lease remains held through writable open and the store's lifetime.
A conflict releases the lease and leaves database, WAL and clean-close metadata unchanged.
Compatibility and structural storage checks also run before the launch validator and writable open.
The server owns the store after construction starts, including when construction fails.

### Stop and files

SIGTERM and Ctrl+C request a final save; the server waits up to 60 seconds for close, then disposes the store.
Store disposal can wait another 15 seconds. Give container shutdown at least 90 seconds.
Exit 0 means committed (or unsaved mode); checkpoint/backup degradation is separately reported on stderr.
Exit 1 means definite failure or startup failure; exit 3 means final commit is unknown or unfinished.
A clean-close mark alone does not prove checkpoint or backup success: read the shutdown diagnostics.
Use local filesystems with working locks. See [save-foundation.md](save-foundation.md) for the folder contract
and [releasing.md](releasing.md) for the nonroot container volume.

## Private saved-world account proof

An explicit `GameSession.RequestLocalClaim` uses a bounded in-process mailbox, not game transport messages.
`ServerConfig.AccountAuthority` configures the verifier service separately from advertisement, defaulting to `Listing`.
The client option `--account-authority` defaults to its listing configuration; `off` prevents account requests.
Only private saved local connections qualify. Remote connections cannot request a challenge or submit a proof.
The existing remote saved-world refusal is unchanged. No hosting unlock or player-facing claim UI is implemented.
Proof/authority/deadline rules are in docs/accounts.md; exact durable outcomes are in docs/save-foundation.md.

## Protected disk world identity foundation

Linux disk worlds now have an immutable P256 public key in database schema 2 and a separate `world.key`.
Snapshot codec 2 and its account/owner bindings are unchanged; older database schemas are refused without migration.
`SqliteWorldStore.Identity` exposes UUID, canonical 91-byte SPKI (base64), SHA256 fingerprint and key status.
Missing, malformed, mismatched or unsafe keys never regenerate; private gameplay remains loadable.
This status is an observation at open, not hosting authorization. Saved multiplayer remains locked.

- Key creation uses mode 0600 from the first byte, file flush and durable publication before database publication.
- Only Linux protection is supported. Windows and macOS creation are refused; copied worlds can open privately with status Unsafe.
- Automatic database copies are gameplay-only: they cannot recover a lost private key. Protected identity recovery artifacts are not implemented.
- Move or copy the complete stopped folder, preserving key permissions, to retain identity. A bare database is insufficient.
- Independent Claude security review remains required. No admission, TLS, key rotation or destructive recovery is included.

## Exploration foundation (protocol 44; scan hull and CancelScan: protocol 45)

The server owns scans and charts and filters dynamic live state by personal sensor coverage.
`rules/exploration.json` is shared content and participates in content identity.
The provisional values are in `roadmap/exploration.md`; extra equipment gives redundancy only.
The Prospector, the ship of blocks, has separate sensor and charting blocks; the Starter's cockpit senses and charts.
Equipment has the plating mass and hit points it replaces, preserving stock flight figures and geometry.

### Simulation and save contract

- A scan runs on the controlled hull while flight continues. Sector change or loss of its last charting block cancels it
  (`Cancelled`). A change of the controlled hull (or its loss) ends it as `Idle`: the scan belongs to the ship that
  began it (`ScanView.Hull`), and the player is told nothing of a ship they no longer fly.
- `CancelScan` (protocol 45) is the player's own cancel: it ends the sender's running scan as `Cancelled`. It only
  reaches the sender's scan, and with none running it changes nothing. The cooldown below starts as for any end.
- Completion records only that sector, its owner and authoritative survey tick. Repeat scans refresh that tick.
- Cooldown: when a scan ends (completed, refused for chart capacity or cancelled) the server records the sector and
  `scanCooldownSeconds` (`rules/exploration.json`, 10 s provisional, 0 turns it off, at most 3600) as `CooldownSector`
  and `CooldownUntilTick` in that owner's scan. A request for the sector in that cooldown is refused with
  `ScanState.Cooldown` and changes nothing else; it never moves the cooldown. One entry per owner: another sector can
  be scanned at once, and the next scan to end replaces the entry. Transient: loading forgets it.
- Permanent charts are bounded by content per owner; new sectors at capacity are refused, never evicted.
- `SectorChart` describes immutable geography under the saved seed, generator version and content identity.
  `ExplorationView.ChartFields` reconstructs field centers, axes and envelope extents without mineral composition.
- Charts survive snapshot codec 3. Transient scans and ship markers start empty after loading.

A chart never records a live occupant or later mining/construction/destruction.
`ChartFields` requires a retained chart and a caller-owned span of `AsteroidFieldsModule.MaxFieldsInReach` entries.
Field envelopes can cross the surveyed sector's walls; this does not chart those other sectors.

### Client contract for the map worker

`PlayerInputBridge.RequestScan()` and `CancelScan()` queue one one-shot intent (the latest wins; one message a tick).
The server refuses missing equipment, chart capacity or
a sector still cooling down (`ScanState.NoEquipment`, `ChartLimit`, `Cooldown`).
`SessionSnapshot.Exploration` owns its buffers; read only counted prefixes, as with hull views.

- `Scan`: state, the hull it belongs to (show it only while that hull is flown), sector, start and completion world
  ticks, and the cooldown (`CooldownSector`, `CooldownUntilTick`).
  Completed/refused/cancelled states remain until another request. `ScanView.CoolingDown(sector, tick)` is the one test.
  The client (`ScanRules`) keeps the scan key and the card's button from asking while it is cooling, and shows the time
  left; the server enforces it either way.
- `Charts[0..ChartCount]`: owner, sector and recorded world tick. Chart delivery is incremental; it never implies live coverage.
- `Contacts[0..ContactCount]`: hull, owner, design, last observed position/tick, live flag and loss tick.
- A lost ship marker freezes and expires after the content lifetime. It is not present in `SessionSnapshot.Hulls` or collision prediction.
- `ExplorationView.JumpEligibility(galaxy, from, target, flight, rules)` accepts a point or sector (its center).
  Pass the current hull position and live `FlightParams`, with `GameContent.Exploration`.
  It returns `Reason`, `CanIssueOrder`, `Charted`, `Blind`, distance, hit probability `Risk` and `MaximumDamageFraction`.

A station-class hull uses an indefinite stale marker; this repository has no generated station gameplay system.
The client map reads only this contract: charts (`ChartIndex`), contacts, scan state and owned hulls' sensor blocks.
The old session-local neighbour discovery is gone; a sector's name, star and fields show only from a chart.
The server reports a cancelled scan without its reason; the client infers it (sector, charting block; with neither changed the player cancelled).
The client draws coverage from owned hulls in `SessionSnapshot.Hulls` only: owned hulls past the 64 views are missed.

### Visibility and disclosure

Every owned hull contributes coverage in double-precision world coordinates, across XYZ walls.
Gas reduces equipped sensor reach by direction; the proximity sphere is unaffected.
Working sensors cover 5,000 m; even a sensorless hull covers the content-owned 250 m proximity radius.
A ship of parts covers the longest `sensor` figure among its live parts (5 km on a cockpit), never under 250 m.
Actual hull contacts remain visible for three ticks, keyed by full hull identity.
Ownership always discloses the owner's own ships, including remote ones without sensors.
Detection uses object centers. Visibility grants no remote-control permission and never charts a sector.

- Hull snapshots require visibility; block/dent recovery checks it at request admission and before each continued transfer.
- Asteroid changes require coverage of the current, generated or previously disclosed extrapolated center.
- Each party batch includes every member. Outside coverage, an explicit unknown flag accompanies zero design/sector/health.
- A reliable visibility mask removes lost hulls independently of sparse snapshots. Observed destruction removes the marker immediately.
  Older snapshots still update slots retained by the latest mask; newer snapshots may introduce newly visible slots.
- Newly visible asteroid changes arrive on a bounded repeated sweep. Losing coverage sends no later mutations.

The galaxy seed, deterministic natural geometry, mineral generation and admission-time immutable design catalogue remain disclosed.
During play, new designs are announced only when needed by a visible hull or visible pending edit.
A visible edit can wait for other clients to acknowledge publication; that wait exposes a timing side channel.
Catalogue indices are contiguous: revealing a later design also discloses preceding historical designs, not their live owners or locations.
Global player roster/count remain social information. The catalogue does not establish a hull's current existence or position.
This is dynamic-state filtering, not secure natural-data secrecy.
Collision prediction still generates baseline asteroids from the seed and can extrapolate already-disclosed asteroid motion.
Proximity and recent-contact coverage preserve collision prediction without working sensors.
Unseen later asteroid changes still require correction.
Galaxy vertical limits remain unfinished.

### Wire sizes and bounded work

Scan and CancelScan are 1 byte each. Exploration is at most 823 bytes: scan state/times, the cooldown sector and tick, and up to 32 chart records of 24 bytes.
Visibility is 13 bytes plus mask words and up to 32 destroyed full hull IDs; maximum 8,333 bytes.
Social envelopes add one validated unknown byte; the maximum is 818 bytes. Hello=1 and Reject=3 and their first fields remain unchanged.
Invisible tail capacity is omitted. Requests use existing admission/rate budgets; the client reserves one scan request per tick.

- Gather once after simulation; group coverage by owner. Equipment checks use precomputed design block indices.
  Editor announcements consume the previous mask. No spatial index yet.
- Visibility checks only the recipient’s owned hull volumes, plus recent contacts. Each client retains an 8 KiB mask and bounded per-slot identity/contact arrays.
- One asteroid sweep visits at most 32 deltas every 15 ticks (4 Hz); immediate collision updates retain their existing packet bound.
  Per connection, up to 16,384 rock identities and last-sent deltas suppress unchanged repeats. Unsaved worlds use the same 16,384-rock, 256-sector motion bound as saved worlds.
  At 16,384 deltas a full sweep takes 7,680 ticks; immediate new impulses do not wait for it.
- Chart delivery walks once after admission and resumes for additions/refreshes; scan changes send once. Idle sends nothing.
  Each tick visits at most the content chart limit and sends at most 32 matching records. Refused sends retry.
- Contact storage is bounded to 65,536 records (the existing hull-slot ceiling), keyed by full hull identity so slot reuse preserves stale markers.
  At capacity new markers are refused and `ContactsComplete` stays false for the session; live hull replication continues. The existing 64 rendered/predicted hull-view limit remains;
  chart/contact publication is separate, and packet/sweep limits still delay observations of large fleets.

Measured in Debug: 192 sensor-equipped hulls and 32 clients averaged 4.7690 ms per complete server/client round,
with zero managed allocations. Reinstating only the old gathering, equipment and editor-coverage paths measured 8.0873 ms.
The 128-hull/two-client case averaged 1.4640 ms with zero allocations. These are local measurements, not a thousands-of-hulls budget.
Release benchmark passed at 953 fps normal and 1,069 fps during resize, with zero process allocations.
Validation layers were inactive; Windows/macOS and interactive party presentation remain unverified.

### Jump navigation contract (protocol 39)

`JumpRules.Evaluate` in Prospect.Game is the shared range/risk function; the server checks every pilot and fleet jump.
Bounds are inclusive Euclidean XYZ distances, independent of sector walls and chart ownership.
`FlightParams.FtlMaxDistance` comes from the selected surviving drive block, following existing drive selection.
`rules/exploration.json` holds minimum, safe band and maximum blind damage; both files already participate in content identity.
Content evaluator version is 5. Snapshot codec stays 3: existing per-block HP stores damage; plots are transient.

- `PlayerInputBridge.PlotJump(ownHullId, point)` sends a bounded reliable intent, never a standing order.
- Read `SessionSnapshot.Exploration.Navigation`: `Hull`, `HasPlot`, accepted `Target`, and last `Refusal` with `ResultHull` identifying the affected ship.
  A failed plot retains the prior accepted target. A control change clears it; consume a plot only when `Hull` matches the current own hull. Feedback is sent only when changed; refused transport sends retry. It is sent only to that connection, never to observers.
- The UI worker should replace WorldView's local-only NAV assignment with this intent and consume the acknowledged target.
  On the existing NAV/boost chord, issue the existing `HullOrder { Kind = Jump, Target = acceptedTarget }` through `IssueOrder`.
  The server revalidates at that input's world interval; moving after plotting can make it too close or too far. Charging also cancels if drift or drive loss invalidates range.
- Owned unpiloted ships use existing `IssueFleetOrder`; ownership and piloted-state checks remain authoritative.
  Same-sector restrictions apply to taking control, not fleet orders (docs/direction.md).
- A jump order is never cancelled by input. `HullSim.InputEndsOrder` (shared) is the one test the client uses to
  send a cancel when thrust is present: it is true for a move order, never for a jump. The server reads no input
  for this, it applies the orders in the pilot records; only an explicit empty order (halt) cancels a jump before
  the drive fires. No wire change.
- Refusal enum: None, InvalidTarget, NoDrive, TooClose, TooFar, Busy.
  Busy means already in transit/arrival; changing a charging order keeps existing cancel-and-restart behavior.

The risk roll uses `JumpRules.DamageFraction` once on transition into transit; no extra pending damage is saved.
`Risk` is probability, `MaximumDamageFraction` is damage on a hit before the 10% intact-design floor.
Chart ownership is personal and checked at departure; sensor coverage does not count.
Damage is proportional across surviving blocks and never loses a block; other damage remains unrestricted.
Snapshots already replicate sparse block HP. Prediction receives authoritative damage normally; the UI shows an estimate.

PlotJump is 30 bytes (id, hull id, present flag, XYZ doubles); Navigation is 35 bytes, adding result hull and refusal.
Both use existing admitted-connection receive budgets. Only the currently controlled hull may be plotted.
Neither schema changes saved state. Existing WorldView NAV consumption and UI feedback are work for the UI worker.

## Shield recharge energy (evaluator 6)

- Shared `HullSim.Step` spends remaining energy on shield points after FTL and propulsion; see
  [provisional recharge rules](direction.md#decided-provisional-tunable-shield-recharge-energy).
- Evaluator 6 scales shield power with the world recharge multiplier, preserving MJ/point.
- Existing `blocks/blocks.json` identity covers emitter draw, recharge and restart multiplier (now 4).
- No message or saved-state layout changed. Offline state, shield charge and battery already carry recovery progress.

## Commented default settings

Copy `content/server/server-settings.jsonc` and pass `--settings <copy>`.
Both world values and the `server` object accept JSON comments and trailing commas.
The example lists every catalogue setting, unit, range and default, plus all supported server-file options.
A test checks every world default and parses the server options without warnings.
The container ships it at `/app/content/server/server-settings.jsonc`; use an explicit `--settings` argument to opt in.
CLI-only startup options are documented at the top; passwords are better supplied through `PROSPECT_PASSWORD`.
Sector size and gas ranges are saved world settings; they cannot change when reopening a world.
Drive blocks specify range in sectors, converted to metres by the shared hull evaluator (version 8).

## Decided (provisional, tunable): gas sensor contract

- Shared `GasSensors.Covers(galaxy, clouds, rules, sensor, target, equipped)` is the server test for live coverage.
  All existing coverage-gated channels use it. Ownership and recent collision contacts keep their exceptions.
- A target spends `distance + baseRange * gasOpticalPenalty * opticalDepth` of its base range.
  `opticalDepth` integrates `ExtinctionOf * max(0, 1 - ellipsoidRadiusSquared)` along the segment to the target.
  Each ellipsoid is centered at the generated cloud center, with radii `HalfSize * Shape.X` (content fill).
- The integral is analytic, with scalar double arithmetic and square roots; no shader noise, warp, lean, motion,
  or `gasWispiness`. Gas beyond the target costs nothing. This is a smooth gameplay envelope, not the visible fringe.
- `rules/exploration.json` sets `gasOpticalPenalty` to 1.0 (allowed 0–10), base range 5,000 m, proximity 250 m.
  The file already participates in shared content identity. The combined build uses protocol 44, generation 6 and unchanged save codec 3.
  Content evaluator is 9 (gas sensors plus sector-scaled drives), so an older executable with these files cannot claim the same sensor arithmetic.
  Existing content identities, including saved-world identities, change.
- `GasSensors.Reach` returns metres along any nonzero direction; `SampleReach` fills caller-owned doubles for
  caller-owned `Double3` directions (ring or elevations). It uses the same cost test, 24 bisections, keeping
  the covered endpoint (within 0.3 mm at 5 km). Apply the gas-free proximity sphere even without equipment.

Cloud inputs and costs:

- Own a `SensorGasCache(galaxy, baseRange)` per reader. Call `At(sensorPosition)` and consume its span before
  another cache call; do not retain it. The galaxy and range are immutable for the cache's lifetime.
- The server uses a 256-entry direct-mapped sector cache; entries collect anchors through `GasCloudQuery`,
  ultimately `GasCloudModule.TryGetCloud`. No generated sector slots are read. Hits generate nothing.
- At 5 km range / 20–160 km sectors each miss queries 125 anchors, enough for every sensor position in the sector,
  including neighbours' clouds. Cache collisions regenerate deterministically. Provisioning allocates; hits and misses do not.
- Range is supported through eight sector widths. Storage is bounded by 256 times the full anchor cube, so
  cloud lists cannot truncate. The production cube has 125 slots per entry (about 1.3 MiB of placement storage).
- Coverage rejects distance first and integrates only the target segment. Reach sampling is intended for display
  contours, not repeated inside the tick. Renderer/HUD integration is separate work.

Measured on the development machine with 192 sensor hulls around a huge generated cloud and 32 real in-process
clients: Release averaged 1.9641 ms/server tick, 3.0470 ms/full server-and-clients round, zero managed allocations.
The same crowded fixture under the parallel Debug suite averaged 21.7703 ms/server tick and 26.7547 ms/full round.
These include collision, replication and all other tick systems, not gas integration alone; they are not a
thousands-of-sensors guarantee. Final empty-scene/resize benchmarks passed at 239/268 FPS with zero process allocations
while other tests were running; earlier runs reached 1,456/885 FPS. Vulkan validation layers were inactive.

## New ships from a drone (protocol 42)

### Decided (provisional, tunable)

- Only an active player's controlled escape drone may request a new ship. The player stays in that drone.
- Building is free. `content/net/editor.json` sets `maxOwnedShips` to 16 (excluding escape drones),
  `newShipNameChars` to 32, `newShipDistance` to 50 m and `newShipClearance` to 5 m.
- Names are trimmed, 1–32 printable Unicode scalar values, unique among the owner's living ships,
  compared ordinally without case. Controls, formatting characters, invalid Unicode and unassigned characters are refused.
- The initial blueprint contains one unit-sized `newShipRoot` (`core`), with the pod's class, cell size and colour.
  A ship of parts starts as one `newPartShipRoot` instead: "Part ships built by players (protocol 83)".
- One candidate is tested 50 m ahead of the drone. It must fit wholly within the current sector and clear
  hull and asteroid bounding spheres by 5 m, including displaced rocks. No clear spot means refusal.

### Contract

`PlayerInputBridge.RequestNewShip(ReadOnlySpan<char> name, bool parts = false)` returns false for invalid text; true queues an intent.
`SessionSnapshot.NewShip` exposes `Status` (None/Pending/Created/Refused), `Reason`, `Hull`, and `Serial`.
Created gives the new hull id and an ordinary Open grant in `SessionSnapshot.Editor`, with a fresh token.
The hull snapshot may follow the reliable grant: the UI must wait until that hull is present before opening its draft.
The UI must track the granted hull, not OwnHull; Apply replaces the edited ship while leaving drone control unchanged.
Cancellation closes the edit but does not remove the created ship. Editing never protects it from damage.
The server has no special case: the client follows the closed edit with an ordinary control request (see Interface).
Switching control, losing the drone or ship, damage to the edited ship, or a jump ends the grant.

The request shares the editor envelope and receive/rate budgets; it is admitted only after the normal handshake.
A bounded editor worker constructs canonical bytes and checks them through `DesignBytes.Decode`.
Creation shares upload slots and commit cooldowns. Catalogue, ship and save capacity are checked before creation;
conditions and clearance are checked again after loading. Full catalogues refuse even a reusable design.
The catalogue only grows, including an unused entry if creation is cancelled after publication.
DesignReady still gates hull publication; CatalogueReady is never repurposed. Failed readiness creates no hull.
`CreateHull` gives the new ship its durable entity; its existing snapshot representation saves it normally.

Protocol 40 sizes: Editor at most 135 B (64 UTF-16 units for 32 Unicode scalars), EditorState 18 B.

Protocol 42 adds one flags byte to the snapshot header (25 B): bit 0 is set while the receiving client's own hull
is its escape drone, also after the drone was edited into another design. Only a drone may ask for a new ship, so
the client offers the New ship dialog only then (`SessionSnapshot.OwnIsDrone`). Protocol 75 uses bit 1 ("Lasers
wait for power" below). Other bits must be zero.

### Interface (decided)

- In the drone, the editor key (`B`) opens the New ship dialog and the key with Ctrl held edits the drone itself.
  In a ship the key edits that ship as before. Both are one binding (`ToggleEditor`).
- The dialog checks the name as it is typed with the server's rules and shows the server's refusal reason.
  Enter builds, Esc and Cancel close it; while the server works neither does, so a grant is never left unclaimed.
- Each press of the key in the drone brings up the `drone-edit` tip beside the dialog (hidden for good only if the
  player ticked "Don't show this again").
- Once created, the editor opens on the new hull (one root block) when that hull is in the snapshot. Apply rebuilds
  it.
- **Control after closing (decided).** When the player closes the edit of a ship just built, by Apply or by Cancel
  (editor key, Esc or the Cancel button), the client asks for control of that ship with the usual `Control` message:
  after Apply the replacement hull, after Cancel the ship as it was made. The same rules apply as to any switch: the
  hull is the player's and in the drone's sector, and the drone is removed. The request waits up to 3 s for the hull
  to appear in the snapshot. If it cannot be made the editor shows why (gone, or outside the sector) and the player
  stays in the drone. Only the New ship flow does this: an ordinary edit or a `Ctrl`+`B` drone edit never moves the
  player, and an edit the server ended (damage, jump, timeout) or that a change of ship ended does not either.
EditorState adds a creation status byte; other editor and design transfer sizes are unchanged.
Refusals include NotPiloting, BadName, DuplicateName, ShipLimit, NoClearSpot, CatalogueFull,
HullLimit, Busy, TooSoon, Jumping and the existing client-readiness/check failure reasons.

### Open

- Resource costs, shipyards, alternative spawn candidates, renaming, and remote reopening after cancelling the initial grant.

## Gas kinds and environment (protocol 44)

Generation 6 and content evaluator 9 cover cloud kinds, icicles and lightning sensing.
`HullRecord` gains one environment byte; its wire bounds grow by one.
See [the gas contract](gas-clouds.md#decided-provisional-tunable-kinds-and-renderer-integration) for flags, timing and renderer duties.
Settings capacity increases from 48 to 64; handshake and save bounds derive from that constant.
All new tuning is in existing shared files (`galaxy/galaxy.json`, `rules/settings.json`, `rules/exploration.json`).

## Scanning modules

Protocol 47 added reliable ModuleScan (33, 18 bytes) and ModuleSurvey (34). Protocol 48 gives each family its own cooldown tick,
and protocol 49 adds an asteroid's mix-ins to an observation,
so ModuleSurvey is at most 1143 bytes: a 95-byte scan header and up to eight 131-byte observations.
Requests pass admission, catalogue readiness and the normal receive/rate budgets before decoding.
Client reliable budgets reserve one module request; newer queued intents survive retries.

`PlayerInputBridge.StartGasScan(anchor)`, `StartAsteroidScan(RockRef)` and `PulseAsteroidLocator(LocatorFilter)` target the controlled hull.
Protocol 78 grows ModuleScan to 26 bytes by the advanced locator's filter: two diameters in whole metres and one bit a
resource of this galaxy. The server refuses a filter for a ship whose locator has none, a range the wrong way round,
and any ore bit this galaxy does not have, as `InvalidTarget`, before dispatching or cooling anything; no filter is kept.
An advanced pulse's observations carry the rock's radius for its marks; a basic pulse's carry none.
`SessionSnapshot.Modules` carries progress/refusals and personal retained observations; only Records[0..Count] is valid.
Each publication is filtered by owner on the server; clients also reject any foreign-owner record.
No party sharing, live tracking or additional generated-data disclosure is implied by retained knowledge.

Shared `blocks/blocks.json` contains all six tier multipliers and the three Common Mk I blocks.
`BoxHullSums` selects surviving equipment by quality, mark and block index; evaluator version is 10.
Each block draws 0.1 MW standby. Active scan power (6, 9 and 12 MW for Common Mk I) consumes stored energy after ordinary flight and shield spending.
Preparation/generation runs on a worker; active ticks, publication and capture allocate no managed memory.

One operation per owner and one cooldown per owner and family; loss/control change/jump/power failure can cancel it.
A pulse prepares at most 27 sectors within one sector-width radius and returns at most 256 candidates.
Partial explicitly means truncation or possible missing displaced rocks; candidates are range-checked at publication.
Each owner retains at most 1024 records; capacity refuses a whole completion without eviction.

Gas mixtures come from shared `galaxy/galaxy.json.gasComposition`: eight named gases, kind weights and purity bounds.
Eight local octants have seeded mixtures; cold favors water/ammonia, lightning ionised hydrogen/xenon.
Generation 7 added this natural data without changing placement/order.
Generation 8 adds asteroid mix-ins the same way: `resources[].partners`, `ore.maxOre` and `ore.mixIns` in `galaxy/galaxy.json`.
Frozen extended hash: `14592807372771131472`.

Save codec 5 stores observation owner, key, age, revision and observed values, mix-ins included; generated composition is not stored.
Load rejects invalid/duplicate keys, owners, times, values, unknown resources and nonexistent generated targets.
Active scans/cooldowns reset on load. Old incompatible saves are refused untouched; no migration is provided.
The galaxy seed still reaches clients, so owner filtering does not claim seed secrecy.
Full API, figures and limitations: [modules](roadmap/modules.md).

Active module spending is shared with client prediction through `ModuleScanRules.Spend`; `PowerFlow.Modules` contributes to total draw/net flow. The existing net energy readout includes it; a separate module tooltip row is UI follow-up.

## Fuel per tank (protocol 52)

- A hull's fuel is kept tank by tank. What it has of a fuel is its tanks added up.
- The snapshot header carries the receiving player's own tanks: a count byte, then four bytes a tank (kilograms,
  single precision) in the order of the design's tanks. A lost tank is sent as nothing.
  - 26 bytes with no tank, at most 1,046 (`SnapshotHeader.MaxWireSize`, 255 tanks).
  - 255 records without health and the largest header are 65,306 bytes, under the 65,536 of a snapshot.
- A figure that is no number or below nothing refuses the snapshot. The client brings the rest into each tank's
  capacity, and ignores a count that is not its design's.
- A design has at most 255 tanks: `limits.maxTanks` in `blocks/blocks.json`, which is hashed already.
  `DesignBytes.Decode` refuses one more.
- **What is disclosed:** nothing new. Nobody is sent another hull's tanks, not even the owner's other hulls.
- The client predicts its own hull with the server's flight code on these tanks. The server keeps kilograms in
  double precision, so the two can differ in a tank's last place until the next snapshot; whether a fuel is
  left, which is all flight reads, always agrees.
- Nothing refuels. A first spawn and an escape drone start with every tank full; a ship built new from the drone
  starts with every tank empty; a hull that replaces another (an edit or a `Repair`) gives each tank what the
  same tank of the old hull held. A new tank, and one a repair builds again, is empty.
- Content identity: evaluator 12, unchanged. No figure a design is evaluated to moved.
- Rules: [propulsion](roadmap/propulsion.md), "Fuel per tank".

## Face mounts (protocol 51)

- Canonical design bytes are version 4: after the blocks, a count of mounts and for each its type, its block, its
  face and two positions on the face. Nothing else on the wire changed.
- A hull has a mount exactly while it has the mount's block: no message, snapshot field or loss record names one.
- `DesignBytes.Decode` refuses a mount that has no room, mounts out of order, and more than `maxMounts`.
- Content identity: evaluator 12. `blocks/blocks.json`, which has the mount figures, is hashed already.
- Rules and figures: [propulsion](roadmap/propulsion.md).

## Propulsion and fuel (protocol 50)

- Every hull record carries four more bytes: the hull's `ThrustState` (three throttles from -127 to 127 along the
  hull's right, up and back axes, and a byte with a bit per fuel firing and a boost bit). A record without health is
  252 bytes; 255 of them still fit one snapshot. Bits no step writes, or a throttle of -128, refuse the record.
- The snapshot header carries the receiving player's own tanks. Since protocol 52 that is one figure a tank
  ("Fuel per tank" above).
- **What is disclosed:** every viewer sees which way a hull in view is pushed and which kinds of part fire, as it
  sees its position. Nobody is sent another hull's tanks, not even the owner's other hulls.
- The client predicts its own hull with the server's flight code on the server's tanks. Its other hulls are flown
  forward as if their tanks were full.
- Canonical design bytes version 3 added a facing byte per block. `DesignBytes.Decode` refuses a facing above 5 and
  a block larger than its type's `maxSide`.
- Content identity: evaluator 11. The figures are in `blocks/blocks.json`, which is hashed already.
- Nothing refuels. What a new or rebuilt hull's tanks hold is under "Fuel per tank" above. `Repair` on a whole
  hull answers `NoChange` whatever the tanks hold. Tanks never hold back a commit.
- Rules and figures: [propulsion](roadmap/propulsion.md).

## Wreckage (protocol 55)

- Owner zero in an ordinary hull record means an unowned wreck; no record bytes changed, including MaxWireSize.
  Wrecks use existing visibility, block recovery and snapshot continuation. Own hull is still sent first.
- Creating wrecks is limited to 255 total hulls and existing save bounds. Existing wrecks are evicted oldest first
  for room; if owned hulls occupy the budget, detached excess is discarded. The design catalogue does not grow.
- Reliable message 35 is 9 bytes: id, signed 32-bit lifetime minutes, signed 32-bit per-sector cap.
  Bounds are 0–1440 minutes and 1–255 wrecks. Zero lifetime means never expire.
- Only an active, admitted in-process connection may request changes, after normal receive budgets.
  Applied values broadcast reliably to every admitted client, including late joiners, and persist in saves.
- Shared evaluator 14 derives live COM and COM inertia. Flight and prediction use the same origin integration.

### Moving FTL transit (protocol 57)

- Visible transit records retain `Order.Target` for every viewer; other foreign orders still hide destinations.
- `HullRecord` already carries phase, Double3 position, destination and transit clocks. Its byte bound is unchanged.
  The existing 255-record budget still applies.
- `ServerHost.MaySeeHull` owns disclosure for ordinary and travelling hulls. Transit uses ownership or current
  sensor coverage, without the brief collision-contact exception. No party or friend bypass exists.
- Prediction steps the same `HullSim` transit as authority. It does not invent a second travel clock.
- `ftlSpeedKmPerSecond` is a world setting, also accepted by the server settings file; default 40, bounds 1–400.

### Cargo holds (protocol 58, save codec 12)

- `blocks/cargo.json` (geometry, shell health and resource density) participates in the shared handshake identity.
- Reliable message 36 carries the controlled hull's hold on change: 15-byte header, up to 255 24-byte records (6,135 bytes).
  Other hulls' holds are not sent; the existing 255-hull snapshot maximum is unchanged.
- Editor request kind 6 adds one debug container (12 bytes). It requires an in-process local connection and
  `AllowDebugFill`, an open current edit of the controlled hull, a live rack, valid content choices and space.
  Requests are limited to one per quarter second, shared with tank filling. Remote clients cannot use it.
- Codec 12 retains moving FTL and adds bounded holds and original cargo rules. Invalid saves refuse; a cargo-only
  retune repacks under current rules and logs every dropped container. Other simulation changes remain incompatible.

### Free containers (introduced in protocol 59, save codec 13)

- Free containers use a separate fixed pool of 256, with content cap 64 per sector. They never consume a hull record.
- Reliable message 37 sends sensor-visible containers at 10 Hz: 11-byte header, 104 bytes per container,
  maximum 26,635 bytes per set (266,350 payload bytes/s per fully interested client). Empty sets withdraw contacts.
  Sensor/gas coverage is shared with `MaySeeHull`; containers have no ownership or brief-contact bypass.
- Editor request kind 7 jettisons one container (24 bytes). Remote clients may use it after admission.
  An open edit token, owned controlled hull, matching live rack, selected slot and current hold tick/revision are
  required. It shares the quarter-second fill rate limit. It does not require the local debug-loading flag.
- `blocks/cargo.json` also owns contact budget, sector cap, shell collision mass, restitution and release speed.
  It also holds the `tractor` guidance figures (staging margin, tolerances, speeds, time-outs); they are server physics only.
  `containerLifetimeMinutes` is a creation setting, 0–1440, default 60; zero never expires. No live edit message.
- Codec 15 retains the pool, pickup-ready tick and durable claim owner separately from hulls. Older layouts are refused untouched; no migration.

### Tractor claims (protocol 60)

- Free-container message 37 adds ten bytes per body: pulling hull handle, mount and rack indices, approach stage,
  and a powered flag. Records are 104 bytes; the 256-body set is at most 26,635 bytes at 10 Hz.
- Claims are exclusively server-owned. Clients cannot request a claim or assign a container to a hull.
  An existing valid claim wins before new mounts acquire in deterministic hull/mount/body order.
  The bounded acquisition scan resumes at its deferred mount on the next tick.
- Sensor filtering still applies. A claim naming a hull the recipient cannot see or whose design is not ready
  is removed from that recipient's copy. The container can remain visible independently.
- The client estimates active tractor demand from the latest authoritative claims and bills it through the same
  FlightModel step; intervening acquisition/release changes are corrected by authoritative hull snapshots.
  The hull snapshot and hold message sizes are unchanged. Codec 15 restarts transient pulls on loading while preserving pickup ownership and delay.

### Flight cargo release (protocol 62)

- Reliable message 38 releases one held container without an editor: id, hull (uint32), rack (int32),
  slot (byte), observed hold tick (int64), mode (byte); 19 bytes total.
- Abandon is 0, KeepClaim is 1. Unknown modes, truncation and trailing bytes are refused.
- After admission and receive budgets, the server checks the live controlled hull and owner, no FTL transit,
  observed hold tick and current revision, live rack/slot and the shared quarter-second fill/release limit.
- Editor release adds its token checks, then uses the same release path. Claims use durable hull owner ids;
  every release waits `pickupDelaySeconds` (default 10). Visibility and aging are unchanged.
- Successful release publishes the normal hold and free-container updates. Refused flight requests have no separate reply.

### Rock edits (protocol 65)

- Reliable message 41, server to client: a run of one rock's edits in the order they were made. Sector (12 bytes),
  rock index (uint16), place of the run's first edit in the rock's list (uint16), count (1 to 64), then the edits:
  21 bytes for one that starts anywhere, 9 for one that continues the edit before it. 1,362 bytes at most.
  The first edit of a message is always in its full form.
- The server sends a connection the edits it lacks of every rock one of its sensors reaches, surface included
  (`RockInView`; gas is not asked, since a hull that can touch a rock must have its grooves). New edits go out in the
  tick they are made; a rock that comes into view gets its whole list, at most 256 edits a tick.
- A connection is sent a rock's edits in order and each once. A client takes a run only if it continues what it
  holds; it checks every edit against the rules and the rock its own galaxy has there, and drops a run that fails.
- Bricks and meshes never travel: each side works them out from the edits.
- Disclosure: a rock's edits tell a client that someone scraped it, within sensor range only.
- Reliable message 42, client to server: the temporary debug scrape. Sector, rock index, radius in millimetres,
  1 to 17 rays (an origin and a direction, 24 bytes each) in the rock's own frame; 426 bytes at most.
  Taken only on the in-process link of a server with debug fill allowed, from a player flying a live hull, at most
  once every 0.1 s, with every hit within 600 m of that hull. A refused request has no reply.

### Ore collection (protocol 70)

- Reliable message 51, server to client: what the flown hull's ore bins hold. Hull (uint32), design (byte), tick
  (int64), count (byte), then a bin each: ore (byte, 255 for none), kilograms (double), grade (float). 847 bytes at
  most (64 bins). Sent when the bins or the flown hull change; never part of the hull snapshot.
- A client takes a set only for the hull and design it flies, once its snapshots have reached the set's tick, and
  only if every bin could hold it: one record a bin of the design, an ore of the galaxy, at most the bin's capacity,
  nothing in a bin whose block is gone. Otherwise it keeps what it had.
- An ore chunk's record (message 47) is 85 bytes: it also carries the tractor that holds it (hull, mount, stage,
  powered). A pull is told only with a hull the client may see and whose design it has, as a container's is.
- The drone settings message (43) carries two flags, "Pick up cargo" and "Pick up ores"; the bay view (40) answers
  with both. Seven bytes; a flag past one, truncation and trailing bytes are refused.
- Disclosure: a chunk in a beam tells who is pulling it, within sensor range only. Another player's bins are never sent.
- Figures both sides simulate from are in `blocks/blocks.json` (`oreKgPerCubicMetre`, `hopper`, `maxBins`,
  `maxHoppers`), which is hashed already.

### Laser heat and cold clouds (protocol 72)

- The snapshot header carries the flown hull's laser heat after its tanks: a count (byte, at most 64), sixteen bits
  of heat a laser (0 is cool, 65535 overheated), then a bit a laser that is shut down, a byte for every eight.
  A hull with no laser costs one byte; the header is 1,183 bytes at most and 255 records still fit beside it.
- A header with more than 64 lasers, a lock bit for a laser it did not send, or one cut short is refused.
- The client steps that heat on with the server's rule (`LaserHeat.Step`); the next header replaces it.
- No message tells of a cold cloud: a client goes by the environment flag each hull record already carries.
- Disclosure: only the flown hull's laser heat is sent. Another hull's is known by its beam stopping, nothing more.
- Content identity: evaluator 21. The figures are in `blocks/blocks.json`, which is hashed already: a laser's
  `heatSeconds`, `coolSeconds` and `unlockHeat`, and the rules' `coldCloudHeating`, `coldCloudCooling` and
  `coldCloudCheckSeconds`.
- Not saved: no saved-state layout changed. A loaded world's lasers are cool.

### Lasers wait for power (protocol 75)

- Bit 1 of the snapshot header's flags byte is set while the flown hull's lasers wait for its battery. No byte added.
- A header that sets it for a hull with no laser, or sets a bit above it, is refused.
- The client steps the wait on with the server's rule (`LaserHeat.Step`); the next header replaces it.
- Disclosure: only the flown hull's wait is sent. Another hull's is known by its beams stopping, nothing more.
- Content identity: evaluator 23. The figure is `laserResumeBattery` in the rules of `blocks/blocks.json`, which
  is hashed already.
- Not saved: no saved-state layout changed. A loaded world's lasers wait for nothing.

### Blocks between cells (protocol 76)

- A design's bytes (encoding 7) give each block's place in quarter cells: three integers, as before, four times what
  they were for a block on a whole cell. Its size stays whole cells. Nothing else on the wire changed.
- A received design is held to the same rules as ever, counted in quarters: place and edges within the content's
  cells, no overlap (a quarter cell counts), mounts on a whole open face, the shield shell within its room.
- Bytes of encoding 6 are refused ("Unknown design encoding"), and so is a saved world that holds them.
- Content identity: evaluator 24, bumped for margin only. A design on whole cells gives the same figures and shell, to the bit.
- The editor's snap step is a client preference and is never sent: a server cannot tell how a block was placed.

### Drones carrying what (protocol 77)

- Reliable message 52, server to client: which drones carry which body, one record a carrying drone — the body's id
  (uint32), its pool (byte: 0 a free container, 1 an ore chunk) and the drone's packed hull handle (uint32), 9 bytes
  each, at most 256 records (2,315 bytes). Sent every six ticks while anything is carried, and an empty set once after
  the last carry, as a full ore-chunk set withdraws its records. Nothing is sent while nothing is carried.
- It is its own message rather than a field of the container record (37) or the chunk record (47) because those are
  fixed-size records for a whole set: 33 bytes a body would cost about 8.4 kB on every container set and every chunk
  set, ten times a second, whether anything is carried or not. Here a carry costs nothing until it exists.
- Only a drone holding on is a carrier: it pulls the body (the server's `CarryGroup` counts those, phase 1 of the
  fetch order). A drone still flying out to the body, and a drone merely parked beside a loose container, carries
  nothing and is not sent.
- A carry is filtered like the record of the body it names: the body must be inside the recipient's sensor and gas
  cover (`MaySeeContainer`, and `Covered` for a chunk), and the drone must be a hull it may see (`MaySeeHull`) of a
  design it is ready for. A body or a drone the client cannot draw is left out, so no beam is drawn to a place the
  client cannot see.
- Refused: truncation, surplus bytes, a body id or drone id of zero, a drone handle without its generation, a pool
  past 1, and the same drone twice (a drone carries one body).
- Disclosure: a carry says that someone's drone is pulling a body, within sensor range only. Nothing else about the
  body or the drone changes hands.
- Not saved: a loaded world docks its drones, so no carry survives a save and no codec byte was added.

### Racks with one open face (protocol 78, evaluator 27)

- No message changed. The meaning of a rack's facing did: it is the rack's one open face, through which tractors load
  and releases leave. Both sides must agree, so the protocol and `ContentIdentity.EvaluatorVersion` were bumped.
- Saved worlds made before are refused by the content identity; design files of version 9 and older convert on load.

### Part ships (protocol 82)

A ship built of parts is a hull like any other on the wire. Rules and limits: [ships rework](roadmap/ships-rework.md),
"P1 as built" and "P2 as built".

- **Who has one.** Every server gives every new owner the starter (`starter` in `fleet.json`,
  `content/parts/starter.json`; P10). It is appended to the catalogue as any part design is.
  - `--part-ships` is gone (P10): a dedicated server always gives the starter.
  - Tests and scripted runs may ask for the example ship or the pod instead (`ServerConfig.FirstShip`).
  - With a saved world the ship is found in the world's catalogue by its bytes, or added once at the end.
  - Refused when a saved catalogue is full: the server does not start. No wire field changed: protocol 85 stays.
- **Design bytes.** A part design starts with the int32 -1 where a block design has its encoding (7). Then the name,
  class and colour as ever, the length of the tree's records, and the records (`PartBytes`), which name each part by
  its place in the part catalogue. Collision solids, mass and figures are worked out from the tree and never sent.
- **Who may send one.** A server, in its catalogue after welcome (`DesignDownload`, `DesignAppend`). The client
  holds it to the same hash, canonical bytes and finite figures as any design, and to the part rules.
  A manifest whose pod, drone, work drone or starting fleet names a ship of parts fails the download, by the rule a
  saved world is held to (`GameContent.PartRole`).
  A client, only as the edit of a hull that is of parts: "Part ships built by players (protocol 83)" below.
- **Limits.** The part catalogue's `maxParts` (128 in the shipped content), 127 tanks and 128 nozzles. One more
  refuses the design.
  - Whatever the content says, a server's catalogue admits at most 910 parts (`GeometryAdmission.Count`, which
    `DesignCatalogue` asks of every design: 36 surface vertices a block in 32,768). That is also the most blocks
    a record carries the health of (`HullRecord.MaxHealth`).
  - `PartHull.MaxParts` is that same 910 (`PartAdmission.MaxParts`): a design in play never has more, whatever
    its catalogue allows.
  - A commit that names a design of the other kind by its hash answers `WrongKind`: a design known by its hash
    is not decoded again, so the server asks that both designs are of one kind.
- **Content identity** gains `parts/industrial.json`. Evaluator 28 is unchanged: a block design evaluates as before.
- **Saved.** Codec 24: [saved worlds](save-foundation.md), "Part ships (codec 24)".

What a part ship adds to a snapshot and to a pilot's record:

- **Snapshot header.** Bit 2 of the flags byte says the own hull is a part ship (`OwnTanksExact`). Its tanks then
  travel as doubles: eight bytes a tank, at most 127.
  - 127 tanks of eight bytes are fewer bytes than 255 of four, so `SnapshotHeader.MaxWireSize` is unchanged.
  - Refused: a count over 127 with the bit, a figure that is no number or below nothing, a flags byte over 7.
  - Why doubles: a part ship's mass, centre and turning move with its fuel. A client's next tick is the server's
    only if it starts from the very kilograms the server holds.
- **Hull records** keep their size. A part hull's pose, motion, charge and thrust are the floats every record
  carries, and its step starts from those floats on both sides.
  - A record's reader normalises the attitude. A part hull ends every tick on an attitude that normalising leaves
    alone to the bit, so the reader changes nothing.
  - A record with owner zero is a wreck: a client flies it as the server does, with nothing working.
  - The record's second byte was 0 or 1 (health follows). Bit 1 of it now says the ship's pilot has the flight
    computer off (`HullRecord.ComputerOff`). Any other bit refuses the record.
- **The pilot's record.** Bit 2 of a `FlightInput`'s flags byte is the flight computer's switch
  (`FlightInput.ComputerOff`): seven bytes as before.
  - The server reads it only for a ship of parts flown by its pilot's keys, with no order. A block ship, the
    drone, an order and a hull nobody flies ignore it.
  - Off, the keys fire thruster groups directly (`PartFlight.Step`): no stopping, no balancing.

Other part ships' tanks (`SnapshotTanks`), after the last hull record of a snapshot:

- **Layout.** A count (byte), then for each ship: the place of its record in this snapshot (byte), its tank count
  (byte, 1 to 127) and eight bytes a tank, kilograms as doubles in design order. The receiver's own hull is never
  in it: its tanks are in the header.
- **Room.** The section takes only what the records left of the 65,536 bytes, so it never costs a hull its record.
  A snapshot with nothing to tell ends on its last record, as before protocol 82.
  - The budget is unchanged: 1,183 bytes of header and 255 records of 252 are 65,443. No tank is in that sum.
  - 254 Skiffs round a player's ship: one snapshot of 44,417 bytes, every ship's tanks in it.
- **The turn.** Where room is short the server keeps a turn per connection (`Connection.TankCursor`, a hull slot).
  The rule is `TankTurn.Plan`, a pure function.
  - Ships are told in slot order from the turn, round the table, as many as fit one after another. The turn
    stops at the first ship that would have fit with less told before it; the next snapshot tells it first.
  - So no ship is told twice before every other ship that fits has been told once.
  - A ship whose entry is larger than the snapshot's whole room is passed over and counted
    (`ServerHost.TanksPassedOver`). Its copy flies on what was last told, full at first. Nothing waits for it.
  - A snapshot in pieces: only the piece that holds the turn tells. Once it has told all its ships, the turn moves
    to the next piece's first slot. Only a snapshot of every slot goes on round the end of the table.
  - A snapshot of the hulls in contact (between remote snapshots) tells the ships it holds and leaves the turn.
  - 200 ships of 40 tanks: 100 told a snapshot, none waits more than two snapshots of remote hulls.
- **The client** takes an entry only for a record it kept, of a part design, with that design's tank count.
  A section it cannot read is dropped from the first bad entry on; the snapshot's hulls are kept
  (`ClientWorld.ReadTanks`). Refused in an entry: a record the snapshot does not hold, no tank or over 127, a
  figure that is no number or below nothing.
- **Disclosure.** Whoever may see a part hull (`MaySeeHull`) is told what its tanks hold and whether its pilot has
  the computer off. Both can be seen from how the ship flies; neither is told of a block ship.

### Free faces and pads (protocol 86)

- Part records are version 3. The parent target is still a little-endian uint16.
  Authored nodes keep their indices. A face uses the parent's node count + 6 × box + side.
  Boxes start at zero. Sides 0 to 5 are +X, −X, +Y, −Y, +Z, −Z. The absent target is still 65535.
- U and V are signed millimetres from the expanded face centre. Joint angles keep their surface meaning.
  The child index always names an authored socket. A face requires an `onSurface` socket.
- Uploads and downloads check face range, exposure, host policy and the turned foot through `PartRules`.
  Pads keep their size and offset checks. Both use the same overlap test in `PartAdmission`.
- Records stay 28 bytes. The largest upload still fits `partDesignBytes` of 3,869 bytes.
  Older peers fail the protocol check. The catalogue change also changes the content identity.

### A part's options (protocol 85)

Rules: [ships rework](roadmap/ships-rework.md), "Options as built".

- **The tree's records grew.** Each part record carries four bytes of choices (one a part option, in the
  definition's order): 28 bytes, `PartBytes.Version` 2. Design bytes travel in uploads and catalogue downloads, so an
  older build would read them wrong: the version moved. No message's own layout changed.
- **`partDesignBytes`** is 3,869: 128 records of 28 bytes with the longest name.
- **Checked** wherever a design is decoded (upload, download, saved catalogue): a choice past what the part's
  definition declares refuses the design.
- **Content identity changes.** `parts/industrial.json` gained the bays' `options`.
- **Disclosure.** Nothing new: whoever is sent a design sees its bays' covers, as they see the ship.

### A laser's action group as a part option (protocol 85, unchanged)

Rules: [ships rework](roadmap/ships-rework.md), "A laser's action group".

- **No version moved.** The group is the choice byte a mining laser's record already had: protocol 85,
  `PartBytes.Version` 2, codec 24 and evaluator 31 at that step. The first choice is group 1, so older designs read as before.
- **Content identity changes.** `parts/industrial.json` gained the lasers' `options`. A client of the older build is
  refused at the handshake; it could not load the file either (an option it gives no meaning).
- **Checked** as any choice: a byte past the eleven choices refuses the design, wherever it is decoded.
- **The server reads the design.** A part design's laser mount carries the group; the in-flight override
  (`SetActionGroupMessage` 45) is unchanged and is cleared when an edit replaces the hull.
- **Disclosure.** Whoever is sent a design can read its lasers' groups. A block design's groups travel the same way.

### Part shields (P5, protocol 84)

- The shared part catalogue supplies emitter ratings and grid limits. A different catalogue fails the content check.
- `HullRecord` already sends charge and cooldown as floats, the offline bit, the last hit and the change clock.
  Live emitters follow from the replicated parts. The server and pilot run the same recharge step.
- Upload, saved catalogue and download all pass `HullDesign.OfParts`. It admits the shield off the tick,
  even without an emitter: the finest spacing of the catalogue's grid at which the shell fits whatever is lost.
  No spacing fits: the design is refused. No shell geometry crosses the network, and a server builds none.
- The answer depends on the design's solids and shared content alone. Every machine gives the same one.
- One upload's admission never waits for another's. A design sent again, refused or not, costs a comparison:
  the last 64 answers are kept. Each costs tens of milliseconds on a worker; uploads are rate limited as before.
- Edits and repairs keep charge up to the new capacity, the delay and a pending restart while an emitter remains.
  Wrecks have no working emitters.

### Part ships that sense and jump (P6, protocol 84 unchanged)

Rules and figures: [ships rework](roadmap/ships-rework.md), "P6 as built".

- **No message changed.** A hull record already carries the jump's stage, progress and order, and a scan its state.
- **Content identity changes.** `parts/industrial.json` gained `sensor`, `charts`, `drive`, `ftlPower` and
  `ftlRange`. A client with the older catalogue fails the content check.
- **Evaluator 29.** Part figures now give a hull a drive and a sensor radius. Block designs evaluate as before.
- **Visibility.** A hull's sensor radius is its own: the content's for a ship of blocks, the parts' for one of parts.
  Everything a connection is sent is filtered by it, gas included.
- **Disclosure.** Nothing new. A part ship's reach can be read from the catalogue every player has.
- **Admission.** A design with two kinds of jump drive is refused, uploaded, saved or downloaded.
- **Scripted runs.** `--fly-parts` gives the Skiff in a private local game, as `--open part-fly` does.

### Cargo on part ships (P7, protocol 84 unchanged)

Rules and figures: [ships rework](roadmap/ships-rework.md), "P7 as built".

- **No message changed.** A rack is named by its part index. A tractor is named by its place among the beams in
  tree order. Hold, release and loose-container messages are a block ship's.
- **Evaluator 30.** A part ship counts its cargo in mass and moments. `parts/industrial.json` gained racks and
  beams, so a client with the older catalogue fails the content check. Block designs evaluate as before.
- **Admission.** A design has at most `limits.maxMounts` tractor beams: a loose container names its beam as a mount.
- **Edits.** Repair keeps cargo. An edit that cannot keep every container answers `CargoFull` once, and the edit
  stays open. The debug container request needs a private in-process edit and a rack.
- **Disclosure.** Only the owner is sent a hold. Loose containers and their beam state go to whoever's sensors cover them.

What other players' clients do not know:

- They are not sent a part ship's load. Their copy of a loaded ship flies by its dry mass between snapshots.
- Measured on a tumbling Freighter with six 3.9 t containers: up to 0.55 m and 0.27° off before a snapshot corrects it.
- Sending the load is open: [ships rework](roadmap/ships-rework.md), "Open cargo choices".

### Mining on part ships (P8, protocol 84 unchanged)

Rules and figures: [ships rework](roadmap/ships-rework.md), "P8 as built".

- **No message changed.** A laser is named by its place among the design's lasers, in tree order, as a block
  laser is. A bin is named by its place among the design's bins. Beams, heat, groups, chunks and bins use the
  block ship's messages.
- **Evaluator 31.** A part ship weighs its ore and pays its lasers after its beams. `parts/industrial.json` gained
  lasers, hoppers and bins, so a client with the older catalogue fails the content check.
- **Admission.** Beams and lasers together stay within `limits.maxMounts`; bins within `limits.maxBins` and 64;
  hoppers within `limits.maxHoppers` and 16. A laser's cut radius must be one `rock_edits.json` allows.
- **Disclosure.** Only the pilot is sent the bins and the laser heat. Beams go to whoever may see the hull.
- Other players' clients fly a loaded part ship by its dry mass between snapshots, as for cargo.

### Part ships built by players (protocol 83)

A player builds a ship of parts through the ship editor's own messages. No message gained or lost a byte:
`MaxWireSize` constants are unchanged. New values made the version 83.

- **New value.** `EditorRequestKind.NewPartShip` (8): a new ship of parts, with the name a new ship carries.
  (`EditorReason.PartDamaged`, 30, came with 83 and went with 84: see "Part ships that come apart" below.)
- **Limits** (`content/net/editor.json`, `EditorRules`):
  - `newPartShipRoot` (`cockpit`) and `newPartShipSize` (`S`): the lone command part a new ship starts as.
    Loading refuses a part the catalogue lacks or one that is no command part.
  - `partDesignBytes` (3,869 since protocol 85): the most bytes a part design upload may announce. At most the
    largest design the part catalogue admits (`PartDesigns.MaxBytes`: 277 bytes of header with a 255-byte name, an
    8-byte count and `maxParts` (128) records of 28 bytes), at least the lone part with that name (313). Loading
    refuses any other.
  - Every other limit is the block editor's: `uploads`, `uploadSeconds`, `commitSeconds`, `readySeconds`,
    `peerWaitSeconds`, `maxOwnedShips`, `quietSeconds`.
- **A new ship.** The drone's pilot only, by the checks of "New ships from a drone": name, ship limit, clear spot,
  catalogue room. The server makes the lone command part through `CreateHull` with the pod's class and colour and
  grants its edit. Its tanks, when it has any, are empty.
- **Begin.** A part hull is edited as any hull is. One that has lost a part is repaired first (protocol 84).
- **Commit.** A hash already in the catalogue: that design, if it is of parts, decoded no more, whatever its size.
  Otherwise an announced size over `partDesignBytes` is `TooLarge`, before a buffer is taken, and the chunks follow
  as for blocks. Once the name's length is in (the fifth byte), the size is held to the largest design of that name
  the catalogue admits (`PartDesigns.MaxBytes(catalog, name)`): a short name leaves no room for a 129th record,
  and the upload ends `TooLarge` there.
- **Checked** in this order. Each refusal leaves the edit open.
  1. On the tick, when the last chunk is in: the first int32 must be -1. Else `WrongKind`. Nothing is decoded.
  2. On a worker: hash, canonical bytes, name, class and colour of the edited hull.
  3. The tree: one root that is a command part, every parent before its child, known part ids and sizes,
     lengths and angles in range, at most `maxParts` parts and `maxBoxes` hidden boxes.
  4. Admission (`PartAdmission.Check`): 910 parts, 127 tanks, 128 nozzles, no parts inside each other.
  5. Finite figures. A design need not fly.
- **Bounded work.** An upload is at most 128 parts and 256 hidden boxes, so at most 65,280 box pairs.
  Measured on a worker, one check per held design, best and worst of twenty:
  - the shipped limits all at once: 5.0 to 5.2 ms debug, 4.1 to 4.2 ms release;
  - the worst case for the overlap test, 64 four-box plates tilted 45 degrees (256 plate boxes, 24,196 pairs of
    boxes whose bounds meet, each an exact test): 27 to 31 ms debug, 7.6 to 11 ms release. The test fails over 100 ms.
- **Applied** as a block edit is: the owner's client ready (`DesignReady`), other clients after `peerWaitSeconds`.
  A client is sent hulls of the design only once it has it.
  - The command part keeps its place, heading and spin. The new mass centre gets the velocity the old hull had
    at that point.
  - Fuel goes tank to tank by part (the same path of attachments from the command part under the same kinds of
    part: `PartFuel.Match`), then into same-fuel room in tree order. What finds no room is dumped and logged.
    Ore and loaded racks ask the same match. It is the server's rule alone: nothing on the wire names it.
- **Kinds never cross.** By upload, by hash or by New ship: `WrongKind` or `PartShip`. Both ways.
- **A full catalogue** (255 designs) answers `CatalogueFull` to a new ship and to a new design. Nothing is lost.
- **Saved.** No codec change: the design is in the world's catalogue, the hull is a hull.

### Part ships that come apart (protocol 84)

A ship of parts that loses a part loses the branch that hung on it. No message gained or lost a byte.
Rules and figures: [ships rework](roadmap/ships-rework.md), "P4 as built".

Why the version moved:

- **Both sides shed a branch by one shared rule** (`PartBranches`, `HullField.ShedBranches`). A client of an
  older build would fly its own ship on with a branch the server took away.
- **`EditorReason.PartDamaged` (30) is gone.** The highest reason is `PartShip` (29); a reader refuses any above it.

What a client is sent:

- **The server removes the part and its branch in the same tick.** The ship's next record carries that revision
  and at most 16 losses from the client's last acknowledgement.
- **The client holds the pose until its blocks match the revision.** A longer gap needs more records or recovery
  of the alive bits. The first snapshot alone may not suffice.
- **Each branch as a hull of its own:** the same design, owner zero, only that branch alive. It is seen through
  `MaySeeHull` and counted in the 255 records, as a block wreck is.
- **A ship that lost its command part** is gone from the snapshot; its pilot's header names the escape drone.
- A client makes no wreck and ends no ship on its own. It only takes from its predicted copy the branch below a
  part it saw go.

One change for every hull, of blocks too:

- A client that is sent a hull in a server slot (the low 16 bits of the id) where it remembers an older one
  forgets the older one at once. It used to keep it 120 ticks, beside the wreck that took its place.
  A late record of the older generation is not taken.

Repair:

- **Begin** opens a part hull that has lost a part. **Commit** on it answers `RepairFirst`, as for blocks.
- **`Repair`** replaces it by its own design: same design number, nothing appended. The command part keeps its
  place. A surviving tank keeps its kilograms; a lost tank comes back empty. A whole hull answers `NoChange`.
- A container request on a part hull with no rack answers `PartShip`.
