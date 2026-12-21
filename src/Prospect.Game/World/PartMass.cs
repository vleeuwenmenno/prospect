namespace Prospect.Game.World;

/// <summary>Symmetric inertia about the live centre in design axes, in tonne square metres.</summary>
public readonly record struct InertiaTensor(double XX, double YY, double ZZ, double XY, double XZ, double YZ)
{
    internal InertiaTensor Plus(in InertiaTensor b) =>
        new(XX + b.XX, YY + b.YY, ZZ + b.ZZ, XY + b.XY, XZ + b.XZ, YZ + b.YZ);

    internal InertiaTensor Scale(double factor) =>
        new(XX * factor, YY * factor, ZZ * factor, XY * factor, XZ * factor, YZ * factor);

    // The parallel-axis term. A uniform line along d has the same tensor per tonne divided by twelve.
    internal static InertiaTensor Offset(Double3 d) => new(
        d.Y * d.Y + d.Z * d.Z, d.X * d.X + d.Z * d.Z, d.X * d.X + d.Y * d.Y,
        -d.X * d.Y, -d.X * d.Z, -d.Y * d.Z);

    /// <summary>The angular momentum of a body with this inertia that turns at <paramref name="spin"/>.</summary>
    internal Double3 Times(Double3 spin) => new(
        XX * spin.X + XY * spin.Y + XZ * spin.Z,
        XY * spin.X + YY * spin.Y + YZ * spin.Z,
        XZ * spin.X + YZ * spin.Y + ZZ * spin.Z);

    /// <summary>Solves I α = torque in design axes. An empty hull cannot accelerate.</summary>
    public Double3 Solve(Double3 torque)
    {
        // LDLᵀ avoids cancelling the large terms of a determinant for a long, thin hull. A pivot
        // lost to cancellation can even be negative for a rod turned off the axes. Bound each
        // subtraction by its own rounding scale so an axis-aligned rod keeps its small moment.
        if (XX == 0 || YY == 0 || ZZ == 0) return default;
        var yx = XY / XX;
        var zx = XZ / XX;
        var y = YY - yx * XY;
        if (y < YY * 1e-15) y = YY * 1e-15;
        var cross = YZ - zx * XY;
        var zy = cross / y;
        var z = ZZ - zx * XZ - zy * cross;
        if (z < ZZ * 1e-15) z = ZZ * 1e-15;

        var b = torque.Y - yx * torque.X;
        var az = (torque.Z - zx * torque.X - zy * b) / z;
        var ay = b / y - zy * az;
        var ax = torque.X / XX - yx * ay - zx * az;
        return new(ax, ay, az);
    }
}

/// <summary>Tonnes, centre in metres from the command pivot, and inertia about that centre.</summary>
public readonly record struct PartMass(double Mass, Double3 Center, InertiaTensor Inertia)
{
    // Combine about the new centre directly. Subtracting moments about the pivot would lose
    // the inertia of a millimetre box left alone kilometres from that pivot.
    internal PartMass Merge(in PartMass b)
    {
        if (Mass == 0) return b;
        if (b.Mass == 0) return this;
        var total = Mass + b.Mass;
        var delta = b.Center - Center;
        var share = b.Mass / total;
        var shift = InertiaTensor.Offset(delta).Scale(Mass * share);
        return new(total, Center + delta * share, Inertia.Plus(b.Inertia).Plus(shift));
    }

    internal PartMass Scale(double factor) => new(Mass * factor, Center, Inertia.Scale(factor));

    internal static PartMass Unit(in ResolvedPart part, in PartPose pose)
    {
        var sum = default(PartMass);
        for (int i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var box = part.Box(i);
            // Subtract in whole millimetres before converting a thin box far from its pivot.
            var lo = new Double3(box.Min.X, box.Min.Y, box.Min.Z);
            var hi = new Double3(box.Max.X, box.Max.Y, box.Max.Z);
            var size = (hi - lo) * .001;
            var center = pose.Point((lo + hi) * .0005);
            // Each side contributes its variance along the corresponding turned axis.
            var tensor = InertiaTensor.Offset(pose.X * size.X)
                .Plus(InertiaTensor.Offset(pose.Y * size.Y))
                .Plus(InertiaTensor.Offset(pose.Z * size.Z));
            sum = sum.Merge(new(box.MassShare, center, tensor.Scale(box.MassShare / 12d)));
        }
        return new(1, sum.Center, sum.Inertia.Scale(1 / sum.Mass));
    }
}

/// <summary>
/// Live mass of one part hull. Each alive word owns one dry subtotal. Changing it rebuilds
/// that leaf and its ancestors in the same left-to-right order as a fresh build.
/// </summary>
public sealed class PartMassSums
{
    private readonly PartMass[] _dry;
    private readonly (int Owner, PartMass Full)[] _tanks;
    private readonly int[] _bins;
    private readonly ulong[] _alive;
    private readonly PartMass[] _nodes;
    private readonly int _leaves;

    /// <summary>Compiles all box geometry once. Only the owner mask and tank fills vary in play.</summary>
    public PartMassSums(PartTree tree) : this(tree, PartPose.Frame(default, default)) { }

    internal PartMassSums(PartTree tree, in PartPose root)
    {
        _dry = new PartMass[tree.Parts.Length];
        _alive = new ulong[BlockSet.WordCount(_dry.Length)];
        _leaves = 1;
        while (_leaves < _alive.Length) _leaves *= 2;
        _nodes = new PartMass[2 * _leaves];
        var tanks = new List<(int, PartMass)>();
        var bins = new List<int>();
        for (int i = 0; i < _dry.Length; i++)
        {
            ref readonly var part = ref tree.Resolved[i];
            var unit = PartMass.Unit(part, root.Compose(tree.Poses[i]));
            _dry[i] = unit.Scale(part.Figure("mass"));
            if (part.Definition.Tank) tanks.Add((i, unit.Scale(part.Figure("capacity"))));
            // In tree order, which is the order of the design's bins: a hull's bins are told and kept in it.
            if (part.Definition.Role == "oreBin") bins.Add(i);
        }
        _tanks = tanks.ToArray();
        _bins = bins.ToArray();
    }

    /// <summary>Number of fills required, in tree order, including lost tanks.</summary>
    public int TankCount => _tanks.Length;

    /// <summary>Reads current owner bits and fractional tank fills (0 to 1). Lost tanks contribute nothing.</summary>
    public PartMass Refresh(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> fills = default)
    {
        Check(alive, fills);
        for (int i = 0; i < alive.Length; i++)
        {
            if (_alive[i] == alive[i]) continue;
            Leaf(i, alive[i]);
            for (int n = (_leaves + i) / 2; n > 0; n /= 2) Merge(n);
        }
        return Loaded(fills);
    }

    internal PartMass Rebuild(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> fills = default)
    {
        Check(alive, fills);
        for (int i = 0; i < alive.Length; i++) Leaf(i, alive[i]);
        for (int n = _leaves - 1; n > 0; n--) Merge(n);
        return Loaded(fills);
    }

    /// <summary>
    /// The mass of the live parts and their fuel without touching what this object remembers, so one compiled tree
    /// serves any thread: the leaves and their merges in the order of <see cref="Rebuild"/>, on the stack, which gives
    /// the bits <see cref="Refresh"/> gives. Takes no memory. For a tree of at most <see cref="PartHull.MaxParts"/> parts.
    /// </summary>
    internal PartMass Evaluate(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> fills)
    {
        Check(alive, fills);
        Span<PartMass> nodes = stackalloc PartMass[2 * _leaves];
        nodes.Clear();
        for (int word = 0; word < alive.Length; word++)
        {
            var sum = default(PartMass);
            int start = word * 64;
            int end = Math.Min(start + 64, _dry.Length);
            for (int i = start; i < end; i++)
                if (BlockSet.Has(alive, i)) sum = sum.Merge(_dry[i]);
            nodes[_leaves + word] = sum;
        }
        for (int n = _leaves - 1; n > 0; n--) nodes[n] = nodes[n * 2].Merge(nodes[n * 2 + 1]);
        var total = nodes[1];
        for (int i = 0; i < fills.Length; i++)
        {
            ref readonly var tank = ref _tanks[i];
            if (!BlockSet.Has(alive, tank.Owner)) continue;
            if (!(fills[i] >= 0 && fills[i] <= 1)) throw new ArgumentOutOfRangeException(nameof(fills));
            total = total.Merge(tank.Full.Scale(fills[i]));
        }
        return total;
    }

    // As for blocks, payload shares its rack's distribution. The dry tensor already has its orientation.
    // What a bin holds is spread through the bin the same way; ore is one record a bin, in the bins' order, or none.
    internal PartMass Payload(ReadOnlySpan<ulong> alive, ReadOnlySpan<HoldContainer> cargo, ReadOnlySpan<OreBin> ore = default)
    {
        var sum = default(PartMass);
        foreach (ref readonly var c in cargo)
            if (c.Amount > 0 && BlockSet.Has(alive, c.Rack))
                sum = sum.Merge(_dry[c.Rack].Scale(c.Amount / 1000 / _dry[c.Rack].Mass));
        for (var b = 0; b < ore.Length && b < _bins.Length; b++)
            if (ore[b].Kg > 0 && BlockSet.Has(alive, _bins[b]))
                sum = sum.Merge(_dry[_bins[b]].Scale(ore[b].Kg / 1000 / _dry[_bins[b]].Mass));
        return sum;
    }

    /// <summary>One part's dry mass, centre and inertia in the design's frame.</summary>
    internal ref readonly PartMass Dry(int part) => ref _dry[part];

    /// <summary>
    /// How many times its dry mass each live part weighs with what it carries: the fuel in a tank, the containers in a
    /// rack, the ore in a bin, in the same tonnes the hull's own mass counts. Zero for a lost part. What a part carries is
    /// spread as the part is, so its centre and the shape of its inertia are the dry ones.
    /// </summary>
    internal void Factors(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> tanks, ReadOnlySpan<HoldContainer> cargo, ReadOnlySpan<OreBin> ore, Span<double> into)
    {
        for (var i = 0; i < _dry.Length; i++) into[i] = BlockSet.Has(alive, i) ? 1 : 0;
        for (var t = 0; t < tanks.Length && t < _tanks.Length; t++) Carry(_tanks[t].Owner, tanks[t], alive, into);
        foreach (ref readonly var c in cargo) Carry(c.Rack, c.Amount, alive, into);
        for (var b = 0; b < ore.Length && b < _bins.Length; b++) Carry(_bins[b], ore[b].Kg, alive, into);
    }

    private void Carry(int part, double kilograms, ReadOnlySpan<ulong> alive, Span<double> into)
    {
        if (kilograms > 0 && BlockSet.Has(alive, part)) into[part] += kilograms / 1000 / _dry[part].Mass;
    }

    private void Check(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> fills)
    {
        if (alive.Length != _alive.Length || fills.Length != TankCount)
            throw new ArgumentException("The owner set or tank fills do not match this part tree.");
    }

    private void Leaf(int word, ulong bits)
    {
        _alive[word] = bits;
        var sum = default(PartMass);
        int start = word * 64;
        int end = Math.Min(start + 64, _dry.Length);
        for (int i = start; i < end; i++)
            if (BlockSet.Has(_alive, i)) sum = sum.Merge(_dry[i]);
        _nodes[_leaves + word] = sum;
    }

    private void Merge(int n) => _nodes[n] = _nodes[n * 2].Merge(_nodes[n * 2 + 1]);

    private PartMass Loaded(ReadOnlySpan<double> fills)
    {
        var sum = _nodes[1];
        for (int i = 0; i < fills.Length; i++)
        {
            ref readonly var tank = ref _tanks[i];
            if (!BlockSet.Has(_alive, tank.Owner)) continue;
            if (!(fills[i] >= 0 && fills[i] <= 1)) throw new ArgumentOutOfRangeException(nameof(fills));
            sum = sum.Merge(tank.Full.Scale(fills[i]));
        }
        return sum;
    }
}
