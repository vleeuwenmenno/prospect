using System.Runtime.CompilerServices;

namespace Prospect.Game.World;

/// <summary>
/// One ram as the hull that was struck keeps it: what the ship that struck it may still do to it, over every contact
/// until the ram is over. How much of each part it has taken is kept beside the parts (<see cref="BlockStateStore.RamShares"/>).
/// </summary>
public struct RamRecord
{
    /// <summary>The ship on the other side (<see cref="HullField.Family"/>). Zero in a place with no ram.</summary>
    public ulong Partner;

    /// <summary>The damage it may still do, before the shield.</summary>
    public float Damage;

    /// <summary>The impulse it may still send through the joints, in tonne metres per second, before the shield.</summary>
    public float Shock;

    /// <summary>The ticks left of it, counted down from its first contact and never up again.</summary>
    public ushort Ticks;

    /// <summary>The joints it may still break.</summary>
    public byte Breaks;
}

/// <summary>
/// The rams a hull is in, one entry a ship on the other side, and the rules that open, share and end them. A ship that
/// is rammed spins and swings into the other again; all of it is one ram with one budget. Only a contact between two
/// hulls over the safe speed opens one. A rock never does, so scraping along one neither spares a ship nor costs it.
/// <para>
/// Plain arithmetic on the hull's own state in a fixed order, so the server and a client that was told the same
/// records do the same with them. Nothing here takes memory.
/// </para>
/// </summary>
[InlineArray(Places)]
public struct RamTable
{
    /// <summary>
    /// How many rams a hull keeps at once: one byte of a part's four in <see cref="BlockStateStore.RamShares"/> each. A
    /// further ship replaces one; see <see cref="Open"/>.
    /// </summary>
    public const int Places = 4;

    /// <summary>The whole of what one ram may take of a part, in the steps <see cref="BlockStateStore.RamShares"/> counts it by.</summary>
    internal const int WholeShare = byte.MaxValue;

    private RamRecord _element0;

    /// <summary>How long a ram lasts from its first contact, in ticks.</summary>
    internal static ushort Lasts(FlightRules rules) => (ushort)Math.Clamp((int)MathF.Round(rules.RamSeconds / HullSim.Dt), 1, ushort.MaxValue);

    /// <summary>Whether the hull is in any ram.</summary>
    internal static bool Any(in RamTable rams)
    {
        for (var i = 0; i < Places; i++)
            if (rams[i].Ticks > 0) return true;
        return false;
    }

    /// <summary>
    /// The place of the ram a contact with <paramref name="partner"/> belongs to, or -1 for one that would open a new
    /// one. A hull struck by what broke off itself (<paramref name="own"/>) is still in the crash that broke it off: that
    /// contact counts to its newest ram, so a ship is not hit by its own tail as by a second attacker.
    /// </summary>
    internal static int Find(in RamTable rams, ulong own, ulong partner)
    {
        for (var i = 0; i < Places; i++)
            if (rams[i].Ticks > 0 && rams[i].Partner == partner) return i;
        if (partner != own) return -1;
        var newest = -1;
        for (var i = 0; i < Places; i++)
            if (rams[i].Ticks > 0 && (newest < 0 || rams[i].Ticks > rams[newest].Ticks)) newest = i;
        return newest;
    }

    /// <summary>
    /// The place of the ram a contact belongs to, opened with a whole budget if there is none. With every place taken it
    /// replaces the ram with the most damage left, the one nearest its end among equals. Nobody gains by filling the table:
    /// a ship cannot be spared that way, since a further ram always has its own whole budget, and one that has spent
    /// its budget starts anew only once four other ships have each spent as much on the same hull in the same moment.
    /// </summary>
    internal static int Open(ref RamTable rams, ulong own, ulong partner, FlightRules rules, Span<uint> shares)
    {
        var at = Find(rams, own, partner);
        if (at >= 0) return at;
        at = 0;
        for (var i = 1; i < Places && rams[at].Ticks > 0; i++)
            if (rams[i].Ticks == 0 || rams[i].Damage > rams[at].Damage || (rams[i].Damage == rams[at].Damage && rams[i].Ticks < rams[at].Ticks)) at = i;
        Clear(shares, at);
        rams[at] = new RamRecord
        {
            Partner = partner,
            Damage = rules.CollisionDamageCap,
            Shock = rules.CollisionShockCap * rules.CollisionShockScale,
            Ticks = Lasts(rules),
            Breaks = (byte)rules.JointBreaks,
        };
        return at;
    }

    /// <summary>One tick passes for every ram, and one that is over is forgotten with what it took of each part.</summary>
    internal static void Age(ref RamTable rams, Span<uint> shares)
    {
        for (var i = 0; i < Places; i++)
        {
            if (rams[i].Ticks == 0 || --rams[i].Ticks > 0) continue;
            rams[i] = default;
            Clear(shares, i);
        }
    }

    /// <summary>
    /// What a ram in a place takes of a part that is asked for <paramref name="hit"/> points, with
    /// <paramref name="limit"/> the most one ram takes of it, and notes it in the part's <paramref name="share"/>. The
    /// note is rounded up to its step, so a ram never takes more than the limit however many contacts it has.
    /// </summary>
    internal static float Take(ref uint share, int place, float hit, float limit)
    {
        var used = (int)(share >> place * 8 & 0xFF);
        hit = Math.Min(hit, limit * ((WholeShare - used) / (float)WholeShare));
        if (!(hit > 0)) return 0;
        used = Math.Min(WholeShare, used + (int)MathF.Ceiling(hit / limit * WholeShare));
        share = share & ~(0xFFu << place * 8) | (uint)used << place * 8;
        return hit;
    }

    private static void Clear(Span<uint> shares, int place)
    {
        var keep = ~(0xFFu << place * 8);
        foreach (ref var share in shares) share &= keep;
    }

    /// <summary>
    /// Whether these are rams a hull can be in under these rules: what is left of each within what one starts with, no
    /// ship twice, nothing in a place with no ram, and nothing taken of a part that is gone or by a ram that is over.
    /// </summary>
    internal static bool Valid(in RamTable rams, ReadOnlySpan<uint> shares, ReadOnlySpan<ulong> alive, FlightRules rules)
    {
        var open = 0u;
        for (var i = 0; i < Places; i++)
        {
            ref readonly var ram = ref rams[i];
            if (ram.Ticks == 0)
            {
                if (ram.Partner != 0 || ram.Damage != 0 || ram.Shock != 0 || ram.Breaks != 0) return false;
                continue;
            }

            // Written so that a value that is no number fails it.
            if (ram.Partner == 0 || ram.Ticks > Lasts(rules) || ram.Breaks > rules.JointBreaks
                || !(ram.Damage >= 0 && ram.Damage <= rules.CollisionDamageCap) || !(ram.Shock >= 0 && ram.Shock <= rules.CollisionShockCap * rules.CollisionShockScale)) return false;
            for (var j = 0; j < i; j++)
                if (rams[j].Ticks > 0 && rams[j].Partner == ram.Partner) return false;
            open |= 0xFFu << i * 8;
        }

        for (var part = 0; part < shares.Length; part++)
            if ((shares[part] & ~open) != 0 || (shares[part] != 0 && !BlockSet.Has(alive, part))) return false;
        return true;
    }
}
