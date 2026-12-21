using System.Numerics;

namespace Prospect.Game.World;

/// <summary>What a hull ran into, as the contact between them finds it.</summary>
internal readonly struct StruckBody
{
    /// <summary>Its velocity at the point of contact, its spin included.</summary>
    public Vector3 Velocity { get; private init; }

    /// <summary>Its inverse mass, and how freely it gives way at the contact: that and its turning.</summary>
    public float Give { get; private init; }

    /// <inheritdoc cref="Give" />
    public float InverseMass { get; private init; }

    /// <summary>False for a body that takes its share of a push without turning.</summary>
    public bool Turns { get; private init; }

    /// <summary>Its spin, its moments of inertia and what a unit of the push it is given turns it by, about its own axes.</summary>
    public Vector3 Spin { get; private init; }

    /// <inheritdoc cref="Spin" />
    public Vector3 Inertia { get; private init; }

    /// <inheritdoc cref="Spin" />
    public Vector3 Lever { get; private init; }

    /// <summary>A body that never turns, as an asteroid; one that gives nothing is held where it is.</summary>
    public static StruckBody Solid(Vector3 velocity, float inverseMass) => new() { Velocity = velocity, Give = inverseMass, InverseMass = inverseMass };

    /// <summary>Another hull.</summary>
    public static StruckBody Hull(Vector3 velocity, in FlightParams flight, Vector3 spin, Vector3 lever) => new()
    {
        Velocity = velocity,
        Give = 1f / flight.Mass,
        InverseMass = 1f / flight.Mass + Vector3.Dot(lever / flight.Inertia, lever),
        Turns = true,
        Spin = spin,
        Inertia = flight.Inertia,
        Lever = lever,
    };
}

/// <summary>
/// One hull's turn in a crash whose spin is limited (<see cref="FlightRules.CrashSpinLimit"/>): what a push at the
/// contact leaves it turning at, and the push that goes with it (<see cref="Solve"/>).
/// </summary>
/// <remarks>
/// A push turns the hull as it would a free body, and a turn past the limit is braked while the push lasts, by a torque
/// against the spin the hull ends with. So of all spins within the limit the hull ends with the one nearest to the free
/// one, nearness measured by the energy of the difference. Three things follow, for any moments of inertia about the
/// hull's own three axes, which are all a contact knows of a hull. A ship of parts flies by its full tensor, and by that
/// one the first holds only nearly: see <see cref="HullSim.Bounce"/>.
/// <list type="bullet">
/// <item>The brake only ever takes energy: with the closing speed <c>c</c> before and <c>c'</c> after a push <c>J</c>, the
/// two hulls gain <c>-J (c + c') / 2</c> less the brake's work, and neither term is above zero while the bounce gives
/// back no more than it took.</item>
/// <item>A harder push never closes the two faster, so one push brings them to the speed they bounce off at, and it is
/// found by a search that cannot miss it.</item>
/// <item>A spin within the limit, or one the hull already had above it, is left alone: the most is the larger of the
/// two, and a push that ends within it is not braked at all.</item>
/// </list>
/// Cutting the spin back after an ordinary push does none of this: the push was worked out for a contact that gives way
/// by turning, and a ship that may not turn was pushed off with energy it never had. Doubles in a fixed order, with
/// nothing but arithmetic and square roots: the server and the predicting client must come to the same bits.
/// </remarks>
internal readonly struct CrashTurn
{
    // Newton's steps for the brake approach it from below and settle in five or six; those for the push are kept
    // between bounds that halve where a step leaves them.
    private const int BrakeSteps = 32, PushSteps = 64;

    private readonly double _ix, _iy, _iz, _lx, _ly, _lz, _sx, _sy, _sz, _most2;
    private readonly bool _turns;

    /// <summary>
    /// A hull that turns at <paramref name="spin"/> about its own axes, with these moments of <paramref name="inertia"/>,
    /// pushed where a unit push turns it by <paramref name="lever"/>, and that a crash leaves at <paramref name="limit"/>
    /// or at the spin it has, whichever is more.
    /// </summary>
    public CrashTurn(Vector3 spin, Vector3 inertia, Vector3 lever, float limit)
    {
        (_ix, _iy, _iz) = (inertia.X, inertia.Y, inertia.Z);
        (_lx, _ly, _lz) = (lever.X, lever.Y, lever.Z);
        (_sx, _sy, _sz) = (spin.X, spin.Y, spin.Z);
        _most2 = Math.Max(_sx * _sx + _sy * _sy + _sz * _sz, (double)limit * limit);
        _turns = true;
    }

    /// <summary>True when a blow that adds <paramref name="added"/> to the spin leaves it within the most, and is no business of the limit's.</summary>
    public bool Free(Vector3 added)
    {
        double x = _sx + added.X, y = _sy + added.Y, z = _sz + added.Z;
        return !_turns || !(x * x + y * y + z * z > _most2);
    }

    /// <summary>
    /// The push between two hulls that close at <paramref name="closing"/> and part at <paramref name="bounce"/> times
    /// that, with the spins it leaves them. <paramref name="give"/> is how freely the two move apart without turning: the
    /// sum of their inverse masses. A body that does not turn, as a rock, is a default <paramref name="other"/>.
    /// <paramref name="guess"/> is the push of the contact without a limit.
    /// </summary>
    public static double Solve(in CrashTurn own, in CrashTurn other, double closing, double bounce, double give, double guess, out Vector3 ownSpin, out Vector3 otherSpin)
    {
        var start = own.Against + other.Against;
        double low = 0, high = closing * (1 + bounce) / give, push = Math.Min(guess, high);
        for (var step = 0; ; step++)
        {
            var against = own.After(push, out ownSpin, out var ownGive) + other.After(push, out otherSpin, out var otherGive);

            // How much faster the two still close than they should part.
            var left = closing * (1 + bounce) - push * give - (against - start);
            if (step == PushSteps || Math.Abs(left) <= 1e-9 * closing) return push;
            if (left > 0) low = push;
            else high = push;
            push += left / (give + ownGive + otherGive);
            if (!(push > low && push < high)) push = (low + high) * 0.5;
        }
    }

    // How fast the contact moves with the push for the spin the hull has.
    private double Against => _lx * _sx + _ly * _sy + _lz * _sz;

    // The spin after a push, how fast the contact moves with the push for it, and how much faster for a push harder by one.
    private double After(double push, out Vector3 spin, out double give)
    {
        spin = default;
        give = 0;
        if (!_turns) return 0;

        double hx = _ix * _sx + _lx * push, hy = _iy * _sy + _ly * push, hz = _iz * _sz + _lz * push;
        double x = hx / _ix, y = hy / _iy, z = hz / _iz;
        double ax = 1 / _ix, ay = 1 / _iy, az = 1 / _iz;
        give = _lx * _lx * ax + _ly * _ly * ay + _lz * _lz * az;
        var size2 = x * x + y * y + z * z;
        if (size2 > _most2)
        {
            // The nearest spin on the sphere of the most, by the energy of the difference: the hull's momentum over
            // its moments, each raised by one figure, the brake. Newton's step for the inverse of the size.
            var most = Math.Sqrt(_most2);
            var size = Math.Sqrt(size2);
            double brake = 0, bent = 0;
            for (var step = 0; step < BrakeSteps; step++)
            {
                bent = x * x * ax + y * y * ay + z * z * az;
                if (size <= most * (1 + 1e-13)) break;
                brake += (size / most - 1) * size * size / bent;
                (ax, ay, az) = (1 / (_ix + brake), 1 / (_iy + brake), 1 / (_iz + brake));
                (x, y, z) = (hx * ax, hy * ay, hz * az);
                size = Math.Sqrt(x * x + y * y + z * z);
            }

            var across = _lx * x * ax + _ly * y * ay + _lz * z * az;
            give = Math.Max(0, _lx * _lx * ax + _ly * _ly * ay + _lz * _lz * az - across * across / bent);
        }

        spin = new Vector3((float)x, (float)y, (float)z);
        return _lx * x + _ly * y + _lz * z;
    }
}
