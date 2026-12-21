using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Ui;
using Prospect.Game.Client;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

/// <summary>Where a console row's details go: measured first, then drawn, from the same lines.</summary>
internal interface IConsoleTipSink
{
    /// <summary>The row's name and its state in a word or a figure, in the state's colour.</summary>
    void Title(ReadOnlySpan<byte> title, ReadOnlySpan<byte> state, uint stateColor);

    /// <summary>One figure: what it is, and its value with its unit.</summary>
    void Line(ReadOnlySpan<byte> label, ReadOnlySpan<byte> value, uint valueColor);

    /// <summary>A sentence across the whole width, for what a figure cannot say.</summary>
    void Note(ReadOnlySpan<byte> text, uint color);
}

/// <summary>
/// The fuel a fuel row tooltip is about: its kind (none for the one cell of a hull with no tank), how many tanks of
/// it the design has and how many of them the hull has lost, and whether its callout is open.
/// </summary>
internal readonly record struct FuelPick(FuelKind Kind, int Tanks, int Lost, bool Open);

/// <summary>
/// The details a pilot console row shows while the pointer is on it: only figures the snapshot publishes for the
/// hull being flown, read again every frame. Nothing here is a forecast; a broken shield's wait is told as the rule
/// it follows, never as a countdown.
/// </summary>
internal static class ConsoleTip
{
    /// <summary>The space inside the box and between a label and its value, in unscaled pixels.</summary>
    public const float Pad = Theme.Space2;
    public const float Gap = Theme.Space3;

    /// <summary>The height of the title line and of every other line, in unscaled pixels.</summary>
    public const float TitleLine = 20f;
    public const float LineHeight = 16f;

    /// <summary>Writes a row's details into <paramref name="sink"/>.</summary>
    public static void Write<T>(ref T sink, ConsoleBar bar, in HullView own, in FlightParams flight, in FuelPick fuel = default)
        where T : struct, IConsoleTipSink
    {
        switch (bar)
        {
            case ConsoleBar.Shield:
                Shield(ref sink, own, flight);
                break;
            case ConsoleBar.Hull:
                Hull(ref sink, own, flight);
                break;
            case ConsoleBar.Energy:
                Energy(ref sink, own, flight);
                break;
            case ConsoleBar.Heat:
                Heat(ref sink, own, flight);
                break;
            case ConsoleBar.Fuel:
                Fuel(ref sink, own.Fuel, fuel);
                break;
        }
    }

    /// <summary>The box a row's details need at <paramref name="scale"/>.</summary>
    public static float2 Measure(ImFontPtr mono, ImFontPtr sans, float scale, ConsoleBar bar, in HullView own, in FlightParams flight, in FuelPick fuel = default)
    {
        var measure = new Measurer(mono, sans);
        Write(ref measure, bar, own, flight, fuel);
        return measure.Size(scale);
    }

    /// <summary>Draws a row's details in <paramref name="rect"/>, as <see cref="Measure"/> sized them.</summary>
    public static void Draw(ImDrawListPtr draw, ImFontPtr mono, ImFontPtr sans, float scale, in HudRect rect, uint tone, ConsoleBar bar, in HullView own, in FlightParams flight, in FuelPick fuel = default)
    {
        var min = new float2(rect.Left, rect.Top);
        var max = new float2(rect.Right, rect.Bottom);
        Hud.Plate(draw, min, max, tone, true);
        draw.PushClipRect(min, max, true);
        var painter = new Painter(draw, mono, sans, scale, min, max.X);
        Write(ref painter, bar, own, flight, fuel);
        draw.PopClipRect();
    }

    private static void Shield<T>(ref T sink, in HullView own, in FlightParams flight)
        where T : struct, IConsoleTipSink
    {
        var capacity = flight.ShieldCapacity;
        if (!(capacity > 0f) || !float.IsFinite(capacity))
        {
            sink.Title("SHIELD"u8, "NONE"u8, Theme.TextMute);
            sink.Note("NO SHIELD EMITTER ON THIS HULL"u8, Theme.TextDim);
            return;
        }

        var mark = FlightConsole.RestartMark(flight);
        var thousands = FlightConsole.Thousands(capacity);
        if (own.ShieldOffline)
        {
            // Offline, the stored charge is building back but takes no hits: say so, and what brings it back.
            sink.Title("SHIELD"u8, "OFFLINE"u8, Theme.Bad);
            sink.Line("STORED"u8, ScreenHost.Points(own.Shield, capacity), Theme.Text);
            if (mark > 0f)
            {
                var threshold = capacity * mark;
                sink.Line("RESTARTS AT"u8, thousands ? Kit.F($"{threshold / 1000f:0}k ({mark * 100f:0} %)") : Kit.F($"{threshold:0} ({mark * 100f:0} %)"), Theme.Text);
                sink.Line("PROGRESS"u8, Kit.F($"{FlightConsole.RestartProgress(own.Shield, flight) * 100f:0} %"), Theme.Text);
            }

            sink.Line("RECHARGE"u8, Kit.F($"{flight.ShieldRecharge:0.#} /S"), Theme.Text);
            sink.Line("DELAY"u8, Kit.F($"{flight.ShieldDelay:0.#} S AFTER DAMAGE"), Theme.Text);
            sink.Line("RESTART DRAW"u8, Power(flight.ShieldRestartPower), FlightConsole.DrawColor);
            if (Starved(own, flight))
                sink.Note("BATTERY EMPTY: CHARGING ON SPARE POWER ONLY"u8, Theme.Bad);
            sink.Note("NO PROTECTION UNTIL IT RESTARTS"u8, Theme.Bad);
            return;
        }

        sink.Title("SHIELD"u8, "ONLINE"u8, Theme.Info);
        sink.Line("CHARGE"u8, ScreenHost.Points(own.Shield, capacity), Theme.Text);
        sink.Line("RECHARGE"u8, Kit.F($"{flight.ShieldRecharge:0.#} /S"), Theme.Text);
        sink.Line("DELAY"u8, Kit.F($"{flight.ShieldDelay:0.#} S AFTER DAMAGE"), Theme.Text);
        sink.Line("CHARGING DRAW"u8, Power(flight.ShieldPower), FlightConsole.DrawColor);
        if (mark > 0f)
            sink.Line("IF BROKEN"u8, Kit.F($"RESTARTS AT {mark * 100f:0} %"), Theme.TextDim);
        if (Starved(own, flight))
            sink.Note("BATTERY EMPTY: CHARGING ON SPARE POWER ONLY"u8, Theme.Bad);
    }

    private static void Hull<T>(ref T sink, in HullView own, in FlightParams flight)
        where T : struct, IConsoleTipSink
    {
        var hull = FlightConsole.Fraction(own.Hull, flight.HullPoints);
        sink.Title("HULL"u8, Kit.F($"{hull * 100f:0} %"), hull < 0.3f ? Theme.Bad : Theme.Good);
        sink.Line("POINTS"u8, ScreenHost.Points(own.Hull, flight.HullPoints), Theme.Text);
        sink.Line("MASS"u8, Kit.F($"{FlightConsole.Shown(flight.Mass, float.MaxValue):0} T"), Theme.Text);
        if (flight.CollisionSafeSpeed > 0f)
            sink.Line("SAFE IMPACT"u8, Kit.F($"BELOW {flight.CollisionSafeSpeed:0} M/S"), Theme.Text);
    }

    /// <summary>
    /// The tooltip's accent for one fuel's cell: the warning colour when that fuel is low or empty, its own colour
    /// otherwise, and the accent for the cell of a hull with no tank.
    /// </summary>
    public static uint FuelTone(in FuelFlow fuel, FuelKind kind) =>
        kind == FuelKind.None ? Theme.Accent : ConsoleFuel.Color(fuel, kind);

    /// <summary>
    /// One fuel's details: what its tanks hold out of what they can hold, what a cracked tank leaks, the flow, how long it lasts at this rate,
    /// and its tanks, with those lost, and what a click does. Only that fuel: each fuel has its own cell.
    /// </summary>
    private static void Fuel<T>(ref T sink, in FuelFlow fuel, in FuelPick pick)
        where T : struct, IConsoleTipSink
    {
        var kind = pick.Kind;
        var level = kind == FuelKind.None ? FuelLevel.None : ConsoleFuel.Level(fuel, kind);
        if (level == FuelLevel.None)
        {
            sink.Title("FUEL"u8, "NONE"u8, Theme.TextMute);
            sink.Note("NO FUEL TANK ON THIS HULL"u8, Theme.TextDim);
            return;
        }

        sink.Title(ConsoleFuel.FullName(kind), level == FuelLevel.Empty ? "EMPTY"u8 : level == FuelLevel.Low ? "LOW"u8 : "OK"u8, level >= FuelLevel.Low ? Theme.Bad : PowerReadout.Current.FuelRgb(kind));
        var capacity = ConsoleFuel.Capacity(fuel, kind);
        var amount = ConsoleFuel.Amount(fuel, kind);
        var flow = ConsoleFuel.Flow(fuel, kind);
        sink.Line("STORED"u8, ConsoleFuel.Stored(amount, capacity), level >= FuelLevel.Low ? Theme.Bad : Theme.Text);
        if (ConsoleFuel.Leak(fuel, kind) is > 0f and var leak)
            sink.Line("CRACKED TANK LEAKS"u8, Kit.F($"{leak:0.0#} KG/S"), Theme.Bad);
        sink.Line("FLOW"u8, ConsoleFuel.FlowText(flow), flow < 0f ? FlightConsole.DrawColor : flow > 0f ? FlightConsole.ChargeColor : Theme.TextMute);
        sink.Line("LEFT AT THIS RATE"u8, ConsoleFuel.MinutesText(ConsoleFuel.MinutesLeft(fuel, kind)), Theme.Text);
        if (pick.Lost > 0)
            sink.Line("TANKS"u8, Kit.F($"{pick.Tanks - pick.Lost} OF {pick.Tanks}, {pick.Lost} LOST"), Theme.Bad);
        else
            sink.Line("TANKS"u8, Kit.F($"{pick.Tanks}"), Theme.Text);
        sink.Note(pick.Open ? "CLICK TO HIDE THE TANKS"u8 : "CLICK TO SHOW THE TANKS"u8, Theme.TextDim);
    }

    private static void Energy<T>(ref T sink, in HullView own, in FlightParams flight)
        where T : struct, IConsoleTipSink
    {
        if (!(flight.EnergyStorage > 0f))
        {
            sink.Title("ENERGY"u8, "NONE"u8, Theme.TextMute);
            sink.Note("NO BATTERY ON THIS HULL"u8, Theme.TextDim);
            sink.Line("GENERATION"u8, Power(flight.PowerGenerated), Theme.Text);
            return;
        }

        var energy = FlightConsole.Fraction(own.Energy, flight.EnergyStorage);
        sink.Title("ENERGY"u8, Kit.F($"{energy * 100f:0} %"), energy < 0.15f ? Theme.Bad : Theme.Accent);
        sink.Line("STORED"u8, ScreenHost.Energy(own.Energy, flight.EnergyStorage), Theme.Text);

        // What the battery itself is doing, measured: zero while it is full or empty whatever the hull draws.
        var rate = float.IsFinite(own.EnergyRate) ? own.EnergyRate : 0f;
        if (MathF.Abs(rate) < FlightConsole.SteadyRate)
            sink.Line("BATTERY"u8, energy >= 1f ? "FULL"u8 : energy <= 0f ? "EMPTY"u8 : "STEADY"u8, Theme.TextMute);
        else
            sink.Line("BATTERY"u8, Power(rate, true), rate < 0f ? FlightConsole.DrawColor : FlightConsole.ChargeColor);

        // Where the power goes: the simulation's own split of this tick, the same one the net figure sums.
        var flow = own.Power;
        sink.Line("GENERATION"u8, Power(flight.PowerGenerated), Theme.Text);
        sink.Line("IDLE DRAW"u8, Draw(flow.Idle), DrawTone(flow.Idle));
        sink.Line(own.Boosting ? "BOOST DRAW"u8 : "THRUST DRAW"u8, Draw(flow.Thrust), DrawTone(flow.Thrust));
        if (flight.ShieldCapacity > 0f)
            sink.Line(own.ShieldOffline ? "SHIELD RESTART"u8 : "SHIELD RECHARGE"u8, Draw(flow.Shield), DrawTone(flow.Shield));
        // Only while a scan takes power: the module draw is zero the rest of the time, whatever is fitted.
        if (flow.Tractor >= FlightConsole.SteadyRate)
            sink.Line("TRACTORS"u8, Draw(flow.Tractor), DrawTone(flow.Tractor));
        if (flow.Laser >= FlightConsole.SteadyRate)
            sink.Line("LASERS"u8, Draw(flow.Laser), DrawTone(flow.Laser));
        if (flow.Modules >= FlightConsole.SteadyRate)
            sink.Line("MODULES"u8, Draw(flow.Modules), DrawTone(flow.Modules));
        if (flow.Ftl > 0f || flight.FtlPower > 0f)
            sink.Line("JUMP DRIVE"u8, Draw(flow.Ftl), DrawTone(flow.Ftl));
        var net = FlightConsole.NetPower(own);
        if (MathF.Abs(net) < FlightConsole.SteadyRate)
            sink.Line("NET FLOW"u8, "STEADY"u8, Theme.TextMute);
        else
            sink.Line("NET FLOW"u8, Power(net, true), net < 0f ? FlightConsole.DrawColor : FlightConsole.ChargeColor);
        sink.Line("BOOST FLOOR"u8, FlightConsole.Thousands(flight.EnergyStorage) ? Kit.F($"{flight.BoostEnergyFloor / 1000f:0.0} GJ") : Kit.F($"{flight.BoostEnergyFloor:0} MJ"), Theme.Text);
        if (energy >= 1f && net >= FlightConsole.SteadyRate)
            sink.Note("BATTERY FULL: SPARE POWER IS NOT STORED"u8, Theme.TextDim);
    }

    private static void Heat<T>(ref T sink, in HullView own, in FlightParams flight)
        where T : struct, IConsoleTipSink
    {
        var heat = FlightConsole.Fraction(own.Heat, 1f);
        var starved = FlightConsole.BoostStarved(own, flight);
        ReadOnlySpan<byte> state = own.Boosting ? "BOOSTING"u8 : own.BoostLocked ? "OVERHEATED"u8 : starved ? "NO ENERGY"u8 : "READY"u8;
        var stateColor = own.Boosting ? Theme.Accent : own.BoostLocked || starved ? Theme.Bad : Theme.Good;
        sink.Title("BOOST HEAT"u8, state, stateColor);
        sink.Line("HEAT"u8, Kit.F($"{heat * 100f:0} %"), FlightConsole.HeatColor(heat));
        if (own.BoostLocked)
            sink.Line("UNLOCKS AT"u8, Kit.F($"{FlightModel.BoostUnlockHeat * 100f:0} %"), Theme.Text);
        else if (starved)
            sink.Line("NEEDS STORED"u8, FlightConsole.Thousands(flight.EnergyStorage) ? Kit.F($"{flight.BoostEnergyFloor / 1000f:0.0} GJ") : Kit.F($"{flight.BoostEnergyFloor:0} MJ"), Theme.Text);
        // Inside a cold cloud the drive heats slower and cools faster: the rates shown are the ones that apply there.
        var cold = (own.Environment & HullEnvironment.InColdCloud) != 0 && flight.ColdCooling > 0f;
        sink.Line("HEATING"u8, Kit.F($"{flight.HeatRate * (cold ? flight.ColdHeating : 1f) * 100f:0.#} %/S"), cold ? ColdColor : Theme.Text);
        sink.Line("COOLING"u8, Kit.F($"{flight.CoolRate * (cold ? flight.ColdCooling : 1f) * 100f:0.#} %/S"), cold ? ColdColor : Theme.Text);
        sink.Line("BOOST DRAW"u8, Power(flight.ThrustPower * flight.BoostPowerMultiplier), FlightConsole.DrawColor);
        if (cold)
            sink.Note(Kit.F($"COLD CLOUD: COOLING \u00d7{flight.ColdCooling:0.#}"), ColdColor);
    }

    /// <summary>The colour of what a cold cloud changes.</summary>
    private const uint ColdColor = 0x8FDCFF;

    /// <summary>True when an unfilled shield cannot charge because the battery is flat.</summary>
    private static bool Starved(in HullView own, in FlightParams flight) => own.Energy <= 0f && own.Shield < flight.ShieldCapacity;

    /// <summary>Megawatts, or gigawatts for the largest figures; signed when it is a flow.</summary>
    private static ReadOnlySpan<byte> Power(float megawatts, bool signed = false)
    {
        var shown = float.IsFinite(megawatts) ? megawatts : 0f;
        if (MathF.Abs(shown) >= 1000f)
            return signed ? Kit.F($"{shown / 1000f:+0.0;-0.0} GW") : Kit.F($"{shown / 1000f:0.0} GW");
        return signed ? Kit.F($"{shown:+0.0;-0.0} MW") : Kit.F($"{shown:0.#} MW");
    }

    /// <summary>A draw in megawatts, as the size of what is taken.</summary>
    private static ReadOnlySpan<byte> Draw(float megawatts) => Power(float.IsFinite(megawatts) ? Math.Max(0f, megawatts) : 0f);

    /// <summary>A draw in the draw colour while it is taking power, muted while it is not.</summary>
    private static uint DrawTone(float megawatts) => megawatts >= FlightConsole.SteadyRate ? FlightConsole.DrawColor : Theme.TextMute;

    /// <summary>Takes the widest of each kind of line, to size the box.</summary>
    private struct Measurer(ImFontPtr mono, ImFontPtr sans) : IConsoleTipSink
    {
        private float _title;
        private float _label;
        private float _value;
        private float _note;
        private int _lines;

        public void Title(ReadOnlySpan<byte> title, ReadOnlySpan<byte> state, uint stateColor) =>
            _title = Kit.Measure(sans, Theme.FontSmall, title).X + Kit.Measure(sans, Theme.FontCaption, state).X;

        public void Line(ReadOnlySpan<byte> label, ReadOnlySpan<byte> value, uint valueColor)
        {
            _label = Math.Max(_label, Kit.Measure(sans, Theme.FontCaption, label).X);
            _value = Math.Max(_value, Kit.Measure(mono, Theme.FontCaption, value).X);
            _lines++;
        }

        public void Note(ReadOnlySpan<byte> text, uint color)
        {
            _note = Math.Max(_note, Kit.Measure(sans, Theme.FontCaption, text).X);
            _lines++;
        }

        public readonly float2 Size(float scale)
        {
            float Px(float design) => MathF.Round(design * scale);
            var inner = Math.Max(Math.Max(_title, _label + _value) + Px(Gap), _note);
            return new float2(MathF.Ceiling(inner) + 2 * Px(Pad), 2 * Px(Pad) + Px(TitleLine) + _lines * Px(LineHeight));
        }
    }

    /// <summary>Draws the lines down the box: labels at the left, values and the title's state at the right.</summary>
    private struct Painter(ImDrawListPtr draw, ImFontPtr mono, ImFontPtr sans, float scale, float2 min, float right) : IConsoleTipSink
    {
        private float _y = min.Y + MathF.Round(Pad * scale);
        private readonly float _left = min.X + MathF.Round(Pad * scale);
        private readonly float _right = right - MathF.Round(Pad * scale);

        public void Title(ReadOnlySpan<byte> title, ReadOnlySpan<byte> state, uint stateColor)
        {
            Kit.Text(draw, sans, Theme.FontSmall, new float2(_left, _y), Theme.Text, title);
            var size = Kit.Measure(sans, Theme.FontCaption, state);
            Kit.Text(draw, sans, Theme.FontCaption, new float2(_right - size.X, _y + MathF.Round(2 * scale)), stateColor, state);
            _y += MathF.Round(TitleLine * scale);
        }

        public void Line(ReadOnlySpan<byte> label, ReadOnlySpan<byte> value, uint valueColor)
        {
            Kit.Text(draw, sans, Theme.FontCaption, new float2(_left, _y), Theme.TextDim, label);
            var size = Kit.Measure(mono, Theme.FontCaption, value);
            Kit.Text(draw, mono, Theme.FontCaption, new float2(_right - size.X, _y), valueColor, value);
            _y += MathF.Round(LineHeight * scale);
        }

        public void Note(ReadOnlySpan<byte> text, uint color)
        {
            Kit.Text(draw, sans, Theme.FontCaption, new float2(_left, _y), color, text);
            _y += MathF.Round(LineHeight * scale);
        }
    }
}
