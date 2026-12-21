using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// What a crash does besides its damage: the shock that runs through the ship's joints, and which ship it was with.
/// The default is a hit that loads no joint and may take a part whole.
/// </summary>
internal readonly record struct Crash
{
    /// <summary>The impulse the crash gave the hull, in tonne metres per second along the hull's own axes.</summary>
    public Vector3 Shock { get; init; }

    /// <summary>The ship it was with (<see cref="HullField.Family"/>), whose ram it counts to; zero for a rock or anything else.</summary>
    public ulong Partner { get; init; }

    /// <summary>For two hulls of one ship, what broke them apart (<see cref="HullField.BrokenBy"/>), whose ram the contact counts to; else unused.</summary>
    public ulong BrokenBy { get; init; }
}

/// <summary>Working memory of <see cref="PartJoints.Tear"/> for ships of up to so many parts, taken once.</summary>
internal sealed class JointScratch(int parts)
{
    /// <summary>What a branch, or one part, carries through a crash: the impulse and its moment about the pivot.</summary>
    internal struct Carried
    {
        public Double3 Impulse, Moment;
    }

    internal readonly double[] Factor = new double[parts];
    internal readonly int[] Piece = new int[parts];
    internal readonly PartMass[] Mass = new PartMass[parts];
    internal readonly int[] Touches = new int[parts];
    internal readonly Double3[] Turn = new Double3[parts];
    internal readonly Carried[] Branch = new Carried[parts];
    internal readonly double[] Loads = new double[parts];
}

/// <summary>
/// The joints of one design and the one rule that breaks them. A ship is one rigid body: a joint holds fully or is
/// gone, and it never bends. So what a joint carries through a blow follows from statics. The whole ship takes the
/// same turn and the same push; every branch must therefore be given its own share of both, and whatever the blow
/// itself did not give the branch came through the joint it hangs on. That is an impulse and a moment, and a joint
/// breaks when the two together are more than its size class holds.
/// <para>
/// Immutable: compiled once with the design. Plain arithmetic in the tree's order, so the server and a predicting
/// client break the same joints. <see cref="Tear"/> is the one way a joint breaks: whatever hits a ship tells it the
/// impulse and where it landed. Flying and turning never call it.
/// </para>
/// </summary>
internal sealed class PartJoints
{
    private readonly record struct Joint(Double3 At, Double3 Out, double Holds, double Reach);

    private readonly PartTree _tree;
    private readonly PartMassSums _sums;
    private readonly Joint[] _joints;
    private readonly double _push;

    /// <summary>Compiles the joints of a tree. <paramref name="push"/> is <see cref="FlightRules.JointPushShare"/>.</summary>
    internal PartJoints(PartTree tree, PartMassSums sums, double push)
    {
        _tree = tree;
        _sums = sums;
        _push = push;
        _joints = new Joint[tree.Parts.Length];
        for (var i = 1; i < _joints.Length; i++)
        {
            var child = tree.Resolved[i];
            var face = child.Definition.Index(tree.Parts[i].Join.Using);

            // A module stands in its bay with the bay all round it. Nothing pulls it out: it leaves with its bay, and
            // its weight is the bay's to carry.
            if (face < 0) continue;

            // By size class alone, the smaller of the two: a heavier part does not make a stronger joint. A
            // catalogue that names no strength has joints that hold whatever comes.
            var sizes = tree.Catalog.Sizes;
            var own = sizes[child.Definition.Size];
            var other = sizes[tree.Resolved[tree.Parts[i].Parent].Definition.Size];
            var size = own.WidthMm <= other.WidthMm ? own : other;
            if (!(size.JointStrength > 0)) continue;

            // The child's face looks at its parent. A joint holds at its rim, half the class width from the middle.
            var frame = tree.Poses[i].Compose(child.Node(face).Frame());
            _joints[i] = new(frame.Origin, frame.Z * -1, size.JointStrength, size.WidthMm / 2000d);
        }
    }

    /// <summary>
    /// The impulse in tonne metres per second the joint a part hangs on holds, or zero for one that never breaks: the
    /// root, a module in its bay, and every joint of a catalogue that names no strength.
    /// </summary>
    internal double Holds(int part) => _joints[part].Holds;

    /// <summary>
    /// Breaks the joints one blow is too much for and marks each in <paramref name="torn"/> under the part that hung
    /// on it. Returns how many broke. <paramref name="shock"/> is the impulse in the hull's axes, shared evenly by
    /// <paramref name="contacts"/>. What the hull carries counts: fuel (<paramref name="tanks"/>), hold and bins.
    /// A joint holds <paramref name="crackedShare"/> of what it held while the part on either side is <paramref name="cracked"/>.
    /// <para>
    /// The most overloaded joint breaks first, the first in the tree among equals. Its far side is then on its own:
    /// it no longer weighs on the rest. The rest is asked again, as each piece that was touched is stopped by the
    /// blow for its own mass alone, so every break eases the others. It ends when every joint holds, or after
    /// <paramref name="most"/> breaks: a ship comes apart in a few large pieces and never into its parts. Takes no memory.
    /// </para>
    /// </summary>
    internal int Tear(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> tanks, ReadOnlySpan<HoldContainer> cargo, ReadOnlySpan<OreBin> ore,
        ReadOnlySpan<VisualContact> contacts, Vector3 shock, int most, Span<ulong> torn, JointScratch scratch,
        ReadOnlySpan<ulong> cracked = default, double crackedShare = 1)
    {
        if (_joints.Length < 2 || contacts.IsEmpty || !(shock.LengthSquared() > 0f) || !float.IsFinite(shock.LengthSquared()))
            return 0;
        _sums.Factors(alive, tanks, cargo, ore, scratch.Factor);
        var broken = 0;
        while (broken < most)
        {
            Load(alive, torn, contacts, new Double3(shock.X, shock.Y, shock.Z), scratch, cracked, crackedShare);
            var worst = -1;
            var load = 1d;
            for (var i = 1; i < _joints.Length; i++)
                if (scratch.Loads[i] > load) (worst, load) = (i, scratch.Loads[i]);
            if (worst < 0) break;
            BlockSet.Add(torn, worst);
            broken++;
        }

        return broken;
    }

    /// <summary>
    /// What each joint carries of a blow, as a share of what it holds, in <see cref="JointScratch.Loads"/> under the
    /// part that hangs on it; zero where there is no joint to break. <see cref="JointScratch.Factor"/> is filled in.
    /// </summary>
    internal void Load(ReadOnlySpan<ulong> alive, ReadOnlySpan<ulong> torn, ReadOnlySpan<VisualContact> contacts, Double3 shock, JointScratch scratch,
        ReadOnlySpan<ulong> cracked = default, double crackedShare = 1)
    {
        var parts = _tree.Parts;
        var (piece, mass, touches, turn, branch, loads, factor) =
            (scratch.Piece, scratch.Mass, scratch.Touches, scratch.Turn, scratch.Branch, scratch.Loads, scratch.Factor);
        var whole = 0d;

        // The pieces the breaks so far have made, each under its lowest part, and what each weighs.
        for (var i = 0; i < parts.Length; i++)
        {
            (piece[i], mass[i], touches[i], turn[i], branch[i], loads[i]) = (-1, default, 0, default, default, 0);
            if (!BlockSet.Has(alive, i)) continue;
            var parent = parts[i].Parent;
            piece[i] = parent >= 0 && piece[parent] >= 0 && !BlockSet.Has(torn, i) ? piece[parent] : i;
            var part = _sums.Dry(i).Scale(factor[i]);
            whole += part.Mass;
            mass[piece[i]] = mass[piece[i]].Merge(part);
        }

        foreach (ref readonly var contact in contacts)
            if ((uint)contact.Block < (uint)parts.Length && piece[contact.Block] is >= 0 and var touched) touches[touched]++;
        if (!(whole > 0)) return;

        // Every piece that was touched changes its velocity by as much as the whole ship did, so the blow has the less
        // to give the less a piece weighs. A piece nothing touched is out of the crash.
        var push = shock * (1 / whole);
        foreach (ref readonly var contact in contacts)
        {
            if ((uint)contact.Block >= (uint)parts.Length || piece[contact.Block] is not (>= 0 and var at)) continue;
            var given = push * (mass[at].Mass / touches[at]);
            var point = new Double3(contact.Point.X, contact.Point.Y, contact.Point.Z);
            turn[at] += PartPose.Cross(point - mass[at].Center, given);
            branch[contact.Block].Impulse -= given;
            branch[contact.Block].Moment -= PartPose.Cross(point, given);
        }

        for (var i = 0; i < parts.Length; i++)
            if (piece[i] == i && touches[i] > 0) turn[i] = mass[i].Inertia.Solve(turn[i]);

        // A child comes after its parent, so going down the list every branch is complete when its joint is asked.
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            if (piece[i] < 0 || touches[piece[i]] == 0) continue;
            var part = _sums.Dry(i).Scale(factor[i]);
            var spin = turn[piece[i]];
            var gains = (push + PartPose.Cross(spin, part.Center - mass[piece[i]].Center)) * part.Mass;
            branch[i].Impulse += gains;
            branch[i].Moment += PartPose.Cross(part.Center, gains) + part.Inertia.Times(spin);
            if (piece[i] == i) continue;

            ref var parent = ref branch[parts[i].Parent];
            parent.Impulse += branch[i].Impulse;
            parent.Moment += branch[i].Moment;
            ref readonly var joint = ref _joints[i];
            if (!(joint.Holds > 0)) continue;

            // Two parts pressed together hold far more than two pulled apart, so what pushes them onto each other
            // counts for a share. A pull and a push sideways count in full, and so does what bends or twists.
            var impulse = branch[i].Impulse;
            var moment = branch[i].Moment - PartPose.Cross(joint.At, impulse);
            var along = impulse.X * joint.Out.X + impulse.Y * joint.Out.Y + impulse.Z * joint.Out.Z;
            if (along > 0) impulse -= joint.Out * (along * (1 - _push));
            var holds = joint.Holds;
            if (!cracked.IsEmpty && (BlockSet.Has(cracked, i) || BlockSet.Has(cracked, parts[i].Parent))) holds *= crackedShare;
            loads[i] = (impulse.Length + moment.Length / joint.Reach) / holds;
        }
    }
}
