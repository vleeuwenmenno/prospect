using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// What running into a hull does to that hull: its share of the impulse and the damage to the blocks that were
/// touched. The hull that ran into it has already taken its own share in its step.
/// </summary>
internal struct HullImpulse
{
    /// <summary>The struck hull's slot in the store.</summary>
    public int Hull;

    /// <summary>
    /// How far to move it, to where it was when it was struck. A hull that has flown its tick goes back along
    /// its path. One that has not flown yet goes on by what the flight up to the impact, at the velocity it had
    /// then, adds to the tick it will fly at its new one.
    /// </summary>
    public Vector3 Shift;

    /// <summary>How much of the tick was gone when it was struck, for a hull that has yet to fly it; zero for one that has.</summary>
    public float At;

    /// <summary>The change to its velocity, and to its angular velocity about its own axes, within the limit on a crash's spin.</summary>
    public Vector3 Velocity;
    public Vector3 AngularVelocity;

    /// <summary>
    /// The damage the blocks that were touched share after the shield. Which blocks they are is a
    /// <see cref="BlockSet"/> the field keeps beside the impulse, as a set has no fixed size.
    /// </summary>
    public float Damage;

    /// <summary>Closing speed used for visual feedback even when the contact does no damage.</summary>
    public float ContactSpeed;
    public float ContactMass;

    /// <summary>The struck box surface in the receiving hull's local coordinates.</summary>
    public Vector3 ShieldPoint;

    /// <summary>What the contact does to its joints, in its own axes, and the ship whose ram it is part of.</summary>
    public Crash Crash;
}

/// <summary>
/// Working memory for finding what a hull touches: retained pairs and the sets of blocks
/// on either side of a contact. Sized once for the largest design it will be used with, so a step takes no memory.
/// One step uses it at a time; a <see cref="HullField"/> has its own.
/// </summary>
public sealed class ContactScratch
{
    /// <summary>Working memory for hulls of up to <paramref name="blocks"/> blocks.</summary>
    public ContactScratch(int blocks)
    {
        Blocks = blocks;
        PairA = new int[FlightRules.MaxCollisionContacts];
        PairB = new int[FlightRules.MaxCollisionContacts];
        Mine = new ulong[BlockSet.WordCount(blocks)];
        Theirs = new ulong[BlockSet.WordCount(blocks)];
        Joints = new JointScratch(blocks);
    }

    /// <summary>Working memory for the largest of some designs.</summary>
    public ContactScratch(ReadOnlySpan<HullDesign> designs)
        : this(Largest(designs)) { }

    /// <summary>The most blocks a hull using this memory may have.</summary>
    public int Blocks { get; }

    // Fixed room for the largest allowed contact budget, independent of a design's block count.
    internal readonly VisualContact[] OwnContacts = new VisualContact[FlightRules.MaxCollisionContacts];
    internal readonly VisualContact[] OtherContacts = new VisualContact[FlightRules.MaxCollisionContacts];
    internal int ContactCount;
    internal int[] PairA { get; }
    internal int[] PairB { get; }

    /// <summary>The stepping hull's blocks that touch, and the other hull's.</summary>
    internal ulong[] Mine { get; }
    internal ulong[] Theirs { get; }

    /// <summary>Room to work out what every joint of the largest design carries.</summary>
    internal JointScratch Joints { get; }

    internal static int Largest(ReadOnlySpan<HullDesign> designs)
    {
        var blocks = 1;
        foreach (var design in designs)
            blocks = Math.Max(blocks, design.BlockCount);
        return blocks;
    }
}

/// <summary>
/// The hulls that can run into each other, and the one step that moves any of them. The server's field is its
/// hull store. A predicting client keeps a field of its own hull and the hulls near it as it last heard of them,
/// and steps that with the same code, so what it shows is what the server will most likely decide. The client's
/// field is not authoritative: complete server health permits speculative damage only on independent block
/// states restored during reconciliation. Without health, damage changes totals only. Used from one thread.
/// </summary>
public sealed class HullField
{
    /// <summary>The most hulls one hull can strike in a single step; any beyond that are struck a step later.</summary>
    private const int MaxContacts = 64;

    private readonly HullStore _hulls;
    private readonly bool _authoritative;
    private HullDesign[] _designs;
    private readonly HullImpulse[] _impulses = new HullImpulse[MaxContacts];

    // The blocks each recorded impulse touched: one set per impulse, each with room for the largest design the
    // field has room for. Replaced only by SetDesigns, between steps.
    private readonly VisualContact[] _visualContacts = new VisualContact[MaxContacts * FlightRules.MaxCollisionContacts];
    private readonly int[] _visualCounts = new int[MaxContacts];
    private int _touchWords;
    private ulong[] _touching;

    private ContactScratch _scratch;
    private readonly int[] _lost = new int[MaxContacts];

    // The flight scratch of each design, by design number. One hull steps at a time, and a hull's tick starts from
    // its own state alone, so every hull of a design shares the one scratch. It has room for every design number
    // there can be, so a catalogue that grows takes no memory for the table.
    private PartFlight?[] _partFlights = new PartFlight?[byte.MaxValue + 1];

    // The figures last worked out for a ship, and the design, wreck flag, alive bits, cracked parts and tank kilograms
    // they were worked out from, one entry for each slot modulo FigureEntries. The figures are a function of those
    // alone, so where they are what the entry holds to the bit the entry's figures are the very ones the work would
    // give, and a ship at rest, or read again with nothing changed since the end of its last step, takes a copy.
    // Made once the field has a design.
    private const int FigureEntries = 256;

    // The pieces a ship has come apart into, for whichever hull was asked last: room for the largest
    // tree a design may have, taken once, so asking in a tick takes no memory.
    private readonly PartBranches _branches = new();
    private HullDesign?[]? _figureDesigns;
    private bool[] _figureWrecks = [];
    private FlightParams[] _figures = [];
    private ulong[] _figureAlive = [];
    private ulong[] _figureCracks = [];
    private double[] _figureTanks = [];
    private int _figureWords;
    private int _figureTankRoom;
    private int _impulseCount;
    private int _lostCount;
    private bool _collecting;
    private long _round;
    private readonly HullHandle[] _participants = new HullHandle[HullStore.MaxHulls];
    private readonly int[] _traversal = new int[HullStore.MaxHulls];
    private bool _mapped;
    private int _traversalCount;
    internal int CandidateCount => !_mapped ? _hulls.Slots : _traversalCount;
    internal int Candidate(int at)
    {
        var index = !_mapped ? at : _traversal[at];
        return _round == 0 || _hulls.HandleAt(index) == _participants[index] ? index : -1;
    }

    /// <summary>Retains authoritative candidate order for a client whose own hull occupies local slot zero.</summary>
    public void SetTraversal(ReadOnlySpan<int> slots)
    {
        _mapped = true;
        slots.CopyTo(_traversal);
        _traversalCount = slots.Length;
    }

    /// <summary>
    /// A field over <paramref name="hulls"/> of the given designs. <paramref name="reserveBlocks"/> takes working
    /// memory for designs of up to that many blocks at once, for a field that will be given larger designs later
    /// through <see cref="SetDesigns"/> and must not take memory then.
    /// </summary>
    public HullField(HullStore hulls, HullDesign[] designs, bool authoritative = true, int reserveBlocks = 0)
    {
        _hulls = hulls;
        _designs = designs;
        _authoritative = authoritative;
        var blocks = Math.Max(ContactScratch.Largest(designs), reserveBlocks);
        _touchWords = BlockSet.WordCount(blocks);
        _touching = new ulong[MaxContacts * _touchWords];
        _scratch = new ContactScratch(blocks);
        PrepareParts();
    }

    public HullStore Hulls => _hulls;

    // Gives every design a flight scratch of its own design and rules; one it already has is kept.
    private void PrepareParts()
    {
        if (_designs.Length > _partFlights.Length)
            Array.Resize(ref _partFlights, _designs.Length);
        for (var i = 0; i < _partFlights.Length; i++)
        {
            if (i >= _designs.Length)
                _partFlights[i] = null;
            else if (_partFlights[i] is not { } has || has.Drives != _designs[i].Drives || has.Rules != _designs[i].CollisionRules)
                _partFlights[i] = new PartFlight(_designs[i].Drives, _designs[i].CollisionRules);
        }

        // Room in the figures' entries for the largest design: made or grown here, between steps, never in one.
        var (words, tanks, any) = (0, 0, false);
        foreach (var design in _designs)
        {
            any = true;
            words = Math.Max(words, BlockSet.WordCount(design.BlockCount));
            tanks = Math.Max(tanks, Math.Max(design.Tanks.Length, design.Drives.Tanks.Length));
        }

        if (!any || (_figureDesigns is not null && words <= _figureWords && tanks <= _figureTankRoom))
            return;
        _figureWords = words;
        _figureTankRoom = tanks;
        _figureDesigns = new HullDesign?[FigureEntries];
        _figureWrecks = new bool[FigureEntries];
        _figures = new FlightParams[FigureEntries];
        _figureAlive = new ulong[FigureEntries * words];
        _figureCracks = new ulong[FigureEntries * words];
        _figureTanks = new double[FigureEntries * tanks];
    }

    /// <summary>How often the figures of a ship were worked out, rather than copied from what they last were.</summary>
    internal long FiguresWorked { get; private set; }

    /// <summary>
    /// Gives the field a catalogue that has grown: the designs it had, at the numbers they had, and more after
    /// them. Call it between steps, never during one. Working memory is taken here only if a new design is larger
    /// than anything the field has room for, so a field that reserved room for the largest design allowed takes none.
    /// </summary>
    public void SetDesigns(HullDesign[] grown)
    {
        if (_collecting) throw new InvalidOperationException("A field's designs cannot change during a step.");
        var blocks = ContactScratch.Largest(grown);
        if (blocks > _scratch.Blocks)
        {
            _touchWords = BlockSet.WordCount(blocks);
            _touching = new ulong[MaxContacts * _touchWords];
            _scratch = new ContactScratch(blocks);
        }

        _designs = grown;
        PrepareParts();
    }

    /// <summary>Every hull design, indexed by the design number the stored hulls carry.</summary>
    public HullDesign[] Designs => _designs;

    /// <summary>The slot of the hull being stepped, which does not run into itself, or -1 if it is not in the store.</summary>
    internal int Self { get; private set; } = -1;

    /// <summary>True when a stepping hull must stop striking others because their share can no longer be recorded.</summary>
    internal bool IsFull => _collecting && _impulseCount == _impulses.Length;

    /// <summary>
    /// True while a hull takes its first step of the round. The hulls around it fly during that same tick, so it
    /// is their path relative to each other that is searched for a contact. In a further step of the same round
    /// the others have had their tick, and stand still.
    /// </summary>
    internal bool IsFirstStep { get; private set; }

    /// <summary>
    /// Starts a round: one tick of the simulation, in which every hull is expected to step once. Hulls step one
    /// after another, so halfway through a round some have flown this tick and some have not; the round is how a
    /// stepping hull tells them apart, and meets each of them where the end of the tick will find it. A field
    /// whose rounds are never started steps each hull against the others exactly where they stand.
    /// This also owns the shield clock: call exactly once per world interval before any hull steps.
    /// Generation-tagged participants exclude hulls created during the round from collision candidates.
    /// </summary>
    public void BeginRound()
    {
        _round++;
        // Age every hull before contacts: held hulls and hulls struck before their own step share this clock.
        for (var i = 0; i < _hulls.Slots; i++)
        {
            _participants[i] = _hulls.HandleAt(i);
            if (_hulls.IsAliveAt(i))
            {
                Mend(i);
                ref var info = ref _hulls.Info(i);
                if (info.BlockState.IsValid)
                {
                    Refit(i);
                    if (RamTable.Any(info.Rams)) RamTable.Age(ref info.Rams, _hulls.BlockStates.RamShares(info.BlockState));
                }

                HullSim.AdvanceShieldClock(ref _hulls.State(i));
            }
        }
    }

    /// <summary>True if the hull in a slot has stepped in this round, so its position is already the tick's end.</summary>
    internal bool HasStepped(int index) => _hulls.Info(index).Round == _round;

    /// <summary>
    /// The share of the tick in which the stepping hull may still run into the hull in a slot: all of it, or what was
    /// left when that hull struck it in this round, and then <paramref name="otherTravel"/> becomes how far that hull
    /// has been moved since. The struck hull's place was set back then by a flight it never made, so that its step ends
    /// where it should; searched for contacts, that flight led a light hull thrown back at speed through the ship that
    /// threw it, and out on the far side.
    /// </summary>
    internal float Unmet(int index, ref Vector3 otherTravel)
    {
        ref var info = ref _hulls.Info(Self);
        if (!IsFirstStep || info.StruckRound != _round || info.StruckBy != index) return 1f;
        otherTravel -= info.StruckFlown;
        return 1f - info.StruckAt;
    }

    /// <summary>
    /// Marks a hull that will not step in this round, such as one whose pilot's input has not arrived: it has
    /// had its tick and stays where it is, whatever its velocity says. Call it before any hull steps, so the
    /// others meet it there and not a tick's flight ahead.
    /// </summary>
    public void Hold(int index)
    {
        ref var info = ref _hulls.Info(index);
        info.Round = _round;
        Moved(ref info, Vector3.Zero);
    }

    /// <summary>Adds to how far a hull has come in this round, starting the count over if it is from an earlier one.</summary>
    private void Moved(ref HullInfo info, Vector3 by)
    {
        if (info.FlownRound != _round)
        {
            info.FlownRound = _round;
            info.Flown = Vector3.Zero;
        }

        info.Flown += by;
    }

    /// <summary>
    /// The slots of the hulls the last <see cref="Step"/> destroyed by running the stepped hull into them. They are
    /// still in the store; removing them is up to the caller.
    /// </summary>
    public ReadOnlySpan<int> Lost => _lost.AsSpan(0, _lostCount);

    /// <summary>
    /// Records what a contact does to the hull that was struck, and which of its blocks were
    /// <paramref name="touching"/>. Dropped when nobody is collecting.
    /// </summary>
    internal void Add(in HullImpulse impulse, ReadOnlySpan<ulong> touching)
    {
        if (!_collecting || _impulseCount >= _impulses.Length)
            return;
        touching.CopyTo(_touching.AsSpan(_impulseCount * _touchWords, _touchWords));
        _scratch.OtherContacts.AsSpan(0, _scratch.ContactCount).CopyTo(_visualContacts.AsSpan(_impulseCount * FlightRules.MaxCollisionContacts));
        _visualCounts[_impulseCount] = _scratch.ContactCount;
        _impulses[_impulseCount++] = impulse;
    }

    internal Action<int, int, long>? ContactObserved;

    /// <summary>
    /// Advances the stored hull in a slot one tick: it collides block by block with asteroids and with the other
    /// stored hulls, and every hull it strikes takes its share of the impulse and its damage before this returns,
    /// so a pair is settled once however often either of them is stepped. A hull that loses blocks has its flight
    /// figures read again off its running sums. Returns true if the stepped hull was destroyed; the others it
    /// destroyed are in <see cref="Lost"/>.
    /// </summary>
    public bool Step(int index, in FlightInput input, RockField? rocks = null, double tick = 0, RockImpulses? impulses = null)
    {
        _impulseCount = 0;
        _lostCount = 0;
        _collecting = true;
        Self = index;

        ref var info = ref _hulls.Info(index);
        ref var own = ref _hulls.State(index);
        var from = own.Position;
        var inTransit = own.Jump == JumpPhase.Tunnel;
        IsFirstStep = info.Round != _round;
        Refit(index);

        // A ship's figures move with its fuel, so each tick starts from the figures of the parts and tanks it has
        // now, whatever an earlier tick left: the server and a client that hold the same hull read the same.
        ReadFigures(index, ref info);
        _hulls.Flight(index).TractorPower = info.TractorDemand;
        _hulls.Flight(index).LaserPower = info.LaserDemand;
        _hulls.Flight(index).Cold = info.Cold;
        var body = Body(index);
        body.ContactTick = (long)tick;
        body.ComingApart = own.Jump is JumpPhase.Align or JumpPhase.Charge && ComingApart(index);
        var destroyed = HullSim.Step(ref own, ref info.Order, input, _hulls.Flight(index), ref body, rocks, tick, impulses, this);
        info.Power = body.Power;
        info.Fuel = body.Fuel;

        // Laser heat follows what the flight step paid for: the lasers asked to fire heat, the others cool. Lasers
        // the battery could not pay wait until it holds its floor again.
        LaserHeat.Step(ref info.Lasers, body.Design, info.Power.Laser > 0f, own.Energy, info.Cold, _hulls.Flight(index), HullSim.Dt);
        if (body.Damaged)
            info.DamageTick = (long)tick;
        Refit(index);

        // Between ticks a ship's figures are those of the parts and tanks it has, read the one way, and never
        // what its tick started from: a hull that strikes it before its next tick, a client that is told its tanks
        // and a world loaded from a save all read these, and must read what the hull that flew on holds. A loss was
        // refitted above, from the centre the tick left, so the velocity already goes with the new one.
        ReadFigures(index, ref info);

        // What the hulls that step after this one need to know of it: that it has flown, and how far.
        // Transit is not a collision sweep, including the interval that reaches the destination.
        Moved(ref info, inTransit || own.Jump == JumpPhase.Tunnel ? Vector3.Zero : own.Position.RelativeTo(from));
        info.Round = _round;

        _collecting = false;
        Self = -1;

        if (_impulseCount > 0)
            info.ContactTick = (long)tick;

        for (var i = 0; i < _impulseCount; i++)
        {
            ref var impulse = ref _impulses[i];
            ref var state = ref _hulls.State(impulse.Hull);
            ref var struckInfo = ref _hulls.Info(impulse.Hull);
            struckInfo.ContactTick = (long)tick;
            ContactObserved?.Invoke(index, impulse.Hull, (long)tick);
            Moved(ref struckInfo, impulse.Shift);
            if (impulse.At > 0) (struckInfo.StruckBy, struckInfo.StruckAt, struckInfo.StruckFlown, struckInfo.StruckRound) = (index, impulse.At, info.Flown, _round);
            state.Position += impulse.Shift;
            state.Velocity += impulse.Velocity;
            state.AngularVelocity += impulse.AngularVelocity;
            var struck = Body(impulse.Hull);
            struck.ContactTick = (long)tick;
            struck.Contacts = _visualContacts.AsSpan(i * FlightRules.MaxCollisionContacts, _visualCounts[i]);
            var touching = _touching.AsSpan(i * _touchWords, struck.Alive.Length);
            HullSim.ShieldContact(ref state, _hulls.Flight(impulse.Hull), struck.Design, touching, impulse.ContactSpeed, impulse.ShieldPoint, impulse.ContactMass);
            if (impulse.Damage <= 0)
                continue;

            // The hull that was run into takes damage as surely as the one that ran into it.
            struckInfo.DamageTick = (long)tick;
            if (HullSim.Damage(ref state, _hulls.Flight(impulse.Hull), ref struck, touching, BlockSet.Count(touching), impulse.Damage, impulse.ShieldPoint, impulse.Crash))
                _lost[_lostCount++] = impulse.Hull;
            Refit(impulse.Hull);

            // A part that cracked gives less from now on, and the hull may have flown this tick already.
            ReadFigures(impulse.Hull, ref struckInfo);
        }

        return destroyed;
    }

    /// <summary>
    /// Reads a ship's figures again off what it has and holds now, after something outside a step changed its tanks
    /// or parts: between ticks its figures are those of what it holds.
    /// </summary>
    internal void ReadPartFigures(int index) => ReadFigures(index, ref _hulls.Info(index));

    /// <summary>
    /// The pieces the ship in a slot has come apart into, by the one rule (<see cref="PartBranches"/>): a lost part
    /// takes its branch with it, and so does a joint that broke in this round. The labels are good until the next hull is asked.
    /// </summary>
    internal PartBranches Branches(int index)
    {
        ref var info = ref _hulls.Info(index);
        var alive = _hulls.Blocks(index);
        _branches.Find(_designs[info.Design].Parts, alive, info.Wreck, info.Tears ? _hulls.BlockStates.Torn(info.BlockState) : default);
        return _branches;
    }

    /// <summary>
    /// True for a hull with a joint that broke in this round and that has not been taken apart yet. Two parts on a
    /// broken joint are both alive, so this is what says the hull is in pieces until the tick takes it apart. It is
    /// never sent or saved: whoever steps a round sheds the branches after it, and a new round starts with none.
    /// </summary>
    internal bool Torn(int index) => _hulls.Info(index).Tears;

    /// <summary>
    /// The ship a hull is or was part of, as those it strikes know it (<see cref="RamRecord.Partner"/>): the ship a
    /// wreck broke off or a drone came out of (<see cref="HullInfo.Family"/>), else its durable number, else its handle in this store. Never zero.
    /// </summary>
    internal ulong Family(int index)
    {
        ref var info = ref _hulls.Info(index);
        return info.Family != 0 ? info.Family : info.Entity != 0 ? info.Entity : 1UL << 63 | _hulls.HandleAt(index).Packed;
    }

    /// <summary>
    /// What broke two hulls of one ship apart, for a contact between them: the partner of the ram that made a wreck of
    /// the striking one, else of the struck one. Zero when neither was broken off by a ram, as a drone was not.
    /// </summary>
    internal ulong BrokenBy(int striking, int struck) =>
        _hulls.Info(striking).BrokenBy is not 0 and var by ? by : _hulls.Info(struck).BrokenBy;

    /// <summary>The place of the ram a contact of the hull in one slot with the hull in another would count to, or -1 for one that would open its own.</summary>
    internal int RamOf(int struck, int striking) =>
        RamTable.Find(_hulls.Info(struck).Rams, Family(struck), Family(striking), BrokenBy(striking, struck));

    /// <summary>
    /// The partner of the ram that broke pieces off a hull in the round that just ended, for the wrecks made of them, and
    /// forgets it; zero if no ram did. Where several rams broke something in one tick it is the one with the least damage
    /// left, so a piece never counts to a ram that did next to nothing.
    /// </summary>
    internal ulong TakeBreaker(int index)
    {
        ref var info = ref _hulls.Info(index);
        var at = -1;
        for (var i = 0; i < RamTable.Places; i++)
            if ((info.Broke & 1 << i) != 0 && info.Rams[i].Ticks > 0 && (at < 0 || info.Rams[i].Damage < info.Rams[at].Damage)) at = i;
        info.Broke = 0;
        return at < 0 ? 0 : info.Rams[at].Partner;
    }

    /// <summary>
    /// True while the ship in a slot is in several pieces and the tick has yet to take it apart: it lost a part with
    /// others behind it, or broke a joint. Whether its drive goes with it is not known before that is done.
    /// </summary>
    private bool ComingApart(int index)
    {
        ref var info = ref _hulls.Info(index);
        if (!info.Tears && info.ConnectivityRevision == _hulls.Revision(index)) return false;
        var branches = Branches(index);
        return branches.Count > 1 || branches.Kept < 0;
    }

    /// <summary>
    /// Forgets the broken joints of a slot: the hull has been taken apart, or another hull stands there now.
    /// </summary>
    internal void Mend(int index)
    {
        ref var info = ref _hulls.Info(index);
        if (!info.Tears) return;
        info.Tears = false;
        _hulls.BlockStates.Torn(info.BlockState).Clear();
    }

    /// <summary>
    /// Takes from the ship in a slot every part that no longer hangs on it: the branches below the parts it
    /// has lost, which leave it in the tick the part went. The hull keeps the piece <see cref="PartBranches.Kept"/>
    /// names, its figures are read again off the parts it has left and the velocity goes over to its new centre, as
    /// after any loss. The server calls this once it has made a wreck of each piece that left; a predicting client
    /// calls it after its own round, on the isolated copy it predicts with, so a hull that it saw lose a part flies on
    /// without the branch in the very tick the server's does. What became of the branch the client is told.
    /// <para>
    /// Does nothing for a hull that has lost no part and broken no joint since it was last looked at, and for a
    /// ship that has lost its command part: that ship has ended, which only the server brings about. Returns true
    /// when parts were taken. Takes no memory.
    /// </para>
    /// </summary>
    internal bool ShedBranches(int index)
    {
        ref var info = ref _hulls.Info(index);
        var revision = _hulls.Revision(index);
        if (info.ConnectivityRevision == revision && !Torn(index))
            return false;
        var branches = Branches(index);
        Mend(index);
        if (branches.Kept < 0)
            return false;
        info.ConnectivityRevision = revision;
        if (branches.Count == 1)
            return false;

        // Fitted to the parts it has before any goes, so the velocity moves by the branches' share of the centre alone.
        Refit(index);
        var states = _hulls.BlockStates;
        states.ShedParts(info.BlockState, branches.Pieces);
        Refit(index);
        if (!states.HitPoints(info.BlockState).IsEmpty)
            _hulls.State(index).Hull = (float)states.HitTotal(info.BlockState);
        info.ConnectivityRevision = _hulls.Revision(index);
        return true;
    }

    /// <summary>
    /// Advances the stored ship in a slot one tick with nothing to run into, exactly as <see cref="Step"/>
    /// flies it: its shield clock, the figures of the parts and tanks it has now, then the part step under its order.
    /// A client brings a hull it was last told of some ticks ago forward to a snapshot's tick with this.
    /// </summary>
    internal void AgeParts(int index, in FlightInput input, long tick)
    {
        ref var info = ref _hulls.Info(index);
        ref var state = ref _hulls.State(index);
        HullSim.AdvanceShieldClock(ref state);
        ReadFigures(index, ref info);
        _hulls.Flight(index).Cold = info.Cold;
        var body = Body(index);
        HullSim.Step(ref state, ref info.Order, input, _hulls.Flight(index), ref body, tick: tick);

        // And leaves the figures of what it holds now, as Step does.
        ReadFigures(index, ref info);
    }

    /// <summary>
    /// Reads a stored ship's figures again from the parts and tanks it holds now, as every tick ends: for a caller that
    /// changed its tanks or parts between ticks (a test or a scripted fixture).
    /// </summary>
    internal void ReadFigures(int index) => ReadFigures(index, ref _hulls.Info(index));

    /// <summary>
    /// The one place a stored ship's figures become the hull's after a change of its parts or tanks, so also where what
    /// it holds is kept within them: a battery that cracked holds less, and its charge goes with it in that very tick,
    /// whatever cracked it. A state over its figures is one a saved world refuses. <see cref="Refit"/> does the same
    /// for a lost part, and <see cref="RestoreFigures"/> must not: it reads the figures a save is judged by.
    /// </summary>
    private void ReadFigures(int index, ref HullInfo info)
    {
        LookUpFigures(index, ref info);
        ref var state = ref _hulls.State(index);
        ref var flight = ref _hulls.Flight(index);
        state.Energy = Math.Min(state.Energy, flight.EnergyStorage);
        state.Shield = Math.Min(state.Shield, flight.ShieldCapacity);
    }

    // Reads a ship of parts' figures off its block state as it is, with nothing that a change of them brings about.
    // Where the design, the wreck flag, the alive bits, the cracked parts and the tanks are to the bit those the entry
    // was worked out from, the entry's figures are copied: the same function of the same values. Otherwise they are
    // worked out and kept. A ship at rest is never worked out again, a burning one once a tick (its tanks change in
    // the step), though Step and AgeParts read the figures before and after it. Only a hull with an empty hold and
    // empty bins keeps an entry: what it carries is part of what it weighs, and nothing the entry is found by says so.
    private void LookUpFigures(int index, ref HullInfo info)
    {
        var design = _designs[info.Design];
        ref var flight = ref _hulls.Flight(index);
        var alive = _hulls.BlockStates.Alive(info.BlockState);
        var tanks = _hulls.BlockStates.TankLevels(info.BlockState);
        var entry = index & (FigureEntries - 1);
        var kept = _hulls.BlockStates.Cargo(info.BlockState).IsEmpty && !_hulls.BlockStates.HoldsOre(info.BlockState) && _figureDesigns is not null && alive.Length <= _figureWords && tanks.Length <= _figureTankRoom;
        var keptAlive = kept ? _figureAlive.AsSpan(entry * _figureWords, alive.Length) : default;
        var cracked = _hulls.BlockStates.Cracked(info.BlockState);
        var keptCracks = kept ? _figureCracks.AsSpan(entry * _figureWords, alive.Length) : default;
        var keptTanks = kept ? _figureTanks.AsSpan(entry * _figureTankRoom, tanks.Length) : default;
        if (kept && ReferenceEquals(_figureDesigns![entry], design) && _figureWrecks[entry] == info.Wreck && alive.SequenceEqual(keptAlive) && cracked.SequenceEqual(keptCracks)
            && System.Runtime.InteropServices.MemoryMarshal.AsBytes(tanks).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(keptTanks)))
        {
            flight = _figures[entry];
            flight.Cold = info.Cold;
            return;
        }

        FiguresWorked++;
        _hulls.BlockStates.Figures(design, info.BlockState, out flight, out _);
        if (info.Wreck) flight.MakeWreck();

        // Whether the hull is in a cold cloud is the server's look at the gas (HullInfo.Cold), not a figure of its
        // parts: the figures read between ticks keep it, so a readout shows the rates the next step will use.
        flight.Cold = info.Cold;
        if (!kept)
            return;
        _figureDesigns![entry] = design;
        _figureWrecks[entry] = info.Wreck;
        _figures[entry] = flight;
        alive.CopyTo(keptAlive);
        cracked.CopyTo(keptCracks);
        tanks.CopyTo(keptTanks);
    }

    internal HullBody Body(int index)
    {
        ref var info = ref _hulls.Info(index);
        return new HullBody
        {
            Parts = _partFlights[info.Design]!,
            Cargo = _hulls.BlockStates.Cargo(info.BlockState),
            Ore = _hulls.BlockStates.Bins(info.BlockState),
            Figures = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref _hulls.Flight(index), 1),
            Design = _designs[info.Design],
            Visual = _authoritative ? System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref info.Visual, 1) : default,
            Alive = _hulls.Blocks(index),
            States = _authoritative || info.PredictDamage ? _hulls.BlockStates : null,
            State = info.BlockState,
            Scratch = _scratch,
            Torn = _hulls.BlockStates.Torn(info.BlockState),
            Cracked = _hulls.BlockStates.Cracked(info.BlockState),
            Tears = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref info.Tears, 1),
            Rams = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref info.Rams, 1),
            RamShares = _hulls.BlockStates.RamShares(info.BlockState),
            Family = Family(index),
            Broke = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref info.Broke, 1),
            Tanks = _hulls.BlockStates.TankLevels(info.BlockState),
            CollisionCounts = _hulls.BlockStates.CollisionCounts(info.BlockState),
        };
    }

    /// <summary>
    /// Reads the flight figures of a hull that was just restored from a save off its restored sums, adds its
    /// restored tanks up into <see cref="HullState.Fuel"/>, and leaves its motion, charge and jump exactly as
    /// they were saved. <see cref="Refit"/> is not used for this: it clamps
    /// charge and can restart the shield's change clock, which is right when a block goes and wrong when nothing
    /// happened but a load. Whoever restores the hull checks the saved charge against these figures.
    /// </summary>
    internal void RestoreFigures(int index)
    {
        ref var info = ref _hulls.Info(index);
        info.FittedRevision = _hulls.Revision(index);
        info.FittedCargoRevision = _hulls.BlockStates.CargoRevision(info.BlockState);
        info.FittedOreRevision = _hulls.BlockStates.OreRevision(info.BlockState);
        _hulls.BlockStates.Figures(_designs[info.Design], info.BlockState, out _hulls.Flight(index), out _);
        if (info.Wreck) _hulls.Flight(index).MakeWreck();
        _hulls.State(index).Fuel = TankFuel.Total(_hulls.BlockStates.Tanks(info.BlockState), _designs[info.Design].Tanks);
    }

    /// <summary>
    /// Reads a hull's flight figures again if it has lost blocks since they were last read. The loss is told by
    /// the block state's revision, which rose when the block was taken; block sets are not compared. The figures
    /// come off the hull's running sums, which were brought up to date when the block went, so this looks at no
    /// block, however many went in a step.
    /// </summary>
    internal void Refit(int index)
    {
        ref var info = ref _hulls.Info(index);
        var revision = _hulls.Revision(index);
        if (revision == info.FittedRevision && info.FittedCargoRevision == _hulls.BlockStates.CargoRevision(info.BlockState)
            && info.FittedOreRevision == _hulls.BlockStates.OreRevision(info.BlockState))
            return;

        info.FittedRevision = revision;
        info.FittedCargoRevision = _hulls.BlockStates.CargoRevision(info.BlockState);
        info.FittedOreRevision = _hulls.BlockStates.OreRevision(info.BlockState);
        var hadShield = _hulls.Flight(index).ShieldCapacity > 0f;
        var oldCenter = _hulls.Flight(index).CenterOfMass;
        _hulls.BlockStates.Figures(_designs[info.Design], info.BlockState, out _hulls.Flight(index), out _);
        ref var flight = ref _hulls.Flight(index);
        if (info.Wreck) flight.MakeWreck();
        ref var state = ref _hulls.State(index);

        // The design origin stays put; velocity follows the new live centre of mass.
        state.Velocity += HullRotation.Rotate(Vector3.Cross(state.AngularVelocity, flight.CenterOfMass - oldCenter), state.Orientation);

        // Losing the last emitter takes an online shield away: a change viewers see, with no hit of its own.
        if (hadShield && flight.ShieldCapacity <= 0f && !state.ShieldOffline)
            state.ShieldChangeTicks = 0;
        state.Shield = Math.Min(state.Shield, flight.ShieldCapacity);
        state.Energy = Math.Min(state.Energy, flight.EnergyStorage);

        // A lost tank lost what it held when it went: the hull has what its other tanks hold.
        state.Fuel = TankFuel.Total(_hulls.BlockStates.Tanks(info.BlockState), _designs[info.Design].Tanks);

        // A hull that is in transit has a drive. Nothing strikes one there and none that is coming apart goes in, so
        // this is for whatever takes parts in some other way: a hull that loses its drive in the tunnel falls out of it.
        if (state.Jump == JumpPhase.Tunnel && flight.Ftl == FtlKind.None)
        {
            state.Jump = JumpPhase.None;
            state.JumpTimer = state.JumpCalculation = state.JumpTunnelSeconds = 0;
            state.JumpTunnelElapsed = 0;
            info.Order = default;
        }
    }
}
