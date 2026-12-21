using System.Buffers.Text;
using System.Text;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

/// <summary>What a cracked part costs its ship, beside the weaker joints every cracked part has.</summary>
[Flags]
internal enum CrackCost : ushort
{
    /// <summary>It works as before; only its joints hold less.</summary>
    None = 0,

    /// <summary>Its jets push less.</summary>
    Thrust = 1,

    /// <summary>It makes less power.</summary>
    Power = 2,

    /// <summary>It stores less energy.</summary>
    Battery = 4,

    /// <summary>It turns the ship more slowly.</summary>
    Turning = 8,

    /// <summary>It fills the shield more slowly.</summary>
    Shield = 16,

    /// <summary>It charges a jump more slowly.</summary>
    Jump = 32,

    /// <summary>Its fuel leaks into space.</summary>
    Leak = 64,
}

/// <summary>The cracked parts of one kind on a ship: how many, what each costs, and the fuel they lose together.</summary>
internal readonly record struct CrackRow(PartDefinition Kind, int Count, CrackCost Cost, double LeakKgPerSecond);

/// <summary>
/// Which parts of a ship are cracked and what that costs, for the Ship window's DAMAGE section and the notice, apart
/// from drawing so it can be tested without fonts. It reads the sets a hull's view carries
/// (<see cref="Prospect.Game.Client.HullView.Cracked"/>, <c>Leaking</c>) and each part's own figures, never its role, so
/// a part that gains a figure is described right with no change here. Fixed buffers; nothing takes memory once made.
/// </summary>
internal sealed class ShipDamage
{
    /// <summary>The kinds of part listed; a ship with more cracked kinds says how many parts are left out.</summary>
    public const int MaxRows = 12;

    /// <summary>The costs in the order they are listed.</summary>
    private const int Costs = 7;

    private readonly Dictionary<string, WorkshopCard> _names;
    private readonly CrackRow[] _rows = new CrackRow[MaxRows];
    private readonly ulong[] _seen = new ulong[BlockSet.WordCount(PartAdmission.MaxParts)];
    private readonly byte[] _text = new byte[NoticeCatalogue.MaxText];
    private uint _hull;

    /// <summary>A reader that names parts as <paramref name="names"/> does, by the part's id (<see cref="WorkshopLook.ReadCards"/>).</summary>
    public ShipDamage(Dictionary<string, WorkshopCard> names) => _names = names;

    /// <summary>The kinds of part that are cracked, in the ship's own order, after <see cref="Read"/>.</summary>
    public ReadOnlySpan<CrackRow> Rows => _rows.AsSpan(0, Count);

    /// <summary>The rows filled.</summary>
    public int Count { get; private set; }

    /// <summary>The cracked parts, all kinds together.</summary>
    public int Cracked { get; private set; }

    /// <summary>Cracked parts that work as before and only hold less at their joints; they have no row of their own.</summary>
    public int JointsOnly { get; private set; }

    /// <summary>Cracked parts of kinds past <see cref="MaxRows"/>.</summary>
    public int Unlisted { get; private set; }

    /// <summary>The fuel all cracked tanks lose, in kilograms a second.</summary>
    public double Leaking { get; private set; }

    /// <summary>Reads the cracked parts of a hull of <paramref name="design"/>.</summary>
    public void Read(HullDesign design, ReadOnlySpan<ulong> cracked, ReadOnlySpan<ulong> leaking, FlightRules rules)
    {
        Count = Cracked = Unlisted = JointsOnly = 0;
        Leaking = 0;
        var parts = design.Parts.Resolved;
        for (var i = 0; i < parts.Length && !cracked.IsEmpty; i++)
        {
            if (!BlockSet.Has(cracked, i))
                continue;
            Cracked++;
            var kind = parts[i].Definition;
            var leak = 0d;
            if (!leaking.IsEmpty && BlockSet.Has(leaking, i) && design.TankOf(i) is >= 0 and var tank)
                leak = design.Tanks[tank].Capacity / (double)rules.CrackedTankSeconds;
            Leaking += leak;
            var cost = CostOf(parts[i]) | (leak > 0 ? CrackCost.Leak : CrackCost.None);
            if (cost == CrackCost.None)
            {
                JointsOnly++;
                continue;
            }

            var row = 0;
            while (row < Count && !ReferenceEquals(_rows[row].Kind, kind))
                row++;
            if (row == MaxRows)
            {
                Unlisted++;
                continue;
            }

            if (row == Count)
                _rows[Count++] = new CrackRow(kind, 0, cost, 0);
            _rows[row] = _rows[row] with
            {
                Count = _rows[row].Count + 1,
                LeakKgPerSecond = _rows[row].LeakKgPerSecond + leak,
                Cost = _rows[row].Cost | cost,
            };
        }
    }

    /// <summary>What a cracked part of this kind costs, from the figures it has; a leak only while its tank holds fuel.</summary>
    public static CrackCost CostOf(in ResolvedPart part)
    {
        var cost = CrackCost.None;
        if (part.Definition.Jet) cost |= CrackCost.Thrust;
        if (part.Figure("generation") > 0) cost |= CrackCost.Power;
        if (part.Figure("storage") > 0) cost |= CrackCost.Battery;
        if (part.Figure("torque") > 0) cost |= CrackCost.Turning;
        if (part.Figure("shieldRecharge") > 0) cost |= CrackCost.Shield;
        if (part.Figure(PartDefinition.FtlPowerFigure) > 0) cost |= CrackCost.Jump;
        return cost;
    }

    /// <summary>The name of a kind of part as the workshop's card has it.</summary>
    public ReadOnlySpan<byte> Name(PartDefinition kind) => _names.TryGetValue(kind.Id, out var card) ? card.TitleText : "Part"u8;

    /// <summary>
    /// The words of the <paramref name="index"/>th cost of a row, such as "60 % thrust" or "leaks 34.7 kg/s", into
    /// <paramref name="to"/>; false past the last.
    /// </summary>
    public static bool Words(in CrackRow row, int index, FlightRules rules, Span<byte> to, out int length)
    {
        length = 0;
        for (var i = 0; i < Costs; i++)
        {
            var cost = (CrackCost)(1 << i);
            if ((row.Cost & cost) == 0 || index-- != 0)
                continue;
            if (cost == CrackCost.Leak)
            {
                Put(to, ref length, "leaks "u8);
                Put(to, ref length, row.LeakKgPerSecond, row.LeakKgPerSecond < 10 ? 2 : 1);
                Put(to, ref length, " kg/s"u8);
                return true;
            }

            Put(to, ref length, 100d * rules.CrackedOutput, 0);
            Put(to, ref length, cost switch
            {
                CrackCost.Thrust => " % thrust"u8,
                CrackCost.Power => " % power"u8,
                CrackCost.Battery => " % battery"u8,
                CrackCost.Turning => " % turning"u8,
                CrackCost.Shield => " % shield recharge"u8,
                _ => " % jump charge speed"u8,
            });
            return true;
        }

        return false;
    }

    /// <summary>Forgets the ship last followed: the next one's cracks are not news.</summary>
    public void Reset() => _hull = 0;

    /// <summary>
    /// Posts one notice when a part of the ship flown cracks, once for each crossing: a part that stays cracked is not
    /// told again, one that was mended and cracks anew is. Cracks of one crash that come a tick apart take the place of
    /// the notice before, so a crash leaves one. A ship seen for the first time (its id is <paramref name="hull"/>, zero
    /// for none) is taken as it is.
    /// </summary>
    public void Track(NoticeBoard board, uint hull, HullDesign? design, ReadOnlySpan<ulong> cracked, ReadOnlySpan<ulong> leaking, FlightRules rules)
    {
        var known = hull != 0 && hull == _hull;
        _hull = hull;
        var news = false;
        for (var w = 0; w < _seen.Length; w++)
        {
            var now = w < cracked.Length ? cracked[w] : 0;
            news |= (now & ~_seen[w]) != 0;
            _seen[w] = now;
        }

        if (!known || !news || design is null)
            return;
        Read(design, cracked, leaking, rules);
        board.Withdraw(NoticeKinds.PartsCracked);
        board.Post(NoticeKinds.PartsCracked, Told(rules));
    }

    // "Engine cracked: 60 % thrust. ..." for one part, "7 parts cracked. ..." for more, and a leak named either way.
    private ReadOnlySpan<byte> Told(FlightRules rules)
    {
        var text = _text.AsSpan();
        var at = 0;
        if (Cracked == 1 && Count == 1)
        {
            Put(text, ref at, Name(_rows[0].Kind));
            Put(text, ref at, " cracked: "u8);
            for (var i = 0; ; i++)
            {
                var mark = at;
                if (i > 0) Put(text, ref at, ", "u8);
                if (!Words(_rows[0], i, rules, text[at..], out var length))
                {
                    at = mark;
                    break;
                }

                at += length;
            }

            Put(text, ref at, "."u8);
        }
        else
        {
            Put(text, ref at, Cracked, 0);
            Put(text, ref at, Cracked == 1 ? " part cracked: it tears off sooner."u8 : " parts cracked: they work worse and tear off sooner."u8);
            if (Leaking > 0)
            {
                Put(text, ref at, " Fuel leaks at "u8);
                Put(text, ref at, Leaking, Leaking < 10 ? 2 : 1);
                Put(text, ref at, " kg/s."u8);
            }
        }

        Put(text, ref at, " Click for the damage."u8);
        return text[..at];
    }

    private static void Put(Span<byte> to, ref int at, ReadOnlySpan<byte> words)
    {
        words = words[..Math.Min(words.Length, to.Length - at)];
        words.CopyTo(to[at..]);
        at += words.Length;
    }

    private static void Put(Span<byte> to, ref int at, double figure, int decimals)
    {
        if (Utf8Formatter.TryFormat(figure, to[at..], out var written, new('F', (byte)decimals)))
            at += written;
    }
}
