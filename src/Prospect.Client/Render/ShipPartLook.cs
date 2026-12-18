using System.Collections.Immutable;
using System.Text.Json;
using Prospect.Engine.IO;

namespace Prospect.Client.Render;

/// <summary>
/// How the industrial ship parts are drawn, from <c>content/visuals/ship_parts.json</c>
/// (<see cref="PropulsionModels.BuildShipPart"/>). Every length is a share of the half width of the part's size class
/// unless its summary says otherwise, so one entry fits every class. Colours are linear RGB from 0 to 1, as
/// <c>mesh.vert</c> reads them; a shade is bare metal from 0 (black) to 1.
/// </summary>
internal sealed class ShipPartLook
{
    private static ShipPartLook? _current;

    /// <summary>
    /// The part roles <see cref="PropulsionModels.BuildShipPart"/> has a model for, in sheet order. Kept here, off the
    /// draw path, rather than as a static field of <see cref="PropulsionModels"/>, whose first read would set that type up.
    /// </summary>
    public static readonly ImmutableArray<string> Roles = [
        "reactor", "battery", "gyro", "shield", "ftl",
        "engine", "tank", "thruster", "serviceBay", "tailCap",
        "cockpit", "fuselage", "adapter", "truss", "oreBin",
        "cargoRack", "droneBay", "oreHopper", "tractorBeam", "miningLaser",
        "gasScanner", "asteroidScanner", "asteroidLocator", "advancedLocator", "sensorMast"
    ];

    /// <summary>How far the corners of the joining outline are cut: a chamfered square, the family's cross-section.</summary>
    public float Chamfer { get; set; } = 0.3f;

    /// <summary>The length of the flange at every joining face: the full outline of the class, a plate others meet flush.</summary>
    public float Flange { get; set; } = 0.08f;

    /// <summary>How far a body sits inside its class's outline, so the flanges at its ends read as rings.</summary>
    public float Inset { get; set; } = 0.05f;

    /// <summary>The gap between two panels, where the darker body under them shows.</summary>
    public float Seam { get; set; } = 0.03f;

    /// <summary>How far a panel stands off the body.</summary>
    public float PanelLift { get; set; } = 0.016f;

    /// <summary>The bevel round a panel's top.</summary>
    public float PanelBevel { get; set; } = 0.018f;

    /// <summary>Bolt heads on the back of a flange, per face of its outline (0 for none).</summary>
    public int BoltsPerFace { get; set; } = 3;

    /// <summary>The most a detail may reach past the part's hidden boxes; structure never does.</summary>
    public float DetailMargin { get; set; } = 0.12f;

    /// <summary>Hull panels.</summary>
    public float[] Hull { get; set; } = [0.25f, 0.25f, 0.24f];

    /// <summary>The contrasting paint on the frames, rails and mountings.</summary>
    public float[] HullAlt { get; set; } = [0.4f, 0.385f, 0.35f];

    /// <summary>The body under the panels, interiors, chins and frames' dark parts.</summary>
    public float[] Dark { get; set; } = [0.05f, 0.055f, 0.065f];

    /// <summary>The shade of bare structural metal: trusses, flanges, clamps, bells.</summary>
    public float Frame { get; set; } = 0.3f;

    /// <summary>Hazard paint, and the bands of the ID stripe.</summary>
    public float[] Accent { get; set; } = [0.8f, 0.24f, 0.02f];

    /// <summary>The dark between the hazard stripes.</summary>
    public float[] Stripe { get; set; } = [0.035f, 0.035f, 0.04f];

    /// <summary>The shade of window glass.</summary>
    public float Glass { get; set; } = 0.035f;

    /// <summary>The paint of a tank's vessels.</summary>
    public float[] Tank { get; set; } = [0.66f, 0.63f, 0.56f];

    /// <summary>Safety paint on vessel shoulders and alternate straps.</summary>
    public float[] TankBand { get; set; } = [0.8f, 0.24f, 0.02f];

    /// <summary>Lights: the port and starboard running lights, lamps, the cockpit's lit strip, an engine's throat.</summary>
    public float[] NavPort { get; set; } = [1f, 0.06f, 0.03f];

    /// <summary>See <see cref="NavPort"/>.</summary>
    public float[] NavStarboard { get; set; } = [0.06f, 0.9f, 0.25f];

    /// <summary>See <see cref="NavPort"/>.</summary>
    public float[] Lamp { get; set; } = [1f, 0.6f, 0.18f];

    /// <summary>See <see cref="NavPort"/>.</summary>
    public float[] Window { get; set; } = [0.3f, 0.7f, 1f];

    /// <summary>See <see cref="NavPort"/>.</summary>
    public float[] Throat { get; set; } = [1f, 0.5f, 0.16f];

    /// <summary>The fraction of the cabin behind the glazing.</summary>
    public float Canopy { get; set; } = 0.42f;

    /// <summary>The fraction of the nose ahead of the windscreen sill.</summary>
    public float Nose { get; set; } = 0.62f;

    /// <summary>A main engine's bell: its exit radius (with its wall, within the bell's box), and its throat in exit radii.</summary>
    public float BellExit { get; set; } = 0.86f;

    /// <summary>See <see cref="BellExit"/>.</summary>
    public float BellThroat { get; set; } = 0.38f;

    /// <summary>How fast the bell opens: 1 a straight cone, above 1 quickly from the throat.</summary>
    public float BellCurve { get; set; } = 1.9f;

    /// <summary>Facets round the bell, and rings along it.</summary>
    public int BellSides { get; set; } = 20;

    /// <summary>See <see cref="BellSides"/>.</summary>
    public int BellRings { get; set; } = 6;

    /// <summary>The thickness of the bell's wall.</summary>
    public float BellWall { get; set; } = 0.035f;

    /// <summary>The share of the bell's length from its throat that is lit.</summary>
    public float GlowReach { get; set; } = 0.3f;

    /// <summary>Width of the luminous cooling slot as a fraction of the penultimate bell ring.</summary>
    public float CoolingSlot { get; set; } = .28f;

    /// <summary>The radius of the ring the bell hangs from.</summary>
    public float Collar { get; set; } = 0.48f;

    /// <summary>A truss's corner members, its braces, how far out its corners stand and its central conduit's pipes.</summary>
    public float Longeron { get; set; } = 0.06f;

    /// <summary>See <see cref="Longeron"/>.</summary>
    public float Brace { get; set; } = 0.032f;

    /// <summary>See <see cref="Longeron"/>.</summary>
    public float FrameAt { get; set; } = 0.64f;

    /// <summary>See <see cref="Longeron"/>.</summary>
    public float Conduit { get; set; } = 0.07f;

    /// <summary>A tank vessel's radius, as a share of its cell of the cross-section.</summary>
    public float Vessel { get; set; } = 0.8f;

    /// <summary>Vessels across a tank of each size class: 1 is one vessel, 2 a cluster of two by two.</summary>
    public Dictionary<string, int> TankAcross { get; set; } = new() { ["S"] = 1, ["M"] = 2 };

    /// <summary>Clamp bands round each vessel for every step of the tank's length (pairs of contrasting colours), and their width in cell radii.</summary>
    public int BandsPerStep { get; set; } = 2;

    /// <summary>See <see cref="BandsPerStep"/>.</summary>
    public float Band { get; set; } = 0.05f;

    /// <summary>A thruster block's head, as a share of its box's half width, and each nozzle's exit radius, as a share of the same.</summary>
    public float ThrusterBody { get; set; } = 0.58f;

    /// <summary>See <see cref="ThrusterBody"/>.</summary>
    public float ThrusterNozzle { get; set; } = 0.2f;

    /// <summary>
    /// The plumes a part ship's nozzles fire, by name in <c>propulsion.json</c>'s <c>plumes</c>: a main engine's bell
    /// and a thruster block's nozzles.
    /// </summary>
    public string EnginePlume { get; set; } = "engine";

    /// <summary>See <see cref="EnginePlume"/>.</summary>
    public string ThrusterPlume { get; set; } = "hot";

    /// <summary>A thruster block's nozzle that fires along the block's own axis is this many times as wide as those on its sides.</summary>
    public float ThrusterAxialNozzle { get; set; } = 1.6f;

    /// <summary>The thickness of a service bay's walls.</summary>
    public float BayWall { get; set; } = 0.07f;

    // Repeated details on the five module heads, independent of the cradle and its mounting footprint.
    public int ReactorFins { get; set; } = 8;
    public int BatteryCells { get; set; } = 3;
    public int WheelSpokes { get; set; } = 6;
    public int ShieldPetals { get; set; } = 8;
    public int DriveCoils { get; set; } = 3;

    // Editor colours are linear. Marker radii and stroke are design pixels. The capture gap is in metres.
    public float[] Selected { get; set; } = [0.015f, 0.28f, 1f];
    public float[] Hovered { get; set; } = [1f, 0.48f, 0.01f];
    public float[] Ghost { get; set; } = [0.015f, 1f, 0.32f];
    public float[] Refused { get; set; } = [1f, 0.015f, 0.065f];
    public float TintGain { get; set; } = 6f;
    public float[] Node { get; set; } = [0.05f, 0.74f, 1f];
    public float[] Surface { get; set; } = [0.22f, 1f, 0.72f];
    public float[] Slot { get; set; } = [0.72f, 0.42f, 1f];
    public float[] Snap { get; set; } = [1f, 0.83f, 0.08f];
    public float[] Mass { get; set; } = [1f, 0.72f, 0.02f];
    public float[] Ink { get; set; } = [0.005f, 0.009f, 0.02f];
    public float MarkRadius { get; set; } = 15f;
    public float SnapRadius { get; set; } = 22f;
    public float MassRadius { get; set; } = 17f;
    public float LineWidth { get; set; } = 2f;
    public float GhostGap { get; set; } = 1.15f;

    internal PropulsionLook Instruments { get; } = PropulsionLook.Shared;

    public int RackRollers { get; set; } = 4;
    public int MastTines { get; set; } = 3;
    public float TurretSeatWidth { get; set; } = .82f;
    public float[] IntakeLight { get; set; } = [1, .38f, .015f];

    /// <summary>The shipped file, read once.</summary>
    public static ShipPartLook Current => _current ??= Load(AppPaths.Content("visuals", "ship_parts.json"));

    /// <summary>Reads and validates a look file; throws <see cref="InvalidDataException"/> when a figure is out of range.</summary>
    public static ShipPartLook Load(string path)
    {
        ShipPartLook? value;
        try
        {
            value = JsonSerializer.Deserialize<ShipPartLook>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("ship_parts.json: " + e.Message, e);
        }
        if (value is null)
            throw new InvalidDataException("ship_parts.json is empty.");
        value.Validate();
        return value;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> unless every figure is sensible.</summary>
    public void Validate()
    {
        static bool Within(float v, float low, float high) => float.IsFinite(v) && v >= low && v <= high;
        static bool Colour(float[]? c) => c is { Length: 3 } && c.All(v => Within(v, 0f, 1f));
        if (!(Colour(Selected) && Colour(Hovered) && Colour(Ghost) && Colour(Refused) && Colour(Node) && Colour(Surface)
            && Colour(Slot) && Colour(Snap) && Colour(Mass) && Colour(Ink) && Within(TintGain, 1, 20) && Within(MarkRadius, 6, 32)
            && Within(SnapRadius, MarkRadius, 48) && Within(MassRadius, 6, 48) && Within(LineWidth, 1, MarkRadius / 2) && Within(GhostGap, 0, 5)))
            throw new InvalidDataException("ship_parts.json: invalid editor colour or marker size.");
        if (!(Within(Chamfer, 0f, 0.5f) && Within(Flange, 0.02f, 0.3f) && Within(Inset, 0.01f, 0.15f) && Within(Seam, 0.005f, 0.1f)
            && Within(PanelLift, 0.002f, 0.6f * Inset) && Within(PanelBevel, 0f, 0.05f) && BoltsPerFace is >= 0 and <= 6
            && Within(DetailMargin, 0f, 0.3f)))
            throw new InvalidDataException("ship_parts.json: an outline, flange or panel figure is out of range (a panel must stay inside the flange).");
        if (!(Colour(Hull) && Colour(HullAlt) && Colour(Dark) && Colour(Accent) && Colour(Stripe) && Colour(Tank) && Colour(TankBand)
            && Colour(NavPort) && Colour(NavStarboard) && Colour(Lamp) && Colour(Window) && Colour(Throat)
            && Within(Frame, 0f, 0.95f) && Within(Glass, 0f, 0.95f)))
            throw new InvalidDataException("ship_parts.json: a colour must be three linear values from 0 to 1, a shade 0 to 0.95.");
        if (!(Within(Canopy, 0.1f, 0.8f) && Within(Nose, 0.2f, 0.9f)))
            throw new InvalidDataException("ship_parts.json: canopy and nose must be shares from 0.1 to 0.9.");
        if (!(Within(BellExit, 0.3f, 0.95f) && Within(BellWall, 0.005f, 0.1f) && BellExit + BellWall <= 0.95f
            && Within(BellThroat, 0.15f, 0.8f) && Within(BellCurve, 1f, 4f) && BellSides is >= 8 and <= 48 && BellRings is >= 1 and <= 16
            && Within(CoolingSlot, .05f, .8f) && Within(GlowReach, 0.05f, 0.9f) && Within(Collar, BellExit * BellThroat, 0.8f)))
            throw new InvalidDataException("ship_parts.json: a bell figure is out of range (the bell and its wall must fit its box, the collar must hold the throat).");
        if (!(Within(Longeron, 0.01f, 0.15f) && Within(Brace, 0.005f, Longeron) && Within(FrameAt, 0.3f, 0.8f) && Within(Conduit, 0.01f, 0.2f)))
            throw new InvalidDataException("ship_parts.json: a truss figure is out of range (a brace is never thicker than a longeron).");
        if (!(Within(Vessel, 0.4f, 0.9f) && TankAcross is { Count: > 0 } && TankAcross.Values.All(n => n is >= 1 and <= 3)
            && BandsPerStep is 0 or 2 or 4 && Within(Band, 0.01f, 0.2f)))
            throw new InvalidDataException("ship_parts.json: a tank figure is out of range (one to three vessels across, at most four bands a step).");
        if (!(Within(ThrusterBody, 0.3f, 0.8f) && Within(ThrusterNozzle, 0.05f, 0.4f) && ThrusterBody + 2f * ThrusterNozzle <= 1.4f
            && Within(BayWall, 0.02f, 0.2f)))
            throw new InvalidDataException("ship_parts.json: a thruster or bay figure is out of range.");
        if (string.IsNullOrWhiteSpace(EnginePlume) || string.IsNullOrWhiteSpace(ThrusterPlume) || !Within(ThrusterAxialNozzle, 1f, 3f))
            throw new InvalidDataException("ship_parts.json: enginePlume and thrusterPlume name plumes of propulsion.json, and thrusterAxialNozzle is 1 to 3.");
        if (RackRollers is < 2 or > 6 || MastTines is < 2 or > 5 || !Within(TurretSeatWidth, .78f, .85f) || !Colour(IntakeLight))
            throw new InvalidDataException("ship_parts.json: invalid roller count, mast, turret seat or intake light.");
        if (ReactorFins is < 6 or > 12 || BatteryCells is < 2 or > 4 || WheelSpokes is < 3 or > 8
            || ShieldPetals is < 6 or > 12 || DriveCoils is < 2 or > 4)
            throw new InvalidDataException("ship_parts.json: a module detail count is out of range.");
    }
}
