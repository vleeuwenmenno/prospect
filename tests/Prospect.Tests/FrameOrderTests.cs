using System.Numerics;
using System.Reflection;
using System.Text;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.FreeType;
using Brutal.Numerics;
using Prospect.Client.Input;
using Prospect.Client.Screens;
using Prospect.Client.Settings;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Engine.IO;
using Prospect.Engine.Jobs;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The client's frame as <c>App.Run</c> orders it, headless: window events polled into the real
/// <see cref="InputDevices"/> and, through <see cref="UiPointerInput"/>, into a real Dear ImGui context as
/// <c>UiPlatform</c> feeds it; then <see cref="PointerRouter.Update"/> (capture, quarantine, interface frame,
/// ownership), the real <see cref="WorldView"/> reading the mouse, and an interface window drawn after it, as the
/// quick buttons are. A poll can hold several events at once, as GLFW delivers them. No window, no GPU: the world
/// view never touches its renderer while updating. Dear ImGui keeps one global context, so every test that needs
/// it lives in this class, whose tests run one at a time.
/// </summary>
public sealed class FrameOrderTests : IDisposable
{
    [Fact]
    public void EditorRailAndButtonLayoutAllocateNothing()
    {
        _ui.NewFrame();
        try
        {
            var draw = ImGui.GetForegroundDrawList();
            for (var icon = EditorIcon.Grid; icon <= EditorIcon.Radar; icon++)
            {
                EditorIcons.Draw(draw, icon, new float2(50, 50), 10, Kit.Color(Theme.Text), 1);
                var allocation = new AllocationProbe();
                while (allocation.Measuring())
                    EditorIcons.Draw(draw, icon, new float2(50, 50), 10, Kit.Color(Theme.Text), 1);
                Assert.Equal(0, allocation.Bytes);
            }

            var expected = EditorLayout.ButtonsWidth(1) + EditorLayout.DesignButtonWidths[0];
            var width = 0f;
            var layoutAllocation = new AllocationProbe();
            while (layoutAllocation.Measuring())
                width = EditorLayout.ButtonsWidth(1) + EditorLayout.DesignButtonWidths[0];
            Assert.Equal(expected, width);
            Assert.Equal(0, layoutAllocation.Bytes);
        }
        finally
        {
            ImGui.Render();
        }
    }

    private static readonly float2 Screen = new(1280, 720);
    private static readonly float2 ButtonMin = new(1100, 20);
    private static readonly float2 ButtonSize = new(150, 32);
    private static readonly float2 OverButton = new(1175, 36);
    private static readonly float2 EmptySpace = new(90, 660);

    /// <summary>Dear ImGui as <c>UiContext</c> drives it, minus fonts and rendering.</summary>
    private sealed class HeadlessInterface(InputDevices devices) : IInterfacePointer
    {
        public bool Captured;
        public float2 Cursor;

        public void SetPointerCaptured(bool captured)
        {
            Captured = captured;
            UiPointerInput.Captured(ImGui.GetIO(), captured, Cursor);
            if (!captured)
                devices.PlacePointer(Cursor);
        }

        public void NewFrame()
        {
            var io = ImGui.GetIO();
            io.DisplaySize = Screen;
            io.DeltaTime = 1f / 60f;
            ImGui.NewFrame();
        }

        public bool PointerOverInterface => ImGui.GetIO().WantCaptureMouse;
        public bool PointerOverWindow(float2 position) => UiPointerInput.OverWindow(position);
    }

    private readonly ImGuiContextPtr _context;
    private readonly LoopbackLink _link = new();
    private readonly ClientSession _client;
    private readonly ServerHost _server;
    private readonly JobSystem _jobs = new(1, "TestJob");
    private readonly InputDevices _devices = new();
    private readonly HeadlessInterface _ui;
    private readonly PointerRouter _router;
    private readonly WorldView _world;
    private readonly ActionMap _actions;
    private SessionSnapshot _snapshot;
    private int _buttonClicks;
    private long _tick;
    private bool _surfaceOpen;
    private bool _interfaceMode;
    private EditorMenuPanel? _editorMenu;
    private WorkshopMenuPanel? _workshopMenu;

    // The map with its unit list, drawn instead of the quick buttons while set, and what the map took from it.
    private bool _mapShown;
    private readonly MapPointer _map = new();
    private ClientSettings _mapSettings = new();
    private MapPanels _mapPanels;
    private readonly uint[] _units = new uint[64];
    private int _unitCount;
    private int _mapRowLimit = int.MaxValue;
    private int _mapPresses;
    private int _mapReleases;
    private int _mapRightClicks;
    private float _mapWheel;
    private float2 _mapPan;

    // A social window drawn after the world with the production helper, as ScreenHost draws a pinned or open one,
    // and what its title bar did. Full is a surface the player opened; otherwise the pointer decides, as in the game.
    private FloatingWindow? _floating;
    private bool _floatingFull;
    private bool _floatingField;
    private readonly ImInputString _floatingText = new(64);
    private int _floatingCloses;
    private float2 _floatingDisplay = Screen;
    private float _floatingScale = 1f;
    private HudRect _floatingReserved;
    private HudRect _floatingDrawn;
    private CargoHoldView? _cargoPane;
    private float2 _cargoTileClickAt;
    private float2 _cargoJettisonAt;
    private readonly float2[] _cargoTabAt = new float2[OreHoldView.TabCount];
    private static readonly float2 FloatingSize = new(360, 240);
    private static readonly float2 FloatingAt = new(400, 200);

    // The navigation bar over the map, its tab and how often that tab was pressed.
    private bool _barShown;
    private int _barClicks;
    private static readonly float2 BarTabMin = new(48, 0);
    private static readonly float2 BarTabSize = new(80, 28);

    // The sector control at the top left, submitted before the frame's layout as ScreenHost does, in the world and
    // before the map's surface; and whether its key may act this frame (no menu, Controls or workspace).
    private bool _sectorShown;
    private bool _sectorKeyAllowed = true;
    private readonly SectorInfoToggle _sector = new();
    private static readonly float2 OverSector = new(84f, 44f);

    // The exploration map's sector card, layer bar and navigation, as ScreenHost runs them with the production
    // helpers: a fixed card size stands in for the measured one, which needs fonts.
    private bool _exploreMap;
    private readonly MapCardState _card = new();
    private readonly MapNavigation _nav = new();
    private float2 _navCenter;
    private const float NavCell = 44f;
    private static readonly float2 PinnedCardSize = new(340, 320);
    private const int CardRows = 20;
    private bool _cardShown;
    private bool _cardPreview;
    private SectorCoord _cardShownSector;
    private float _cardScroll;
    private int _mapCloses;
    private int _mapPanelSaves;
    private int _cardCloses;
    private MapUnitHover _unitHover = new(0f);

    // The course menu as the map opens it on a right click, and what its rows ordered.
    private static readonly float2 MenuSize = MapCourseMenu.Size(1f);
    private bool _menuOpen;
    private float2 _menuMin;
    private float _menuTime;
    private Double3 _menuTarget;
    private int _menuMoves;

    public FrameOrderTests()
    {
        _context = ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
        // The spacing the game's style uses, so rows sit where the layout puts them.
        ImGui.GetStyle().WindowPadding = float2.Zero;
        ImGui.GetStyle().ItemSpacing = float2.Zero;

        var content = FleetContent.Value;
        _client = new ClientSession(_link.Client, content, "Pilot");
        _server = new ServerHost(new ServerConfig { MaxPlayers = 1, AllowDebugFill = true }, content, [_link.Server]);
        for (var i = 0; i < 10; i++)
        {
            ((ITickHandler)_server).Tick(_tick);
            ((ITickHandler)_client).Tick(_tick++);
        }

        _snapshot = _client.AcquireSnapshot();
        Assert.Equal(SessionState.Active, _snapshot.State);
        Assert.True(_snapshot.OwnHull >= 0);

        var actions = ActionMap.Load(Path.Combine(AppContext.BaseDirectory, "content", "input", "bindings.json"));
        _ui = new HeadlessInterface(_devices);
        _actions = actions;
        _router = new PointerRouter(_devices, actions, _ui);
        _world = new WorldView(_devices, actions, new ClientSettings(), _jobs, null!, content.Designs);
        _mapPanels = new MapPanels(_mapSettings);
        Frame();
        Frame();
    }

    [Fact]
    public void WorkshopOwnsFlightKeysAndCanParkAndRetrieveACard()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(new(400, 120)));
        Assert.False(_router.Captured);
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "thruster"), false);
        Frame(() => Key(GlfwKey.W, true));
        Assert.Equal(w.Look.Turn, w.Draft.HeldAngles.X);
        Frame(() => Key(GlfwKey.W, false));
        Frame(() => Click());
        Assert.False(w.Draft.Holding);
        Assert.Equal(1, w.Draft.LooseCount);
        Frame(() => Click());
        Assert.True(w.Draft.Holding);
        w.Back();
        Assert.Equal(1, w.Draft.LooseCount);
    }

    private void DrawWorkshopCard(PartWorkshop w, PartDefinition part)
    {
        ImGui.SetNextWindowPos(new float2(40, 160));
        ImGui.SetNextWindowSize(new float2(220, 400));
        ImGui.Begin("##reviewpalette"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        w.Palette = new(40, 160, 260, 560);
        ImGui.SetCursorScreenPos(new float2(60, 180));
        bool click = ImGui.InvisibleButton("##part"u8, new float2(180, 60));
        ScreenHost.Card(w, part, click, false);
        ImGui.End();
        EscapeWorkshop(w);
    }

    // As ScreenHost.DrawWorkshop reads Escape, after the panels.
    private void EscapeWorkshop(PartWorkshop w)
    {
        if (_actions.Pressed(_devices, InputAction.Pause, true)) w.Escape(ImGui.GetIO().WantTextInput);
    }

    private void Tap(GlfwKey key, GlfwKey with = GlfwKey.Unknown)
    {
        Frame(() =>
        {
            if (with != GlfwKey.Unknown) Key(with, true);
            Key(key, true);
        });
        Frame(() =>
        {
            Key(key, false);
            if (with != GlfwKey.Unknown) Key(with, false);
        });
    }

    [Theory]
    [InlineData("escape")]
    [InlineData("delete")]
    [InlineData("undo")]
    [InlineData("right")]
    public void WorkshopCancellingACardDragSticks(string how)
    {
        var w = _world.OpenWorkshop();
        var thruster = w.Catalog.Parts.ToArray().First(p => p.Id == "thruster");
        _drawOver = () => DrawWorkshopCard(w, thruster);
        Frame(() => Move(new(100, 200)));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Move(new(110, 220)));
        Frame(() => Move(new(640, 360)));
        Frame();
        Assert.True(w.Draft.Holding);
        Assert.True(w.CardDrag);
        switch (how)
        {
            case "right": Frame(() => Button(GlfwMouseButton.Right, true)); Frame(() => Button(GlfwMouseButton.Right, false)); break;
            case "escape": Frame(() => Key(GlfwKey.Escape, true)); Frame(() => Key(GlfwKey.Escape, false)); break;
            case "delete": Frame(() => Key(GlfwKey.Delete, true)); Frame(() => Key(GlfwKey.Delete, false)); break;
            case "undo": Frame(() => { Key(GlfwKey.LeftControl, true); Key(GlfwKey.Z, true); }); Frame(() => { Key(GlfwKey.Z, false); Key(GlfwKey.LeftControl, false); }); break;
        }
        bool after = w.Draft.Holding;
        Frame();
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        _drawOver = null;
        Assert.False(after, "held again one frame after " + how);
        Assert.False(w.Draft.Holding, "still holding after release, " + how);
    }

    [Fact]
    public void WorkshopDragReturnedToItsCardIsDiscarded()
    {
        var w = _world.OpenWorkshop();
        var thruster = w.Catalog.Parts.ToArray().First(p => p.Id == "thruster");
        _drawOver = () => DrawWorkshopCard(w, thruster);
        Frame(() => Move(new(100, 200)));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Move(new(110, 220)));
        Frame(() => Move(new(640, 360)));
        Frame(() => Move(new(120, 210)));
        Assert.True(w.Draft.Holding);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.False(w.Draft.Holding);
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.True(w.Draft.Holding);
        _drawOver = null;
    }

    [Fact]
    public void WorkshopCardHoverFollowsRealPointerAndIgnoresInput()
    {
        var w = _world.OpenWorkshop();
        var parts = w.Catalog.Parts.ToArray();
        int engineM = -1, engineS = -1, tankM = -1;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Id == "engine" && parts[i].Size == "M") engineM = i;
            if (parts[i].Id == "engine" && parts[i].Size == "S") engineS = i;
            if (parts[i].Id == "tank" && parts[i].Size == "M") tankM = i;
        }
        Assert.True(engineM >= 0 && engineS >= 0 && tankM >= 0);

        var layout = EditorLayout.Of(Screen, 1f);
        var hover = new WorkshopCardHover();
        var panelRect = default(HudRect);
        var panelDrawn = false;
        var cardX = layout.Parts.Left + 54f;
        var card1Top = layout.Parts.Top + 80f;
        var card2Top = card1Top + 70f;
        var chipSMin = new float2(cardX + 168f, card1Top + 4f);
        var chipMMin = new float2(cardX + 140f, card1Top + 4f);

        _drawOver = () =>
        {
            ImGui.SetNextWindowPos(new float2(layout.Parts.Left, layout.Parts.Top));
            ImGui.SetNextWindowSize(new float2(layout.Parts.Width, layout.Parts.Height));
            ImGui.Begin("##workhovertest"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
            w.Palette = layout.Parts;

            int hotCard = -1, hotVariant = -1;
            float hotTop = 0f;

            // Card 1: engine with M and S chips, matching Screens.Workshop's hit-testing order.
            int engineShown = engineM;
            bool chipHot = false;
            ImGui.SetCursorScreenPos(chipSMin);
            ImGui.PushID(engineS);
            bool sClick = ImGui.InvisibleButton("##class"u8, new float2(24, 18));
            if (ImGui.IsItemHovered()) { chipHot = true; engineShown = engineS; }
            ScreenHost.Card(w, parts[engineS], sClick, false);
            ImGui.PopID();

            ImGui.SetCursorScreenPos(chipMMin);
            ImGui.PushID(engineM);
            bool mClick = ImGui.InvisibleButton("##class"u8, new float2(24, 18));
            if (ImGui.IsItemHovered()) { chipHot = true; engineShown = engineM; }
            ScreenHost.Card(w, parts[engineM], mClick, false);
            ImGui.PopID();

            ImGui.SetCursorScreenPos(new float2(cardX, card1Top));
            ImGui.PushID(engineM);
            bool eClick = ImGui.InvisibleButton("##part"u8, new float2(136, 62));
            bool eHot = ImGui.IsItemHovered();
            ScreenHost.Card(w, parts[engineShown], eClick, false);
            ImGui.PopID();
            if (eHot || chipHot) { hotCard = engineM; hotVariant = engineShown; hotTop = card1Top; }

            // Card 2: tank.
            ImGui.SetCursorScreenPos(new float2(cardX, card2Top));
            ImGui.PushID(tankM);
            bool tClick = ImGui.InvisibleButton("##part"u8, new float2(192, 62));
            bool tHot = ImGui.IsItemHovered();
            ScreenHost.Card(w, parts[tankM], tClick, false);
            ImGui.PopID();
            if (tHot) { hotCard = tankM; hotVariant = tankM; hotTop = card2Top; }

            ImGui.End();

            bool down = _devices.RawMouseDown(GlfwMouseButton.Left)
                || _devices.RawMouseDown(GlfwMouseButton.Right)
                || _devices.RawMouseDown(GlfwMouseButton.Middle);
            bool suppressed = w.Dialog != default || w.Draft.Holding || w.Dragging || w.CardDrag || down;
            hover.Update(hotCard, hotVariant, hotTop, ImGui.GetIO().DeltaTime, w.Look.Preview.HoverDelaySeconds, suppressed);

            panelDrawn = false;
            if (hover.Visible && WorkshopCardHover.Place(layout.Parts, layout.Bar, Screen, 1f, hover.CardTop,
                w.Look.Preview.HoverPanelWidth, 240f, w.Look.Preview.HoverGap, _devices.MousePosition, out panelRect))
            {
                panelDrawn = true;
                ImGui.SetNextWindowPos(new float2(panelRect.Left, panelRect.Top));
                ImGui.SetNextWindowSize(new float2(panelRect.Width, panelRect.Height));
                ImGui.Begin("##workhover"u8, ScreenHost.HoverPanelFlags);
                ImGui.End();
            }
            EscapeWorkshop(w);
        };

        // 1. Move pointer onto the engine card: hidden before rest delay elapses.
        var onEngine = new float2(cardX + 40f, card1Top + 30f);
        Frame(() => Move(onEngine));
        Assert.False(hover.Visible);
        Assert.False(panelDrawn);

        // 2. Rest pointer on the engine card across enough 60 Hz frames for the hover panel to appear.
        int frames = (int)MathF.Ceiling(w.Look.Preview.HoverDelaySeconds * 60f) + 2;
        for (int i = 0; i < frames; i++) Frame();
        Assert.True(hover.Visible);
        Assert.True(panelDrawn);
        Assert.Equal(engineM, hover.VariantIndex);
        Assert.True(panelRect.Left >= layout.Parts.Right + w.Look.Preview.HoverGap - 0.5f);
        Assert.False(panelRect.Contains(onEngine));

        // 3. The hover panel window never takes input: OverWindow ignores it completely.
        var panelMid = new float2((panelRect.Left + panelRect.Right) * 0.5f, (panelRect.Top + panelRect.Bottom) * 0.5f);
        Assert.False(UiPointerInput.OverWindow(panelMid));

        // 4. Steady-state hovering allocates zero managed bytes.
        var probe = new AllocationProbe();
        for (int i = 0; i < 30; i++) while (probe.Measuring()) Frame();
        Assert.Equal(0, probe.Bytes);

        // 5. Sliding onto the S size chip on the same card keeps the panel open and switches to S immediately.
        Frame(() => Move(chipSMin + new float2(12f, 9f)));
        Frame();
        Assert.True(hover.Visible);
        Assert.Equal(engineS, hover.VariantIndex);

        // 6. Moving to a different card resets the rest timer and hides until the pointer rests again.
        Frame(() => Move(new float2(cardX + 40f, card2Top + 30f)));
        Assert.False(hover.Visible);
        for (int i = 0; i < frames; i++) Frame();
        Assert.True(hover.Visible);
        Assert.Equal(tankM, hover.VariantIndex);

        // 7. Clicking the card to hold a part hides the hover panel immediately.
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.False(hover.Visible);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.True(w.Draft.Holding);
        Assert.False(hover.Visible);

        Frame(() => Key(GlfwKey.Escape, true));
        Frame(() => Key(GlfwKey.Escape, false));
        _drawOver = null;
    }

    [Fact]
    public void WorkshopLeavingWithAFlightKeyHeld()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(new(640, 360)));
        Frame(() => Key(GlfwKey.W, true));
        w.Back();
        Assert.False(_world.BuildingParts);
        Frame();
        Frame();
        var controls = Bridge.Consume(out _, out _);
        Key(GlfwKey.W, false);
        Frame();
        Assert.True(controls.Forward == 0, "forward sent after leaving with W held: " + controls.Forward + " flightHeld " + _world.FlightHeld);
    }

    [Fact]
    public void WorkshopHandleOwnsTheDragEvenWhenRightIsPressed()
    {
        var w = _world.OpenWorkshop();
        w.Setup("part-edit-length");
        Frame();
        int selected = w.Selected;
        var end = w.Lines[2 * (PartWorkshop.Segments + 1) + 1];
        Frame(() => Move(new(end.X, end.Y)));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(w.Dragging);
        var direction = w.Camera.Forward;
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(new(end.X + 12, end.Y)));
        Frame(() => Button(GlfwMouseButton.Right, false));
        Assert.Equal(direction, w.Camera.Forward);
        Frame(() => Move(Screen / 2));
        Assert.True(w.Hover >= 0);
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Button(GlfwMouseButton.Right, false));
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.Equal(selected, w.Selected);
        Frame(() => Button(GlfwMouseButton.Left, false));
    }

    [Fact]
    public void WorkshopPointerPlacesFreelyAndSnapsToTheSamePadsCentre()
    {
        var w = _world.OpenWorkshop();
        for (int i = 0; i < 5; i++) Frame();
        var laser = w.Catalog.Parts.ToArray().First(p => p.Id == "miningLaser" && p.Size == "S");
        int hull = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "fuselage");
        var point = w.Draft.Tree.Poses[hull].Point(new(1, .12, 1.35));
        Assert.True(_world.Project(_world.OwnDrawnPosition + point, out var at));
        foreach (bool snap in new[] { false, true })
        {
            w.SnapAngles = snap;
            w.Hold(laser, false);
            Frame(() => Move(at));
            Frame();
            Assert.Equal(PartEdit.Done, w.Result);
            Assert.Contains(w.Marks().ToArray(), m => m.HalfU > 0);
            WorkshopLeftClick(at);
            var join = Assert.Single(w.Draft.Tree.Parts.ToArray(), p => p.Type == "miningLaser").Join;
            Assert.Equal(snap ? "starboardAft" : "face:0:0", join.On);
            Assert.Equal(snap, join.U == 0 && join.V == 0);
            Assert.True(w.Draft.Undo());
        }
    }

    // Where a placed part's middle is on screen, in the workshop's own view.
    private float2 WorkshopPartAt(PartWorkshop w, int part)
    {
        var box = w.Draft.Tree.Resolved[part].Box(0);
        var centre = w.Draft.Tree.Poses[part].Point(new((box.Min.X + box.Max.X) * .0005, (box.Min.Y + box.Max.Y) * .0005, (box.Min.Z + box.Max.Z) * .0005)).RelativeTo(default);
        Assert.True(_world.Project(_world.OwnDrawnPosition + new Double3(centre.X, centre.Y, centre.Z), out var at));
        return at;
    }

    private float2 WorkshopChoice(int option, int choice)
    {
        Assert.True(_workshopMenu!.TryCentre(WorkshopMenuPanel.Control.Choice, option, choice, out var at), $"the panel has no choice {choice} of option {option}");
        return at;
    }

    // A right click as a hand makes it: down and up without moving, a frame apart.
    private void WorkshopRightClick(float2 at)
    {
        Frame(() => Move(at));
        Frame();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Button(GlfwMouseButton.Right, false));
        // The panel is drawn the frame after it opens, and its controls are known the frame after that.
        Frame();
        Frame();
    }

    private void WorkshopLeftClick(float2 at)
    {
        Frame(() => Move(at));
        Frame();
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame();
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
    }

    /// <summary>
    /// The options panel through the real pointer path: a right click on a bay (not a right drag, which orbits) opens
    /// it on that bay and selects it; a click on Closed closes the bay's cover in one undo step, closes the panel and
    /// reaches nothing under it; Escape closes the panel and nothing else; a press beside it closes it and does no
    /// more; and where the look keeps the panel open, a choice leaves it standing on the same part.
    /// </summary>
    [Fact]
    public void WorkshopRightClickOnABayOpensItsOptionsAndAClickClosesItsCover()
    {
        UseTips();
        _workshopMenu = new WorkshopMenuPanel(_tipKit!);
        var w = _world.OpenWorkshop();
        _drawOver = () => EscapeWorkshop(w);
        for (var i = 0; i < 4; i++) Frame();
        Assert.True(w.Look.Menu.CloseOnChoice);
        Assert.False(w.MenuStays);
        var bay = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
        Assert.True(bay > 0);
        Assert.Equal(PartOption.Open, w.Draft.Option(bay, PartOption.Cover));

        // A right drag over the bay turns the camera and opens nothing.
        var at = WorkshopPartAt(w, bay);
        Frame(() => Move(at));
        Frame();
        Assert.Equal(bay, w.Hover);
        var forward = w.Camera.Forward;
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(at + new float2(60, 0)));
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.NotEqual(forward, w.Camera.Forward);
        Assert.False(w.Menu.IsOpen);
        Assert.False(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.Choice, 0, 0, out _));

        // A right click on it opens the panel on it.
        for (var i = 0; i < 30; i++) Frame();
        at = WorkshopPartAt(w, bay);
        WorkshopRightClick(at);
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(bay, w.Menu.Part);
        Assert.Equal(bay, w.Selected);
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        var open = WorkshopChoice(0, 0);
        var closed = WorkshopChoice(0, 1);
        Assert.True(w.Menu.Contains(open) && w.Menu.Contains(closed));
        Assert.True(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.SameType, 0, 0, out _));

        // The pointer goes onto the panel: it stays, and the world under it is not aimed at.
        Frame(() => Move(closed));
        Frame();
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(-1, w.Hover);

        // Closed, on release: one undo step, the panel gone, nothing grabbed through it.
        var depth = w.Draft.UndoDepth;
        var before = PartBytes.Encode(w.Draft.Tree, out _);
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame();
        Assert.Equal(PartOption.Open, w.Draft.Option(bay, PartOption.Cover));
        Assert.True(w.Menu.IsOpen);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(PartOption.Closed, w.Draft.Option(bay, PartOption.Cover));
        Assert.Equal(depth + 1, w.Draft.UndoDepth);
        Assert.False(w.Menu.IsOpen);
        Assert.False(w.Draft.Holding);
        Assert.Equal(bay, w.Selected);
        Assert.True(w.Dirty);
        Frame();
        Assert.False(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.Choice, 0, 0, out _));

        // The panel opened again shows what the bay has now; Escape closes it and leaves the workshop as it is.
        WorkshopRightClick(WorkshopPartAt(w, bay));
        Assert.True(w.Menu.IsOpen);
        Tap(GlfwKey.Escape);
        Assert.False(w.Menu.IsOpen);
        Assert.True(w.Shown);
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.Equal(PartOption.Closed, w.Draft.Option(bay, PartOption.Cover));

        // A left press beside the panel, on another part, closes it and does no more: nothing is grabbed.
        WorkshopRightClick(WorkshopPartAt(w, bay));
        Assert.True(w.Menu.IsOpen);
        var tank = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "tank");
        var beside = WorkshopPartAt(w, tank);
        Assert.False(w.Menu.Contains(beside));
        Frame(() => Move(beside));
        Frame();
        Assert.True(w.Menu.IsOpen);
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.False(w.Menu.IsOpen);
        Assert.False(w.Draft.Holding);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.False(w.Draft.Holding);
        Assert.Equal(depth + 1, w.Draft.UndoDepth);

        // One undo opens the cover again: the very tree it was.
        w.History(false);
        Assert.Equal(PartOption.Open, w.Draft.Option(bay, PartOption.Cover));
        Assert.Equal(before, PartBytes.Encode(w.Draft.Tree, out _));

        // Where the look keeps the panel open, a choice leaves it on the part and the next click changes it back.
        w.MenuStays = true;
        WorkshopRightClick(WorkshopPartAt(w, bay));
        WorkshopLeftClick(WorkshopChoice(0, 1));
        Assert.Equal(PartOption.Closed, w.Draft.Option(bay, PartOption.Cover));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(w.Selected, w.Menu.Part);
        WorkshopLeftClick(WorkshopChoice(0, 0));
        Assert.Equal(PartOption.Open, w.Draft.Option(bay, PartOption.Cover));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(depth + 2, w.Draft.UndoDepth);

        // Taking a part in hand closes it.
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "thruster"), false);
        Frame();
        Assert.False(w.Menu.IsOpen);
        w.Back();
        _drawOver = null;
    }

    /// <summary>
    /// A mining laser's action group through the real pointer path: a right click on a laser of a mirrored pair opens
    /// the panel with a choice for every group and for none; a click on 3 puts both lasers in group 3 in one undo
    /// step, a click on None takes them out of every group, and one undo each brings back what was.
    /// </summary>
    [Fact]
    public void WorkshopRightClickOnAMiningLaserPutsItAndItsMirrorInTheGroupClicked()
    {
        UseTips();
        _workshopMenu = new WorkshopMenuPanel(_tipKit!);
        var w = _world.OpenWorkshop();
        _drawOver = () => EscapeWorkshop(w);
        for (var i = 0; i < 4; i++) Frame();
        var fuselage = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "fuselage");
        Assert.Equal(PartEdit.Done, w.Draft.Attach(fuselage, new("starboardAft", "base"), "miningLaser", "S", 0, PartSymmetry.Mirror()));
        var lasers = Enumerable.Range(0, w.Draft.Count).Where(i => w.Draft.Tree.Parts[i].Type == "miningLaser").ToArray();
        Assert.Equal(2, lasers.Length);
        Assert.All(lasers, i => Assert.Equal("1", w.Draft.Option(i, PartOption.Group)));
        for (var i = 0; i < 30; i++) Frame();

        // Whichever of the pair the camera sees.
        var laser = -1;
        foreach (var candidate in lasers)
        {
            var spot = WorkshopPartAt(w, candidate);
            Frame(() => Move(spot));
            Frame();
            if (w.Hover != candidate) continue;
            laser = candidate;
            break;
        }

        Assert.True(laser >= 0, "neither laser of the pair is under the pointer");
        WorkshopRightClick(WorkshopPartAt(w, laser));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(laser, w.Menu.Part);
        for (var choice = 0; choice < PartOption.GroupChoices.Length; choice++)
            Assert.True(w.Menu.Contains(WorkshopChoice(0, choice)), $"choice {choice} lies outside the panel");
        Assert.False(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.Choice, 0, PartOption.GroupChoices.Length, out _));
        Assert.False(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.Choice, 1, 0, out _));

        // The choices are laid out in rows, as the look says: five to a row, so the sixth starts the second row.
        Assert.Equal(5, w.Look.Options[PartOption.Group].PerRow);
        Assert.Equal(WorkshopChoice(0, 0).Y, WorkshopChoice(0, 4).Y);
        Assert.True(WorkshopChoice(0, 5).Y > WorkshopChoice(0, 4).Y);
        Assert.Equal(WorkshopChoice(0, 0).X, WorkshopChoice(0, 5).X);
        Assert.True(WorkshopChoice(0, 10).Y > WorkshopChoice(0, 9).Y);

        var depth = w.Draft.UndoDepth;
        var before = PartBytes.Encode(w.Draft.Tree, out _);
        WorkshopLeftClick(WorkshopChoice(0, 2));
        Assert.All(lasers, i => Assert.Equal("3", w.Draft.Option(i, PartOption.Group)));
        Assert.All(lasers, i => Assert.Equal(3, PartOption.GroupOf(w.Draft.Tree.Resolved[i])));
        Assert.Equal(depth + 1, w.Draft.UndoDepth);
        Assert.False(w.Menu.IsOpen);
        Assert.False(w.Draft.Holding);
        Assert.Equal(before.Length, PartBytes.Encode(w.Draft.Tree, out _).Length);

        // None, the last choice: neither fires with any group.
        WorkshopRightClick(WorkshopPartAt(w, laser));
        Assert.True(w.Menu.IsOpen);
        WorkshopLeftClick(WorkshopChoice(0, 10));
        Assert.All(lasers, i => Assert.Equal(PartOption.NoGroup, w.Draft.Option(i, PartOption.Group)));
        Assert.All(lasers, i => Assert.Equal(ActionGroups.None, PartOption.GroupOf(w.Draft.Tree.Resolved[i])));
        Assert.Equal(depth + 2, w.Draft.UndoDepth);

        // One undo a choice, for both lasers at once.
        w.History(false);
        Assert.All(lasers, i => Assert.Equal("3", w.Draft.Option(i, PartOption.Group)));
        w.History(false);
        Assert.Equal(before, PartBytes.Encode(w.Draft.Tree, out _));
        w.Back();
        _drawOver = null;
    }

    /// <summary>A part with no option still has a panel: its name, the word that it has none, and the select row.</summary>
    [Fact]
    public void WorkshopRightClickOnAPartWithNoOptionSaysSo()
    {
        UseTips();
        _workshopMenu = new WorkshopMenuPanel(_tipKit!);
        var w = _world.OpenWorkshop();
        for (var i = 0; i < 4; i++) Frame();
        var tank = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "tank");
        WorkshopRightClick(WorkshopPartAt(w, tank));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(tank, w.Menu.Part);
        Assert.False(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.Choice, 0, 0, out _));
        Assert.True(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.SameType, 0, 0, out var row));
        var tanks = w.Draft.Tree.Parts.ToArray().Count(p => p.Type == "tank");
        WorkshopLeftClick(row);
        Assert.False(w.Menu.IsOpen);
        Assert.Equal(WorkshopTool.Select, w.Tool);
        Assert.Equal(tanks, w.Draft.Selection.ToArray().Count(x => x));
        Assert.Equal(0, w.Draft.UndoDepth);
    }

    /// <summary>
    /// A skin through the real pointer path, on the Starter (every part sleek): a click on Industrial changes the
    /// cockpit alone; the panel's Whole ship then gives every part the cockpit's skin in one undo step, and one undo
    /// brings back the ship as it was before that press.
    /// </summary>
    [Fact]
    public void WorkshopWholeShipGivesEveryPartTheSkinOfThePartClicked()
    {
        UseTips();
        _workshopMenu = new WorkshopMenuPanel(_tipKit!);
        var w = _world.OpenWorkshop();
        _drawOver = () => EscapeWorkshop(w);
        Assert.True(PartBytes.TryJson(w.Catalog, File.ReadAllBytes(AppPaths.Content("parts", "starter.json")), out var starter, out var error), error);
        w.Bind(starter!, "Starter", false);
        for (var i = 0; i < 30; i++) Frame();
        var count = w.Draft.Count;
        Assert.All(Enumerable.Range(0, count), i => Assert.Equal(PartOption.Sleek, w.Draft.Option(i, PartOption.Skin)));

        WorkshopRightClick(WorkshopPartAt(w, 0));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(0, w.Menu.Part);
        Assert.True(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.WholeShip, 0, 0, out var whole));
        Assert.True(w.Menu.Contains(whole));
        WorkshopLeftClick(WorkshopChoice(0, 0));
        Assert.Equal(PartOption.Industrial, w.Draft.Option(0, PartOption.Skin));
        Assert.All(Enumerable.Range(1, count - 1), i => Assert.Equal(PartOption.Sleek, w.Draft.Option(i, PartOption.Skin)));

        var depth = w.Draft.UndoDepth;
        var before = PartBytes.Encode(w.Draft.Tree, out _);
        WorkshopRightClick(WorkshopPartAt(w, 0));
        Assert.True(_workshopMenu.TryCentre(WorkshopMenuPanel.Control.WholeShip, 0, 0, out whole));
        WorkshopLeftClick(whole);
        Assert.All(Enumerable.Range(0, count), i => Assert.Equal(PartOption.Industrial, w.Draft.Option(i, PartOption.Skin)));
        Assert.Equal(depth + 1, w.Draft.UndoDepth);
        Assert.False(w.Menu.IsOpen);

        w.History(false);
        Assert.Equal(before, PartBytes.Encode(w.Draft.Tree, out _));
        w.Unbind();
        w.Back();
        _drawOver = null;
    }

    [Fact]
    public void WorkshopSlideClickSelectsSurfacePartAndDragsHandle()
    {
        var w = _world.OpenWorkshop();
        Tap(GlfwKey.Number2);
        Assert.Equal(WorkshopTool.Slide, w.Tool);
        Assert.Equal(-1, w.Selected);
        Assert.Equal(0, w.Handles);

        // Find the starboard surface-mounted thruster and project its joint onto the screen.
        int thruster = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "thruster" && p.Join.On == "starboard");
        Assert.True(thruster > 0);
        Frame();
        float2 Project(Vector3 local)
        {
            Assert.True(_world.Project(_world.OwnDrawnPosition + new Double3(local.X, local.Y, local.Z), out var pt));
            return pt;
        }

        var thrusterAt = Project(w.Draft.Tree.Poses[thruster].Origin.RelativeTo(default));
        Frame(() => Move(thrusterAt));
        Assert.Equal(thruster, w.Hover);
        // Clicking directly with Slide selects the part and computes both U/V handles on the same frame.
        Frame(() => Click());
        Assert.Equal(thruster, w.Selected);
        Assert.Equal(0b11, w.Handles);

        // Grab and drag the U handle to move the thruster along the surface pad.
        var startU = w.Draft.Tree.Parts[thruster].Join.U;
        var tip = w.Lines[1];
        var dir = Vector2.Normalize(tip - w.Hub);
        Frame(() => Move(new(tip.X, tip.Y)));
        Assert.Equal(0, w.Hot);
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(w.Dragging);
        Frame(() => Move(new(tip.X + dir.X * 18f, tip.Y + dir.Y * 18f)));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.False(w.Dragging);
        Assert.NotEqual(startU, w.Draft.Tree.Parts[thruster].Join.U);
        Assert.Equal(1, w.Draft.UndoDepth);

        // Clicking a stack-attached part selects it and clears the slide handles.
        int tank = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "tank");
        Assert.True(tank > 0);
        var tankBox = w.Draft.Tree.Resolved[tank].Box(0);
        var tankCentre = w.Draft.Tree.Poses[tank].Point(new((tankBox.Min.X + tankBox.Max.X) * .0005, (tankBox.Min.Y + tankBox.Max.Y) * .0005, (tankBox.Min.Z + tankBox.Max.Z) * .0005)).RelativeTo(default);
        Frame(() => Move(Project(tankCentre)));
        Assert.Equal(tank, w.Hover);
        Frame(() => Click());
        Assert.Equal(tank, w.Selected);
        Assert.Equal(0, w.Handles);
    }

    [Fact]
    public void WorkshopSearchOwnsTypingButTheFirstClickOutsideCounts()
    {
        var w = _world.OpenWorkshop();
        _drawOver = () =>
        {
            ImGui.SetNextWindowPos(new float2(40, 160));
            ImGui.SetNextWindowSize(new float2(220, 400));
            ImGui.Begin("##workparts"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
            ImGui.SetCursorScreenPos(new float2(60, 180));
            ScreenHost.WorkshopSearch(w, _paletteSearch);
            ImGui.End();
        };
        Frame(() => Move(new(100, 188)));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame(() => { ImGui.GetIO().AddInputCharacter('x'); Key(GlfwKey.X, true); });
        Assert.Equal("x", w.Search);
        Assert.Equal(1, w.Copies);
        Frame(() => { Key(GlfwKey.X, false); Move(Screen / 2); });
        Assert.True(ImGui.GetIO().WantTextInput);
        Assert.True(w.Hover > 0);
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(w.Draft.Holding);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame(() => Move(new(100, 188)));
        Assert.True(w.OverPanel);
        Assert.True(w.Marks().IsEmpty);
        _drawOver = null;
    }

    [Fact]
    public void WorkshopAimsAtNothingThroughAPanel()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(Screen / 2));
        Frame();
        Assert.True(w.Hover > 0);
        _drawOver = () =>
        {
            ImGui.SetNextWindowPos(Screen / 2 - new float2(100, 100));
            ImGui.SetNextWindowSize(new float2(200, 200));
            ImGui.Begin("##workfigures"u8, ScreenHost.RootFlags);
            ImGui.End();
        };
        for (int i = 0; i < 3; i++) Frame();
        Assert.Equal(-1, w.Hover);
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "thruster"), false);
        Frame();
        Assert.True(w.Marks().IsEmpty);
        Assert.Equal(default, w.Snap);
        Frame(() => Click());
        Assert.True(w.Draft.Holding);
        Assert.Equal(0, w.Draft.LooseCount);
        _drawOver = null;
        Frame();
        Frame();
        Assert.False(w.Marks().IsEmpty);
    }

    [Fact]
    public void WorkshopToolKeysAndShiftSelectionDoNotFlyOrCopy()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(Screen / 2));
        for (int i = 0; i < 5; i++)
        {
            Frame(() => Key(GlfwKey.Number1 + i, true));
            Assert.Equal((WorkshopTool)i, w.Tool);
            Frame(() => Key(GlfwKey.Number1 + i, false));
        }
        w.Select(0);
        int part = w.Hover;
        Assert.True(part > 0);
        Frame(() => { Key(GlfwKey.LeftShift, true); Click(); });
        Assert.True(w.Draft.Selection[part]);
        Assert.True(w.Draft.Selection[0]);
        Assert.False(w.Draft.Holding);
        Frame();
        Frame(() => Click());
        Assert.False(w.Draft.Selection[part]);
        Frame(() => { Key(GlfwKey.LeftShift, false); Key(GlfwKey.R, true); });
        Assert.True(w.Radial);
        Assert.Equal(1, w.Copies);
        Frame(() => { Key(GlfwKey.LeftShift, true); Key(GlfwKey.X, true); });
        Assert.Equal(8, w.Copies);
        Frame(() => { Key(GlfwKey.LeftShift, false); Key(GlfwKey.X, false); });
        Frame(() => Key(GlfwKey.X, true));
        Assert.Equal(1, w.Copies);
        Frame(() => { Key(GlfwKey.X, false); Key(GlfwKey.R, false); });
        Frame(() => { Key(GlfwKey.W, true); Key(GlfwKey.Space, true); });
        Assert.Equal(default, Bridge.Consume(out _, out _));
        w.Discard();
        Frame();
        Assert.True(_world.FlightHeld);
        var controls = Bridge.Consume(out _, out _);
        Assert.Equal(0, controls.Forward);
        Assert.Equal(0, controls.Vertical);
        Assert.False(controls.Align);
        Frame(() => { Key(GlfwKey.W, false); Key(GlfwKey.Space, false); });
        Assert.False(_world.FlightHeld);
    }

    [Fact]
    public void WorkshopShiftClickCopiesInTheMoveToolOnly()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(Screen / 2));
        Tap(GlfwKey.Number3);
        int part = w.Hover;
        Assert.True(part > 0);
        Frame(() => { Key(GlfwKey.LeftShift, true); Click(); });
        Assert.False(w.Draft.Holding);
        Assert.Equal(part, w.Selected);
        Frame(() => Key(GlfwKey.LeftShift, false));
        Tap(GlfwKey.Number1);
        Frame(() => { Key(GlfwKey.LeftShift, true); Click(); });
        Assert.True(w.Draft.Holding);
        Assert.Equal(0, w.Draft.UndoDepth);
        Frame(() => Key(GlfwKey.LeftShift, false));
    }

    [Fact]
    public void WorkshopToolKeysLeaveTheHandAlone()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(new(400, 120)));
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "tank"), false);
        for (int i = 0; i < 5; i++)
        {
            Tap(GlfwKey.Number1 + i);
            Assert.True(w.Draft.Holding);
            Assert.Equal(WorkshopTool.Move, w.Tool);
        }
        Assert.Equal("Place or drop the part first", w.Feedback);
    }

    [Fact]
    public void WorkshopSaysWhatCopyAndPasteDid()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(new(400, 120)));
        Tap(GlfwKey.V, GlfwKey.LeftControl);
        Assert.Equal("Copy a branch first", w.Feedback);
        Tap(GlfwKey.C, GlfwKey.LeftControl);
        Assert.Equal("Select a branch to copy", w.Feedback);
        w.Select(0);
        Tap(GlfwKey.C, GlfwKey.LeftControl);
        Assert.Equal("Cannot copy the command root", w.Feedback);
        w.Select(1);
        Tap(GlfwKey.C, GlfwKey.LeftControl);
        Assert.Equal("Branch copied", w.Feedback);
        Assert.Equal(Theme.Good, w.FeedbackInk);
        Tap(GlfwKey.V, GlfwKey.LeftControl);
        Assert.True(w.Draft.Holding);
        Assert.Null(w.Feedback);
        Tap(GlfwKey.V, GlfwKey.LeftControl);
        Assert.Equal("Empty your hand before pasting", w.Feedback);
    }

    [Fact]
    public void WorkshopRefusedLengthStaysReadable()
    {
        var w = _world.OpenWorkshop();
        Frame(() => Move(Screen / 2));
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "tank"), false);
        var held = w.Draft.GhostParts()[0];
        w.ResizeHeld(held.Definition.Length!.Value.MinSteps - 1);
        for (int i = 0; i < 60; i++) Frame();
        Assert.Equal("Length outside range", w.Feedback);
        for (int i = 0; i < 60 * w.Look.FeedbackSeconds; i++) Frame();
        Assert.Null(w.Feedback);
        Assert.True(w.Draft.Holding);
    }

    [Fact]
    public void WorkshopEnterSavesAndEscapeLeavesTheNameField()
    {
        UseTips();
        var root = Directory.CreateTempSubdirectory().FullName;
        var w = _world.OpenWorkshop();
        w.Store = new(root, w.Catalog);
        w.Rename("Mule");
        _drawOver = () =>
        {
            Kit.BeginFrame(_tipKit!);
            if (w.Dialog == WorkshopDialog.Save)
            {
                ImGui.SetNextWindowPos(new float2(460, 240));
                ImGui.SetNextWindowSize(new float2(360, 232));
                ImGui.Begin("##workdialog"u8, ScreenHost.RootFlags);
                if (!w.Saving) ScreenHost.WorkshopName(w, 320);
                ImGui.End();
            }
            EscapeWorkshop(w);
        };
        w.Dialog = WorkshopDialog.Save;
        Caret();
        Enter();
        Assert.True(SpinWait.SpinUntil(() => { Frame(); return !w.Saving; }, 5000));
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.Equal("Design saved", w.Feedback);
        Assert.Equal(["Mule.json"], Directory.GetFiles(root).Select(Path.GetFileName));

        // The same name asks first. Enter once more overwrites.
        w.Dialog = WorkshopDialog.Save;
        Caret();
        Enter();
        Assert.True(SpinWait.SpinUntil(() => { Frame(); return !w.Saving; }, 5000));
        Assert.Equal("Mule", w.Taken);
        Caret();
        Enter();
        Assert.True(SpinWait.SpinUntil(() => { Frame(); return !w.Saving; }, 5000));
        Assert.Equal(WorkshopDialog.None, w.Dialog);

        // One Escape closes the dialog, caret and all.
        w.Dialog = WorkshopDialog.Save;
        Caret();
        Tap(GlfwKey.Escape);
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.True(w.Shown);
        _drawOver = null;
        Directory.Delete(root, true);

        // Dear ImGui gives a new window's field the caret on its third frame.
        void Caret()
        {
            for (int i = 0; i < 3; i++) Frame();
            Assert.True(ImGui.GetIO().WantTextInput);
        }

        void Enter()
        {
            Frame(() => ImGui.GetIO().AddKeyEvent(ImGuiKey.Enter, true));
            Frame(() => ImGui.GetIO().AddKeyEvent(ImGuiKey.Enter, false));
        }
    }

    public void Dispose()
    {
        _jobs.CompleteAll();
        _jobs.Dispose();
        _client.Dispose();
        _server.Dispose();
        _link.Dispose();
        ImGui.DestroyContext(_context);
    }

    private PlayerInputBridge Bridge => _client.Input;

    [Theory]
    [InlineData(1280f, 720f, 1f)]
    [InlineData(1655f, 688f, 1f)]
    [InlineData(1280f, 720f, 2f)]
    [InlineData(1655f, 688f, 2f)]
    public void TheConsoleKeepsEveryHullPointDigitWithTheShippedFont(float width, float height, float scale)
    {
        var shipped = ShippedFonts();
        var (mono, sans) = (shipped.Mono, shipped.SansMedium);
        ImGui.GetStyle().FontScaleMain = scale;
        _ui.NewFrame();
        try
        {
            // The test fleet's mining vessel with hullStrength=4 has 23,120 HP. Use the game's font loader and active
            // scale: measuring the font outside ImGui gives different advances and can overstate its width.
            var layout = FlightConsole.Layout(new float2(width, height), scale);
            var available = layout.Compact
                ? layout.GroupWidth - MathF.Round((FlightConsole.Slant + 2 * FlightConsole.Pad + FlightConsole.ColumnGap) * scale)
                    - Kit.Measure(sans, Theme.FontSmall, "HULL"u8).X
                : MathF.Round(FlightConsole.ReadingColumn * scale);
            Assert.InRange(Kit.Measure(mono, Theme.FontSmall, "23120 / 23120"u8).X, 1f, available);
        }
        finally
        {
            ImGui.Render();
        }
    }

    [Theory]
    [InlineData(1280f, 720f, 1f)]
    [InlineData(1655f, 688f, 1f)]
    [InlineData(1920f, 1080f, 1f)]
    [InlineData(1280f, 720f, 2f)]
    [InlineData(1655f, 688f, 2f)]
    public void TheJumpStripAndTheSpeedHexagonHoldTheirWordsWithTheShippedFonts(float width, float height, float scale)
    {
        var shipped = ShippedFonts();
        var (mono, sans) = (shipped.Mono, shipped.SansMedium);
        ImGui.GetStyle().FontScaleMain = scale;
        _ui.NewFrame();
        try
        {
            float Px(float design) => MathF.Round(design * scale);
            float Chip(ReadOnlySpan<byte> key) => Kit.Measure(mono, Theme.FontCaption, key).X + Px(Theme.Space2) * 2;
            var strip = HudLayout.Strip(new float2(width, height), scale, HudLayout.Top(scale));
            HudLayout.StripColumns(strip, scale, out var statusLeft, out var divider, out var actionLeft, out var actionRight);
            var room = actionRight - actionLeft;

            // Every state word fits left of the divider.
            var status = divider - Px(4) - Px(Theme.Space1) - statusLeft;
            foreach (var prompt in Enum.GetValues<JumpPrompt>())
            {
                Assert.InRange(Kit.Measure(sans, Theme.FontSmall, HudLayout.PromptWord(prompt, false)).X, 0f, status);
                Assert.InRange(Kit.Measure(sans, Theme.FontSmall, HudLayout.PromptWord(prompt, true)).X, 0f, status);
            }

            // Off course: the instruction and the boost key as the loaded bindings name it, and as a long pad name.
            var aim = Kit.Measure(sans, Theme.FontCaption, "AIM AT NAV, THEN"u8).X + Px(Theme.Space2);
            Assert.InRange(aim + Chip("SPACE"u8), 1f, room);
            Assert.InRange(aim + Chip("PAD Y (TRIANGLE)"u8), 1f, room);

            // Aligned: the key, what it does, and what the drive needs once started, for the largest live drive.
            var energy = 0f;
            foreach (var design in FleetContent.Value.Designs)
                energy = Math.Max(energy, design.Flight.FtlEnergy);
            var cost = Kit.Measure(mono, Theme.FontCaption, Encoding.UTF8.GetBytes($"12 S + {energy:0} MJ")).X;
            Assert.InRange(Chip("SPACE"u8) + Px(Theme.Space2) + Kit.Measure(sans, Theme.FontCaption, "START JUMP"u8).X + Px(Theme.Space3) + cost, 1f, room);

            // Working: calculation and charge side by side, each label inside its own gauge's width.
            var column = (room - Px(Theme.Space3)) * 0.5f;
            Assert.InRange(Kit.Measure(mono, Theme.FontCaption, "CALC 12 S"u8).X, 1f, column);
            Assert.InRange(Kit.Measure(mono, Theme.FontCaption, Encoding.UTF8.GetBytes($"CHARGED {energy:0} / {energy:0} MJ")).X, 1f, column);

            // The quick buttons clear the sector panel: with their keys at the interface's own scale, and at worst
            // without them, as the bar drops them when they would not fit.
            float Button(ReadOnlySpan<byte> label, ReadOnlySpan<byte> key) =>
                Kit.Measure(sans, Theme.FontCaption, label).X + Px(Theme.Space3) * 2 + (key.IsEmpty ? 0f : Chip(key) + Px(Theme.Space2));
            var clear = HudLayout.ColumnRight(new float2(width, height), scale) + Px(HudLayout.Gap);
            var keyed = Button("PLAYERS"u8, "TAB"u8) + Button("SOCIAL"u8, "O"u8) + Button("CHAT"u8, "ENTER"u8) + Px(Theme.Space2) * 2;
            var bare = Button("PLAYERS"u8, default) + Button("SOCIAL"u8, default) + Button("CHAT"u8, default) + Px(Theme.Space2) * 2;
            if (scale == 1f)
                Assert.True(width - Px(Theme.Space5) - keyed >= clear, $"keyed {keyed}");
            Assert.True(width - Px(Theme.Space5) - bare >= clear, $"bare {bare}");

            // The boost heat row holds the dampeners beside its heat or its warning: stacked in the reading column
            // with room, and in a compact row at the end of the bar's line, leaving the bar most of the row.
            var console = FlightConsole.Layout(new float2(width, height), scale);
            var dampeners = Kit.Measure(sans, Theme.FontCaption, "DAMPENERS OFF"u8).X;
            var warning = Math.Max(Kit.Measure(sans, Theme.FontSmall, "NO ENERGY"u8).X, Kit.Measure(sans, Theme.FontSmall, "OVERHEAT"u8).X);
            if (!console.Compact)
            {
                Assert.InRange(dampeners, 1f, Px(FlightConsole.ReadingColumn));
                Assert.InRange(warning, 1f, Px(FlightConsole.ReadingColumn));
            }
            else
            {
                var inner = console.GroupWidth - Px(FlightConsole.Slant) - Px(FlightConsole.Pad) * 2;
                var label = Kit.Measure(sans, Theme.FontSmall, "BOOST HEAT"u8).X;
                Assert.InRange(label + Px(FlightConsole.ColumnGap) + warning, 1f, inner);
                Assert.True(inner - dampeners - Px(FlightConsole.ColumnGap) >= inner * 0.4f, $"bar {inner - dampeners} of {inner}");
            }

            // The NAV label beside a cue keeps within the cue's height and clear of its arrow head.
            var nav = Kit.Measure(sans, Theme.FontCaption, "NAV"u8);
            Assert.InRange(nav.Y * 0.5f, 1f, Px(HudLayout.CueReach));
            Assert.InRange(nav.X * 0.5f, 1f, Px(HudLayout.CueReach));
            Assert.True(Px(HudLayout.CueLabel) - nav.X * 0.5f > Px(11) * 0.8f);
        }
        finally
        {
            ImGui.Render();
        }
    }

    [Theory]
    [InlineData(1280f, 720f, 1f)]
    [InlineData(1655f, 688f, 1f)]
    [InlineData(1920f, 1080f, 1f)]
    [InlineData(1280f, 720f, 2f)]
    [InlineData(1655f, 688f, 2f)]
    [InlineData(1920f, 1080f, 2f)]
    public void TheBarHoldsEveryTabAndTheAccountNameWithTheShippedFonts(float width, float height, float scale)
    {
        var shipped = ShippedFonts();
        ImGui.GetStyle().FontScaleMain = scale;
        _ui.NewFrame();
        try
        {
            var display = new float2(width, height);
            var font = shipped.SansMedium;
            var bar = HudLayout.TopBarBottom(scale);
            Assert.True(Kit.Measure(font, Theme.FontSmall, "Agメノ"u8).Y <= bar - 2 * scale);
            Span<float> left = stackalloc float[8];
            Span<float> tabWidth = stackalloc float[8];
            Span<float> measured = stackalloc float[8];
            // In a game: no Play; the three windows are tabs. Out of one: Play, Social and Settings.
            string[] game = ["FLEET", "MAP", "CHARTS", "INVENTORY", "PLAYER", "SOCIAL", "SETTINGS"];
            string[] menu = ["PLAY", "SOCIAL", "SETTINGS"];
            foreach (var count in new[] { 7, 3 })
            {
                var labels = measured[..count];
                for (var i = 0; i < count; i++)
                    labels[i] = Kit.Measure(font, Theme.FontSmall, Encoding.UTF8.GetBytes(count == 7 ? game[i] : menu[i])).X;
                // The Japanese name, the longest a name may be, and the sign-in prompt.
                foreach (var name in new[] { "メノ", "WWWWWWWWWWWWWWWWWWWWWWWW", "SIGN IN WITH DISCORD" })
                {
                    var want = Kit.Measure(font, Theme.FontSmall, Encoding.UTF8.GetBytes(name)).X + MathF.Round(Theme.Space3 * scale) * 2;
                    var layout = TopBar.Layout(display, scale, labels, want, left, tabWidth);
                    var tabsRight = left[count - 1] + tabWidth[count - 1];
                    Assert.True(tabsRight <= layout.AccountLeft, $"{name}: tabs end {tabsRight}, account {layout.AccountLeft}");
                    Assert.True(layout.AccountLeft + layout.AccountWidth <= width);
                    Assert.True(layout.AccountWidth >= Math.Min(want, MathF.Round(TopBar.AccountMin * scale)), $"{name}: {layout.AccountWidth}");
                    if (name == "メノ")
                        Assert.Equal(want, layout.AccountWidth);
                    for (var i = 0; i < count; i++)
                        Assert.True(tabWidth[i] > labels[i]);
                }
            }
        }
        finally
        {
            ImGui.Render();
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void JapaneseNamesDrawWithRealGlyphsInEveryShippedFont(float scale)
    {
        var loaded = ShippedFonts();
        ImGui.GetStyle().FontScaleMain = scale;
        _ui.NewFrame();
        try
        {
            var size = MathF.Round(Theme.FontBody * scale);
            ImFontPtr[] all = [loaded.Sans, loaded.SansMedium, loaded.SansBold, loaded.Mono];
            for (var i = 0; i < all.Length; i++)
            {
                var font = all[i];
                var baked = font.GetFontBaked(size);

                // Katakana, hiragana, kanji, CJK punctuation and a full width form come from the Japanese face, the
                // second source; Latin stays with the primary font. ImFontGlyph's first word is the C++ bit field
                // Colored:1, Visible:1, SourceIdx:4, Codepoint:26.
                foreach (var c in "メノひらがな東京の宇宙港、。ー・Ａ")
                {
                    var glyph = baked.FindGlyphNoFallback(c);
                    Assert.False(glyph.IsNull(), $"U+{(int)c:X4} is missing");
                    var bits = glyph.Codepoint;
                    Assert.Equal((uint)c, bits >> 6);
                    Assert.Equal(1u, (bits >> 2) & 0xF);
                    Assert.True(glyph.AdvanceX > size * 0.5f, $"U+{(int)c:X4} advances {glyph.AdvanceX}");
                    Assert.True((bits & 2) != 0, $"U+{(int)c:X4} draws nothing");
                }
                var latin = baked.FindGlyphNoFallback('A');
                Assert.False(latin.IsNull());
                Assert.Equal((uint)'A', latin.Codepoint >> 6);
                Assert.Equal(0u, (latin.Codepoint >> 2) & 0xF);

                // The Japanese face covers Japanese only: Cyrillic, symbols and emoji come from the primary font or not
                // at all (JetBrains Mono has its own Cyrillic), so anything else still shows the primary's fallback.
                foreach (var c in new uint[] { 0x0416, 0x2604, 0x26CF, 0x1F600 })
                {
                    var other = baked.FindGlyphNoFallback(c);
                    Assert.True(other.IsNull() || ((other.Codepoint >> 2) & 0xF) == 0, $"U+{c:X4} came from the Japanese face");
                }
                // JetBrains Mono has its own U+FFFD, which stays its fallback.
                Assert.Equal(i == all.Length - 1 ? 0xFFFDu : '?', font.FallbackChar);

                // The regression: the name "メノ" measures as its two full width Japanese glyphs, wider than two
                // fallback glyphs, on the primary font's line. The FreeType loader fits each source's ascent and descent
                // to the pixel size, so a Noto Sans JP em is about 0.69 of it.
                var me = baked.FindGlyphNoFallback('メ').AdvanceX;
                Assert.Equal(me, baked.FindGlyphNoFallback('ノ').AdvanceX);
                Assert.InRange(me, size * 0.6f, size * 0.8f);
                var name = Kit.Measure(font, Theme.FontBody, "メノ"u8);
                var fallback = Kit.Measure(font, Theme.FontBody, "??"u8);
                Assert.Equal(2 * me, name.X, 0.01f);
                Assert.True(name.X > fallback.X, $"メノ {name.X}, fallback {fallback.X}");
                Assert.Equal(fallback.Y, name.Y);
            }
        }
        finally
        {
            ImGui.Render();
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void WorldRangeHandlesClampCrossingAndRemainUsableInAScrollingPanel(float scale)
    {
        var fonts = ShippedFonts();
        var kit = (UiContext)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UiContext));
        void Field(string name, object value) => typeof(UiContext).GetField("<" + name + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(kit, value);
        Field("Sans", fonts.Sans);
        Field("SansMedium", fonts.SansMedium);
        Field("SansBold", fonts.SansBold);
        Field("Mono", fonts.Mono);
        Field("Scale", scale);
        Field("DeltaTime", 1f / 60f);
        ImGui.GetStyle().FontScaleMain = scale;
        var low = 20f;
        var high = 80f;
        var track = float2.Zero;
        var trackEnd = float2.Zero;
        var open = true;
        var scrollMax = 0f;
        var scroll = 0f;
        var header = float2.Zero;
        void Draw()
        {
            _ui.NewFrame();
            Kit.BeginFrame(kit);
            ImGui.SetNextWindowPos(new float2(20, 20));
            ImGui.SetNextWindowSize(new float2(1000, 500));
            ImGui.Begin("range test"u8, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize);
            ImGui.BeginChild("settings"u8, new float2(960, 300));
            ImGui.SetNextItemOpen(open);
            var expanded = ImGui.CollapsingHeader("Copper"u8);
            header = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            open = expanded;
            if (expanded)
            {
                Kit.RangeSlider("Grade"u8, ref low, ref high, 0, 100, 1, "%", 440);
                track = ImGui.GetItemRectMin();
                trackEnd = ImGui.GetItemRectMax();
                for (var i = 0; i < 20; i++) Kit.Paragraph(fonts.Sans, Theme.FontBody, Theme.Text, "Material details"u8, 440);
            }
            scrollMax = ImGui.GetScrollMaxY();
            scroll = ImGui.GetScrollY();
            ImGui.EndChild();
            ImGui.End();
            ImGui.Render();
        }
        float2 At(float value) => new(track.X + 8 * scale + (trackEnd.X - track.X - 16 * scale) * value / 100, (track.Y + trackEnd.Y) / 2);
        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        Draw(); Draw();
        Assert.True(scrollMax > 0);
        io.AddMousePosEvent(track.X + 25 * scale, track.Y - 10 * scale); Draw();
        io.AddMouseButtonEvent(0, true); Draw();
        io.AddMouseButtonEvent(0, false); Draw();
        for (var i = 0; i < 2; i++)
        {
            io.AddKeyEvent(ImGuiKey.RightArrow, true); Draw();
            io.AddKeyEvent(ImGuiKey.RightArrow, false); Draw();
        }
        Assert.Equal(22, low);
        io.AddMousePosEvent(At(22).X, At(22).Y); Draw();
        io.AddMouseButtonEvent(0, true); Draw();
        io.AddMousePosEvent(At(95).X, At(95).Y); Draw();
        Assert.Equal(80, low);
        Assert.Equal(80, high);
        io.AddMouseButtonEvent(0, false); Draw();
        io.AddMousePosEvent(At(90).X, At(90).Y); Draw();
        io.AddMouseButtonEvent(0, true); Draw();
        io.AddMousePosEvent(At(10).X, At(10).Y); Draw();
        Assert.Equal(low, high);
        io.AddMouseButtonEvent(0, false); Draw();
        io.AddMousePosEvent(header.X, header.Y); Draw();
        io.AddMouseButtonEvent(0, true); Draw();
        io.AddMouseButtonEvent(0, false); Draw();
        Assert.False(open);
        open = true;
        Draw(); Draw();
        io.AddMousePosEvent(500, 250); Draw();
        io.AddMouseWheelEvent(0, -5); Draw(); Draw();
        Assert.True(scroll > 0);
    }

    /// <summary>The interface fonts, loaded into this test's context as the game loads them.</summary>
    private static UiFontSet ShippedFonts()
    {
        var fonts = ImGui.GetIO().Fonts;
        fonts.SetFontLoader(ImGuiFreeType.GetFontLoader());
        return UiFonts.Load(fonts);
    }

    // One GLFW event each, delivered to both listeners exactly as the window callbacks do.
    private void Move(float2 to)
    {
        _ui.Cursor = to;
        _devices.OnCursorPos(new double2(to.X, to.Y));
        UiPointerInput.Position(ImGui.GetIO(), to, _ui.Captured);
    }

    private void Button(GlfwMouseButton button, bool press)
    {
        _devices.OnMouseButton(button, press ? GlfwButtonAction.Press : GlfwButtonAction.Release);
        UiPointerInput.Button(ImGui.GetIO(), (int)button, press, _ui.Captured);
    }

    private void Click(GlfwMouseButton button = GlfwMouseButton.Left)
    {
        Button(button, true);
        Button(button, false);
    }

    private void Wheel(float lines)
    {
        _devices.OnScroll(lines);
        UiPointerInput.Wheel(ImGui.GetIO(), new float2(0, lines), _ui.Captured);
    }

    private void Key(GlfwKey key, bool press) => _devices.OnKey(key, press ? GlfwKeyAction.Press : GlfwKeyAction.Release);

    /// <summary>One frame of <c>App.Run</c>: poll, route, world, interface.</summary>
    private void Frame(Action? poll = null, Func<bool>? shortcut = null)
    {
        _devices.BeginFrame();
        poll?.Invoke();
        var pointerFrame = new PointerFrame { InSpace = true, Focused = true, SurfaceOpen = _surfaceOpen, CommandView = _world.PointerView, InterfaceMode = _interfaceMode };
        _router.Update(pointerFrame);
        var handled = shortcut?.Invoke() ?? false;
        // As App.Run: the sector key after the other interface shortcuts, never consuming the frame's input.
        if (_sectorShown)
            _sector.HandleShortcut(_actions, _devices, _sectorKeyAllowed, ImGui.GetIO().WantTextInput, _router.PointerOverInterface);
        pointerFrame.SurfaceOpen = _surfaceOpen;
        pointerFrame.InterfaceMode = _interfaceMode;
        _router.RefreshCapture(pointerFrame);
        var worldInput = !_surfaceOpen && !handled && (!ImGui.GetIO().WantCaptureKeyboard || _world.HoldsInterfacePress);
        if (_world.Workshop is { Shown: true } workshop)
            worldInput = workshop.InputEnabled(ImGui.GetIO().WantTextInput, _actions, _devices);
        _router.BeginWorldMouse(worldInput);
        _world.PointerOverPanel = _router.PointerOverWindow;
        _world.PointerShown = !_router.Captured;
        _world.Update(_snapshot, Bridge, 1f / 60f, worldInput, Screen, Screen, _router.PointerOverInterface);
        _router.EndWorldMouse();
        pointerFrame.CommandView = _world.PointerView;
        _router.RefreshCapture(pointerFrame);

        PlanNotices();
        if (_mapShown)
        {
            DrawMapSurface();
            ImGui.Render();
            return;
        }

        DrawFloating();
        _drawOver?.Invoke();
        DrawTipPanel();
        DrawNoticePanel();
        DrawCommandCourseMenu();
        // As the editor screen does before its panels: a press on one ends a turn, keeping it.
        _world.EndPartRotationOnPanelPress();
        DrawPalette();
        // The editor's context menu last among the editor's windows, as the editor screen draws it: the production panel.
        if (_editorMenu is { } menuPanel && _world.Editor is { Shown: true, Draft: { } menuDraft })
        {
            Kit.BeginFrame(_tipKit!);
            menuPanel.Draw(_world.Editor, menuDraft, _devices.MousePosition);
        }

        // The part workshop's options panel after its other windows, as the workshop screen draws it: the production panel.
        if (_workshopMenu is { } optionsPanel && _world.Workshop is { Shown: true } optionsWorkshop)
        {
            Kit.BeginFrame(_tipKit!);
            optionsPanel.Draw(optionsWorkshop);
        }

        // The quick buttons, drawn after the world as ScreenHost draws them.
        ImGui.SetNextWindowPos(ButtonMin);
        ImGui.SetNextWindowSize(ButtonSize);
        ImGui.Begin("##quickbar"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.SetCursorScreenPos(ButtonMin);
        if (ImGui.InvisibleButton("##players"u8, ButtonSize))
            _buttonClicks++;
        ImGui.End();
        ImGui.Render();
    }

    // The command view's course menu as ScreenHost draws it, without the drawing: the same window, rows and
    // actions, from the world's own menu state and plan, and what its rows did.
    private bool _courseMenuShown;
    private int _courseMoves;
    private int _courseJumps;

    private void DrawCommandCourseMenu()
    {
        var menu = _world.CourseMenu;
        if (!_courseMenuShown || !menu.IsOpen)
            return;
        var size = MapCourseMenu.Size(1f);
        var shown = MapCourseMenu.Shown(MapCourseMenu.Place(menu.At, size, Screen, 1f), _world.Time - menu.OpenedAt, 1f);
        MapCourseMenu.BeginFree("##coursemenu"u8, shown, size);
        var rowSize = MapCourseMenu.RowSize(size, 1f);
        var plan = _world.PlanJump(menu.Target);
        var acted = false;
        if (MapCourseMenu.Item("Move here"u8, MapCourseMenu.RowMin(shown, 0, 1f), rowSize) && plan.Ships > 0)
        {
            _world.OrderMoveSelected(Bridge, menu.Target);
            _courseMoves++;
            acted = true;
        }

        if (MapCourseMenu.Item("Jump here"u8, MapCourseMenu.RowMin(shown, 1, 1f), rowSize) && plan.Ready > 0)
        {
            _world.OrderJump(Bridge, menu.Target);
            _courseJumps++;
            acted = true;
        }

        MapCourseMenu.End();
        if (acted)
            menu.Close();
    }

    private float2 CourseRow(int row)
    {
        var menu = _world.CourseMenu;
        var size = MapCourseMenu.Size(1f);
        var shown = MapCourseMenu.Shown(MapCourseMenu.Place(menu.At, size, Screen, 1f), _world.Time - menu.OpenedAt, 1f);
        return MapCourseMenu.RowMin(shown, row, 1f) + MapCourseMenu.RowSize(size, 1f) * 0.5f;
    }

    // A part card of the editor's part list, submitted with the production helper after the world as ScreenHost
    // submits it, a search field like the list's and a shape button handed back as the list's buttons are. As
    // BeginEditorPanel does, the items sit in a child body of a window without keyboard navigation: the child keeps
    // navigation, so a click in it claims the keyboard until it is handed back.
    private bool _paletteShown;
    private int _palettePart;
    private readonly ImInputString _paletteSearch = new(48);
    private static readonly float2 PaletteMin = new(20, 120);
    private static readonly float2 CardSize = new(220, 70);
    private static readonly float2 OverCard = PaletteMin + new float2(110, 35);
    private static readonly float2 OverSearch = PaletteMin + new float2(110, 90);
    private static readonly float2 OverShapeBox = PaletteMin + new float2(110, 122);

    private void DrawPalette()
    {
        if (!_paletteShown)
            return;
        var size = new float2(CardSize.X, CardSize.Y + 70);
        ImGui.SetNextWindowPos(PaletteMin);
        ImGui.SetNextWindowSize(size);
        ImGui.Begin("##editorparts"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoScrollbar);
        ImGui.SetCursorScreenPos(PaletteMin);
        ImGui.BeginChild("##editorpartsbody"u8, size, ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar);
        ImGui.SetCursorScreenPos(PaletteMin);
        ImGui.PushID(_palettePart);
        EditorPalette.Card(_palettePart, CardSize, _world.Editor);
        ImGui.PopID();
        ImGui.SetCursorScreenPos(PaletteMin + new float2(0, CardSize.Y + 10));
        ImGui.SetNextItemWidth(CardSize.X);
        ImGui.InputText("##partsearch"u8, _paletteSearch.Buffer, ImGuiInputTextFlags.NoUndoRedo);
        ImGui.SetCursorScreenPos(PaletteMin + new float2(0, CardSize.Y + 40));
        if (EditorPalette.HandBack(ImGui.InvisibleButton("##shapebox"u8, new float2(CardSize.X, 24))))
            _world.Editor.SetPartShape(BlockShape.Box);
        ImGui.EndChild();
        ImGui.End();
    }

    private FloatingInput FloatingMode => _floatingFull ? FloatingInput.Full : _router.Captured ? FloatingInput.Passive : FloatingInput.Pointer;

    /// <summary>The social window as ScreenHost submits it, without the drawing: title bar, body and an optional field.</summary>
    private void DrawFloating()
    {
        if (_floating is not { } window)
            return;
        var input = FloatingMode;
        // As ScreenHost does: the heads-up markers reserve the window's place first, then the window is drawn.
        _floatingReserved = window.Prepare(FloatingSize, FloatingAt, _floatingDisplay, _floatingScale, input);
        var frame = window.Begin("##testwindow"u8, FloatingSize, FloatingAt, _floatingDisplay, _floatingScale, input, true);
        var position = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        _floatingDrawn = new HudRect(position.X, position.Y, position.X + size.X, position.Y + size.Y);
        Assert.Equal(frame.Min, position);
        if (frame.Close)
            _floatingCloses++;
        ImGui.BeginChild("##body"u8, frame.Size - new float2(0, frame.Title), ImGuiChildFlags.None, FloatingWindow.ChildFlags(input));
        if (_floatingField)
            ImGui.InputText("##field"u8, _floatingText.Buffer);
        if (_cargoPane is { } cargoView)
        {
            cargoView.Update(_snapshot);
            var hull = _snapshot.Hulls[_snapshot.OwnHull];

            // The tab strip as ScreenHost draws it: the production rectangles, a press sets the window's tab.
            var stripAt = ImGui.GetCursorScreenPos();
            var stripWidth = ImGui.GetContentRegionAvail().X;
            for (var i = 0; i < OreHoldView.TabCount; i++)
            {
                var rect = OreHoldView.TabRect((CargoTab)i, stripWidth, _floatingScale, CargoWindowLook.Current);
                var tabMin = stripAt + new float2(rect.X, rect.Y);
                _cargoTabAt[i] = tabMin + new float2(rect.Width, rect.Height) * 0.5f;
                ImGui.SetCursorScreenPos(tabMin);
                ImGui.PushID(i);
                if (ImGui.InvisibleButton("##ctab"u8, new float2(rect.Width, rect.Height)))
                    window.Tab = i;
                ImGui.PopID();
            }

            ImGui.SetCursorScreenPos(stripAt);
            ImGui.Dummy(new float2(stripWidth, OreHoldView.TabRect(CargoTab.Containers, stripWidth, _floatingScale, CargoWindowLook.Current).Height + 8f));
            if (OreHoldView.TabOf(window.Tab) == CargoTab.Ore)
            {
                cargoView.ClearSelection();
                ImGui.EndChild();
                FloatingWindow.End();
                return;
            }

            var origin = ImGui.GetCursorScreenPos();
            cargoView.Layout(hull.Cargo.Span, ImGui.GetContentRegionAvail().X, _floatingScale);
            var tiles = cargoView.Tiles;
            for (var i = 0; i < tiles.Length; i++)
            {
                var t = tiles[i];
                var min = origin + new float2(t.X, t.Y);
                if (i == 1)
                    _cargoTileClickAt = min + new float2(t.Width, t.Height) * 0.5f;
                ImGui.SetCursorScreenPos(min);
                ImGui.PushID(i);
                if (ImGui.InvisibleButton("##ctile"u8, new float2(t.Width, t.Height)))
                    cargoView.Select(i);
                ImGui.PopID();
            }
            if (cargoView.SelectedIndex >= 0 && !cargoView.InFtlTransit)
            {
                var btnPos = origin + new float2(0, 120);
                var btnSize = new float2(140, 24);
                _cargoJettisonAt = btnPos + btnSize * 0.5f;
                ImGui.SetCursorScreenPos(btnPos);
                if (ImGui.InvisibleButton("##cjettison"u8, btnSize))
                    Bridge.JettisonCargo(hull.Id, hull.Cargo.Span[cargoView.SelectedIndex].Rack, cargoView.SelectedIndex, _snapshot.OwnCargoTick, JettisonMode.KeepClaim);
            }
        }
        ImGui.EndChild();
        FloatingWindow.End();
    }

    private float2 TitleOf(FloatingWindow window) => window.Min + new float2(60, FloatingWindow.TitleHeight * 0.5f);

    private static float2 PinOf(FloatingWindow window) =>
        CloseOf(window) - new float2(FloatingWindow.ButtonSize + Theme.Space1, 0);

    private static float2 CloseOf(FloatingWindow window)
    {
        var inset = (FloatingWindow.TitleHeight - FloatingWindow.ButtonSize) * 0.5f;
        return new float2(window.Min.X + FloatingSize.X - inset - FloatingWindow.ButtonSize * 0.5f, window.Min.Y + inset + FloatingWindow.ButtonSize * 0.5f);
    }

    private float2 FieldOf(FloatingWindow window) => window.Min + new float2(40, FloatingWindow.TitleHeight + 10);

    // The tip panel as ScreenHost draws it with the production helpers: placed from its anchor, then drawn, taking
    // input unless the pointer is hidden for flight.
    private TipBoard? _tipBoard;
    private TipCatalogue? _tipCatalogue;
    private ClientSettings? _tipSettings;
    private UiContext? _tipKit;
    private float _tipScale = 1f;
    private HudRect _tipRect;

    private void UseTips(float scale = 1f)
    {
        var fonts = ShippedFonts();
        var kit = (UiContext)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(UiContext));
        void Field(string name, object value) => typeof(UiContext).GetField("<" + name + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(kit, value);
        Field("Sans", fonts.Sans);
        Field("SansMedium", fonts.SansMedium);
        Field("SansBold", fonts.SansBold);
        Field("Mono", fonts.Mono);
        Field("Scale", scale);
        Field("DeltaTime", 1f / 60f);
        ImGui.GetStyle().FontScaleMain = scale;
        _tipKit = kit;
        _tipScale = scale;
        _tipSettings = new ClientSettings();
        _tipCatalogue = TipCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "tips.json"), _actions);
        _tipBoard = new TipBoard(_tipCatalogue, _tipSettings);
    }

    private void DrawTipPanel()
    {
        if (_tipBoard is not { Active: true } board)
            return;
        Kit.BeginFrame(_tipKit!);
        var tip = board.Current;
        var size = TipPanel.Measure(_tipCatalogue!, tip, Screen.X);
        var onDialog = tip.Anchor.Region == TipRegion.NewShipDialog && _newShip.Open;
        var onConsole = tip.Anchor.Region == TipRegion.Console;
        var known = tip.Anchor.Region == TipRegion.Screen || onDialog || onConsole;
        // The console's cluster with all three module chips, as the production host works it out.
        var strip = ModuleLook.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "modules.json")).Strip;
        var area = onDialog ? NewShipDialog.Panel(Screen, _tipScale) : onConsole ? ScreenHost.ConsoleArea(Screen, _tipScale, 3, strip) : default;
        var shift = board.Shift(tip.Anchor, known);
        // As ScreenHost.PlanTip: a title bar held last frame moves the panel by this frame's pointer movement.
        if (_tipDragging && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            shift = TipPlacement.Dragged(tip.Anchor, known, area, size, Screen, _tipScale, shift, ImGui.GetIO().MouseDelta);
            board.SetShift(tip.Anchor, known, shift);
        }

        var at = TipPlacement.Place(tip.Anchor, known, area, size, Screen, _tipScale, shift);
        _tipRect = new HudRect(at.X, at.Y, at.X + size.X, at.Y + size.Y);
        _tipDragging = TipPanel.Draw(board, _tipCatalogue!, _tipRect, !_router.Captured);
        board.Dragging = _tipDragging;
    }

    private bool _tipDragging;

    // The notice stack as ScreenHost draws it with the production helpers: laid out from the board, drawn, and its
    // presses applied, taking input unless the pointer is hidden for flight.
    private NoticeBoard? _noticeBoard;
    private readonly float[] _noticeHeights = new float[NoticeBoard.MaxVisible];
    private HudRect _noticeRect;
    private int _noticeGasOpens;
    private int _noticeChartsOpens;
    private int _noticeCargoOreOpens;

    private void UseNotices(float scale = 1f)
    {
        UseTips(scale);
        _noticeBoard = new NoticeBoard(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"), _actions));
    }

    private void PlanNotices()
    {
        _noticeRect = default;
        if (_noticeBoard is not { } board)
            return;
        board.Update(1f / 60f);
        if (board.Visible == 0)
            return;
        Kit.BeginFrame(_tipKit!);
        _noticeRect = NoticePanel.Layout(board, Screen.X - Kit.Px(Theme.Space5), HudLayout.Top(_tipScale), Screen.Y, _noticeHeights);
    }

    private void DrawNoticePanel(bool overMap = false)
    {
        if (_noticeBoard is not { Visible: > 0 } board)
            return;
        Kit.BeginFrame(_tipKit!);
        var result = NoticePanel.Draw(board, _noticeRect, _noticeHeights, !_router.Captured, overMap ? () => _map.Claim() : null);
        if (result.ClosedRow >= 0)
        {
            board.Close(result.ClosedRow);
        }
        else if (result.ActionRow >= 0)
        {
            var action = board.NoticeAt(result.ActionRow).Action;
            board.Close(result.ActionRow);
            _noticeGasOpens += action == NoticeAction.OpenGasWindow ? 1 : 0;
            _noticeChartsOpens += action == NoticeAction.OpenChartsWindow ? 1 : 0;
            _noticeCargoOreOpens += action == NoticeAction.OpenCargoOreWindow ? 1 : 0;
        }
    }

    /// <summary>The middle of a notice's body, and of its X, in the row <paramref name="row"/> from the top.</summary>
    private float2 NoticeBody(int row)
    {
        var top = _noticeRect.Top;
        for (var i = 0; i < row; i++)
            top += _noticeHeights[i] + 8f * _tipScale;
        return new float2(_noticeRect.Left + 40f * _tipScale, top + _noticeHeights[row] * 0.5f);
    }

    private float2 NoticeClose(int row) => NoticeBody(row) with { X = _noticeRect.Right - 14f * _tipScale };

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void APressOnANoticeRunsItsActionOrClosesItAndNeverReachesTheWorld(float scale)
    {
        UseNotices(scale);
        _world.SetMode(ViewMode.Command);
        _world.SelectAllOwned();
        Frame();
        Frame();
        var owned = _world.Selection.Length;
        Assert.True(owned > 0);
        var board = _noticeBoard!;

        // The gas notice's body runs its action and closes it; the selection is untouched.
        board.Post(NoticeKinds.GasResults);
        Frame();
        Frame();
        ClickAt(NoticeBody(0));
        Assert.Equal(1, _noticeGasOpens);
        Assert.Equal(owned, _world.Selection.Length);
        for (var i = 0; i < 40; i++)
            Frame();
        Assert.Equal(0, board.Count);

        // The ore notice opens the Cargo window on its ORE tab.
        board.Post(NoticeKinds.OreBinsFull);
        Frame();
        Frame();
        ClickAt(NoticeBody(0));
        Assert.Equal(1, _noticeCargoOreOpens);
        for (var i = 0; i < 40; i++)
            Frame();
        Assert.Equal(0, board.Count);

        // A notice with no action: its body does nothing, its X closes it. Newest on top, so row 0.
        board.Post(NoticeKinds.AsteroidResults);
        board.Post(NoticeKinds.SectorCharted);
        Frame();
        Frame();
        Assert.Equal(NoticeKinds.SectorCharted, board.NoticeAt(0).Id);
        ClickAt(NoticeBody(1));
        Assert.Equal(2, board.Count);
        Assert.Equal(owned, _world.Selection.Length);
        ClickAt(NoticeClose(0));
        Assert.Equal(0, _noticeChartsOpens);
        Assert.Equal(owned, _world.Selection.Length);
        for (var i = 0; i < 40; i++)
            Frame();
        Assert.Equal(1, board.Count);
        Assert.Equal(NoticeKinds.AsteroidResults, board.NoticeAt(0).Id);

        // The panel gone, the same spot is the world's again.
        ClickAt(NoticeClose(0));
        for (var i = 0; i < 40; i++)
            Frame();
        Assert.Equal(0, board.Count);
        ClickAt(EmptySpace);
        Assert.Equal(0, _world.Selection.Length);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void AClickOnTheActionGroupStripIsItsOwnAndNeverReachesTheWorld(float scale)
    {
        UseTips(scale);
        _world.SetMode(ViewMode.Command);
        _world.SelectAllOwned();
        Frame();
        Frame();
        var owned = _world.Selection.Length;
        Assert.True(owned > 0);

        // Groups 1 (on, firing) and 2 (cutting) and 0 (the tenth), as the production host places them over the chips.
        var strip = new ActionGroupStrip();
        strip.Begin();
        strip.Add(1, false);
        strip.Add(2, true);
        strip.Add(10, false);
        strip.End(ActionGroups.Bit(1), true);
        var keys = new ActionGroupKeys();
        keys.Update(_actions);
        var look = ActionGroupLook.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "action_groups.json"));
        var modules = ModuleLook.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "modules.json")).Strip;
        var rect = ScreenHost.ActionGroupsRect(Screen, scale, strip.Count, 3, modules, look, out var cellWidth);
        var presses = new List<int>();
        var hovered = new List<int>();
        _drawOver = () =>
        {
            Kit.BeginFrame(_tipKit!);
            var result = ActionGroupPanel.DrawStrip(strip, keys, rect, cellWidth, look);
            if (result.Pressed != 0) presses.Add(result.Pressed);
            if (result.Hovered != 0) hovered.Add(result.Hovered);
        };

        var second = ActionGroupStrip.CellRect(rect, 1, cellWidth, MathF.Round(look.Gap * scale));
        ClickAt(new float2((second.Left + second.Right) * 0.5f, (second.Top + second.Bottom) * 0.5f));
        Assert.Equal([2], presses);
        Assert.Contains(2, hovered);
        Assert.Equal(owned, _world.Selection.Length);

        // Between two cells, and anywhere else, the press is the world's again.
        presses.Clear();
        ClickAt(EmptySpace);
        Assert.Empty(presses);
        Assert.Equal(0, _world.Selection.Length);
        _drawOver = null;
    }

    [Fact]
    public void ANoticeHeldByThePointerStaysAndOneLeftAloneLeaves()
    {
        UseNotices();
        _world.SetMode(ViewMode.Command);
        Frame();
        var board = _noticeBoard!;
        board.Post(NoticeKinds.ModuleCancelled);
        Frame();
        Frame();
        Frame(() => Move(NoticeBody(0)));
        for (var i = 0; i < 480; i++)
            Frame();
        Assert.Equal(1, board.Count);
        Assert.True(board.AgeAt(0) < 0.2f);
        Frame(() => Move(EmptySpace));
        for (var i = 0; i < 480; i++)
            Frame();
        Assert.Equal(0, board.Count);
    }

    [Fact]
    public void InFlightANoticeTakesNothingAndTheHullStillFlies()
    {
        UseNotices();
        var board = _noticeBoard!;
        board.Post(NoticeKinds.GasResults);
        Frame();
        Frame();
        Assert.True(_router.Captured);
        Assert.False(ImGui.GetIO().WantCaptureMouse);
        Bridge.Consume(out _, out _);
        Frame(() => Key(GlfwKey.W, true));
        Assert.True(Sent().Forward > 0);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.Equal(1, board.Count);

        // It times out as it was: nothing held it, and a press never reached it.
        for (var i = 0; i < 480; i++)
            Frame();
        Assert.Equal(0, board.Count);
        Assert.Equal(0, _noticeGasOpens);
    }

    [Fact]
    public void ANoticeOverTheMapTakesThePressAndTheMapNeverSeesIt()
    {
        UseNotices();
        OpenMap();
        var board = _noticeBoard!;
        board.Post(NoticeKinds.GasResults);
        Frame();
        Frame();
        ClickAt(NoticeBody(0));
        Assert.Equal(1, _noticeGasOpens);
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
    }

    /// <summary>Presses at <paramref name="from"/>, moves to <paramref name="to"/> in steps and lets go.</summary>
    private void DragTip(float2 from, float2 to)
    {
        Frame(() => Move(from));
        Frame();
        Frame(() => Button(GlfwMouseButton.Left, true));
        for (var i = 1; i <= 6; i++)
        {
            var at = from + (to - from) * (i / 6f);
            Frame(() => Move(at));
        }

        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
    }

    /// <summary>A step of <paramref name="length"/> pixels from the panel toward the middle of the screen, where there is room to go.</summary>
    private float2 TowardCentre(float length) => new(
        (_tipRect.Left + _tipRect.Right) * 0.5f < Screen.X * 0.5f ? length : -length,
        (_tipRect.Top + _tipRect.Bottom) * 0.5f < Screen.Y * 0.5f ? length : -length);

    private float2 TipGrip => new(TipPoint(_tipRect).X, _tipRect.Top + 8f * _tipScale);

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void DraggingATipsTitleBarMovesItKeepsItOnScreenAndRemembersWhereItWent(float scale)
    {
        UseTips(scale);
        _surfaceOpen = true;
        Frame(() => Move(EmptySpace));
        var board = _tipBoard!;
        board.Fire(TipTriggers.CommandViewOpened);
        Frame();
        Frame();
        var home = new float2(_tipRect.Left, _tipRect.Top);
        var count = board.Count;

        DragTip(TipGrip, TipGrip + TowardCentre(80));
        var moved = new float2(_tipRect.Left, _tipRect.Top);
        Assert.True(MathF.Abs(moved.X - home.X) > 60);
        Assert.True(MathF.Abs(moved.Y - home.Y) > 60);
        // A drag is not a press on a button: the stack and the tick are as they were.
        Assert.Equal(count, board.Count);
        Assert.Equal(0, board.Index);
        Assert.False(board.DontShowAgain);
        Assert.True(board.Active);

        // The place is saved once the title bar is let go, under the anchor.
        Assert.Single(_tipSettings!.TipPositions);
        Assert.True(board.TakeChanged());

        // Another tip at the same anchor shows where the player put it.
        board.Close();
        board.Fire(TipTriggers.CommandViewOpened);
        Frame();
        Frame();
        Assert.Equal(moved, new float2(_tipRect.Left, _tipRect.Top));

        // Dragged far past every edge it stops inside the screen.
        DragTip(TipGrip, new float2(-4000, -4000));
        Assert.True(_tipRect.Left >= 0 && _tipRect.Top >= 0);
        DragTip(TipGrip, new float2(9000, 9000));
        Assert.True(_tipRect.Right <= Screen.X && _tipRect.Bottom <= Screen.Y);

        // A smaller window keeps the saved shift on screen.
        var tip = board.Current;
        var shift = board.Shift(tip.Anchor, true);
        var size = new float2(_tipRect.Width, _tipRect.Height);
        var small = size + new float2(160, 240) * _tipScale;
        var placed = TipPlacement.Place(tip.Anchor, true, default, size, small, _tipScale, shift);
        Assert.True(placed.X >= 0 && placed.Y >= 0 && placed.X + size.X <= small.X && placed.Y + size.Y <= small.Y);

        // Reset tips puts it back.
        board.Reset();
        Assert.Empty(_tipSettings.TipPositions);
        Assert.True(board.TakeChanged());
        Frame();
        Frame();
        Assert.Equal(home, new float2(_tipRect.Left, _tipRect.Top));
    }

    [Fact]
    public void ADragOfTheButtonsOrTheTickMovesNothingAndTheWorldNeverSeesATitleDrag()
    {
        UseTips();
        _world.SetMode(ViewMode.Command);
        _world.SelectAllOwned();
        Frame();
        Frame();
        var owned = _world.Selection.Length;
        var board = _tipBoard!;
        board.Fire(TipTriggers.CommandViewOpened);
        Frame();
        Frame();
        var home = new float2(_tipRect.Left, _tipRect.Top);
        var count = board.Count;

        DragTip(TipPoint(TipRows().Close), TipPoint(TipRows().Close) + new float2(-200, -150));
        Assert.Equal(home, new float2(_tipRect.Left, _tipRect.Top));
        Assert.True(board.Active);
        DragTip(TipPoint(TipRows().Next), TipPoint(TipRows().Next) + new float2(-200, -150));
        DragTip(TipPoint(TipRows().Check), TipPoint(TipRows().Check) + new float2(-200, -150));
        Assert.Equal(home, new float2(_tipRect.Left, _tipRect.Top));
        Assert.Equal(count, board.Count);
        Assert.False(board.DontShowAgain);
        Assert.Empty(_tipSettings!.TipPositions);

        // A drag from the title bar across the world neither box-selects nor clears the selection.
        DragTip(TipGrip, EmptySpace);
        Assert.Equal(owned, _world.Selection.Length);
        Assert.True(board.Active);
    }

    [Fact]
    public void InFlightTheTitleBarCannotBeDraggedUntilThePointerIsShown()
    {
        UseTips();
        var board = _tipBoard!;
        board.Fire(TipTriggers.CommandViewOpened);
        Frame();
        Frame();
        Assert.True(_router.Captured);
        var home = new float2(_tipRect.Left, _tipRect.Top);
        DragTip(TipGrip, TipGrip + TowardCentre(80));
        Assert.Equal(home, new float2(_tipRect.Left, _tipRect.Top));
        Assert.Empty(_tipSettings!.TipPositions);

        Frame(() => Key(GlfwKey.LeftShift, true));
        DragTip(TipGrip, TipGrip + TowardCentre(80));
        Assert.True(MathF.Abs(_tipRect.Left - home.X) > 60);
    }

    private float2 TipPoint(in HudRect rect) => new((rect.Left + rect.Right) * 0.5f, (rect.Top + rect.Bottom) * 0.5f);

    private TipPanel.Rows TipRows() => TipPanel.RowsOf(_tipCatalogue!, _tipBoard!.Count > 1, _tipRect);

    private void ClickAt(float2 point)
    {
        Frame(() => Move(point));
        Frame();
        Frame(() => Click());
        Frame();
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void ATipStackShowsOneAtATimeNextGoesRoundAndClosingWithoutTheTickBringsItBack(float scale)
    {
        UseTips(scale);
        _surfaceOpen = true;
        Frame(() => Move(EmptySpace));
        var board = _tipBoard!;
        Assert.Equal(3, board.Fire(TipTriggers.CommandViewOpened));
        Frame();
        Frame();
        Assert.Equal(0, board.Index);
        Assert.True(_tipRect.Width > 0);

        var seen = new List<string> { board.Current.Id };
        for (var i = 0; i < 3; i++)
        {
            // Cards differ in height, and on a short display the panel is held at the top, so the Next button moves.
            Frame();
            ClickAt(TipPoint(TipRows().Next));
            seen.Add(board.Current.Id);
        }

        Assert.Equal(["command-select", "command-jump", "command-fog", "command-select"], seen);

        ClickAt(TipPoint(TipRows().Close));
        Assert.False(board.Active);
        Assert.Empty(_tipSettings!.HiddenTips);
        Assert.Equal(3, board.Fire(TipTriggers.CommandViewOpened));
    }

    [Fact]
    public void TheTickHidesATipForeverAndResetBringsItBack()
    {
        UseTips();
        _surfaceOpen = true;
        Frame(() => Move(EmptySpace));
        var board = _tipBoard!;
        board.Fire(TipTriggers.EnergyLow);
        Frame();
        Frame();
        ClickAt(TipPoint(TipRows().Check));
        Assert.True(board.DontShowAgain);
        ClickAt(TipPoint(TipRows().Check));
        Assert.False(board.DontShowAgain);
        ClickAt(TipPoint(TipRows().Check));
        ClickAt(TipPoint(TipRows().Close));
        Assert.False(board.Active);
        Assert.Equal(["energy-low"], _tipSettings!.HiddenTips);
        Assert.Equal(0, board.Fire(TipTriggers.EnergyLow));

        board.Reset();
        Assert.Equal(1, board.Fire(TipTriggers.EnergyLow));
    }

    [Fact]
    public void InFlightATipTakesNothingUntilThePointerIsShownAndNeverStopsTheHull()
    {
        UseTips();
        var board = _tipBoard!;
        board.Fire(TipTriggers.ShieldOffline);
        Frame();
        Frame();
        Assert.True(_router.Captured);
        Assert.False(ImGui.GetIO().WantCaptureMouse);
        Bridge.Consume(out _, out _);

        // Hidden pointer: W and boost fly the hull and the panel takes no press.
        Frame(() =>
        {
            Key(GlfwKey.W, true);
            Key(GlfwKey.Space, true);
        });
        Assert.True(Sent().Forward > 0);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.True(board.Active);

        // Shift shows the pointer: Close works, and the flight keys still reach the hull afterwards.
        Frame(() => Key(GlfwKey.LeftShift, true));
        ClickAt(TipPoint(TipRows().Close));
        Assert.False(_router.Captured);
        Assert.False(board.Active);
        Bridge.Consume(out _, out _);
        Frame();
        Assert.True(Sent().Forward > 0);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);

        // Letting go of Shift gives the pointer back to flight: the tip never kept it.
        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame();
        Assert.True(_router.Captured);
    }

    [Fact]
    public void AContainerInAnOwnRackIsDescribedOnlyUnderAShownPointer()
    {
        ref var hull = ref _snapshot.Hulls[_snapshot.OwnHull];
        var design = _snapshot.Content.Designs[hull.Design];
        var rack = Array.FindIndex(design.Types, type => type.Cargo > 0);
        Assert.True(rack >= 0);
        var held = new HoldContainer(rack, 1, 1, 500, 90, default);
        hull.Cargo = new[] { held };
        Frame();
        Frame();
        var pose = ContainerHover.StowedPose(design, _world.DrawnPosition(hull), _world.OwnOrientation, 1, held, _snapshot.Content.Cargo);
        Assert.True(_world.ProjectDisc(pose.Position, 0, out var at, out _, out _));

        // Hidden pointer: the flight reticle hovers nothing, whatever the stale mouse position says.
        Frame(() => Move(at));
        Frame();
        Assert.True(_router.Captured);
        Assert.False(_world.HoverContainer.Any);

        // Shift shows the pointer: the container under it is described, from its own record.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Move(at));
        Frame();
        Assert.False(_router.Captured);
        Assert.Equal(HoverKind.Stowed, _world.HoverContainer.Kind);
        Assert.Equal(1, _world.HoverContainer.Resource);
        Assert.Equal(500, _world.HoverContainer.Amount);
        Assert.Equal(90, _world.HoverContainer.Hull);

        // The pointer elsewhere hovers nothing; back on it, and Shift let go, nothing again.
        Frame(() => Move(new float2(2, 2)));
        Frame();
        Assert.False(_world.HoverContainer.Any);
        Frame(() => Move(at));
        Frame();
        Assert.True(_world.HoverContainer.Any);

        // The part workshop over the world is an editor: nothing of the world under it is described, even where
        // its camera sees the container.
        _world.OpenWorkshop();
        Frame();
        Assert.True(_world.BuildingParts);
        Assert.True(_world.ProjectDisc(pose.Position, 0, out var seen, out _, out _));
        Frame(() => Move(seen));
        Frame();
        Assert.False(_world.HoverContainer.Any);
        _world.Workshop!.Shown = false;
        Frame(() => Move(at));
        Frame();
        Assert.True(_world.HoverContainer.Any);

        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame();
        Assert.False(_world.HoverContainer.Any);
    }

    [Fact]
    public void APressOnATipNeverReachesTheWorld()
    {
        UseTips();
        _world.SetMode(ViewMode.Command);
        _world.SelectAllOwned();
        Frame();
        Frame();
        var owned = _world.Selection.Length;
        Assert.True(owned > 0);

        // Control: a click on empty space in the command view clears the selection.
        ClickAt(EmptySpace);
        Assert.Equal(0, _world.Selection.Length);
        _world.SelectAllOwned();
        Assert.Equal(owned, _world.Selection.Length);

        // With a tip there, a click on its text, its tick, Next and Close leaves it alone.
        var board = _tipBoard!;
        board.Fire(TipTriggers.CommandViewOpened);
        Frame();
        Frame();
        ClickAt(new float2(TipPoint(_tipRect).X, _tipRect.Top + 12));
        Assert.Equal(owned, _world.Selection.Length);
        ClickAt(TipPoint(TipRows().Check));
        Assert.Equal(owned, _world.Selection.Length);
        ClickAt(TipPoint(TipRows().Next));
        Assert.Equal(owned, _world.Selection.Length);
        // The tick was set, so Next hid that tip and went on to the one after it.
        Assert.Equal(2, board.Count);
        ClickAt(TipPoint(TipRows().Close));
        Assert.Equal(owned, _world.Selection.Length);
        Assert.False(board.Active);

        // The panel gone, the same click is the world's again.
        ClickAt(EmptySpace);
        Assert.Equal(0, _world.Selection.Length);
    }

    [Fact]
    public void EscapeClosesTheTipBeforeAnythingElseTakesIt()
    {
        UseTips();
        _surfaceOpen = true;
        var board = _tipBoard!;
        board.Fire(TipTriggers.MapOpened);
        Frame();
        Frame();
        var others = 0;

        // As App.Run and ScreenHost order it: the tip reads Escape first, the rest only when it did not take it.
        bool Shortcut()
        {
            if (board.Escape(board.Active, _actions.Pressed(_devices, InputAction.Pause, true)))
                return true;
            if (_actions.Pressed(_devices, InputAction.Pause, true))
                others++;
            return false;
        }

        Frame(() => Key(GlfwKey.Escape, true), Shortcut);
        Assert.False(board.Active);
        Assert.Equal(0, others);
        Frame(() => Key(GlfwKey.Escape, false));

        // With nothing shown the same press is the next surface's.
        Frame(() => Key(GlfwKey.Escape, true), Shortcut);
        Assert.Equal(1, others);
    }

    [Fact]
    public void PickingDropsRetainedMaskWhenCameraAdvancedWithoutARender()
    {
        _world.PrepareRockSelection(_world.CameraPosition, Screen.X / Screen.Y, Prospect.Client.Render.SceneRenderer.MaxInstances);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var slots = (WorldView.SectorSlot[])typeof(WorldView).GetField("_slots", flags)!.GetValue(_world)!;
        slots[0].Drawn[0] = 1;
        var fov = typeof(WorldView).GetField("_tanHalfFov", flags)!;
        fov.SetValue(_world, (float)fov.GetValue(_world)! * 1.1f);
        Frame();
        Assert.Equal(0UL, slots[0].Drawn[0]);
    }

    [Fact]
    public void CrossingSectorsInTransitKeepsBothNamesWithoutAllocating()
    {
        var galaxy = _snapshot.Galaxy!;
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        own.Jump = JumpPhase.Tunnel;
        Frame();
        _world.NavName(own.Position, out _);

        var probe = new AllocationProbe();
        while (probe.Run())
        {
            for (var x = -16; x <= 16; x++)
            {
                var here = new SectorCoord(x, 0, 0);
                var next = here.Offset(1, 0, 0);
                own.PreviousPosition = own.Position = galaxy.CenterOf(here);
                probe.Start();
                _world.Update(_snapshot, Bridge, 1f / 60f, false, Screen, Screen, false);
                var name = _world.NavName(galaxy.CenterOf(next), out var destination);
                probe.Stop();

                Assert.Equal(here, _world.Sector.Coord);
                Assert.Equal(next, destination);
                Assert.Equal(galaxy.NameOf(here), Encoding.UTF8.GetString(_world.SectorName));
                Assert.Equal(galaxy.NameOf(next), Encoding.UTF8.GetString(name));
            }
        }
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void MutedCommandOrbitProtectsFocusAcrossYRowsAndReleasesItAfterPilotBlend()
    {
        Assert.False(_world.SetCommandCapturePose(default, 90000, 0, -0.7f));
        _devices.Muted = true;
        var focus = default(Double3);
        Assert.True(_world.SetCommandCapturePose(focus, 90000, 0, -0.7f));
        Frame();
        var galaxy = _snapshot.Galaxy!;
        var requests = (SectorRequests)typeof(WorldView).GetField("_sectorRequests", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_world)!;
        Assert.Equal(1, galaxy.SectorOf(_world.CameraPosition).Y);
        Assert.True(requests.Contains(default));
        _world.SetCommandCapturePose(focus, 90000, 0, -0.8f);
        Frame();
        Assert.Equal(1, galaxy.SectorOf(_world.CameraPosition).Y);
        Assert.True(requests.Contains(default));
        _world.SetCommandCapturePose(new Double3(400000, 0, 0), 90000, 0, -0.8f);
        Frame();
        Assert.Equal(new SectorCoord(5, 0, 0), requests.Coordinates[0]);
        _world.SetMode(ViewMode.Pilot);
        for (var i = 0; i < 30; i++) Frame();
        Assert.Equal(0, _world.CommandBlend);
        Assert.Equal(75, requests.Coordinates.Length);
        Assert.False(requests.Contains(new SectorCoord(10, 0, 0)));
    }

    [Fact]
    public void BoxSelectionUsesRenderedRockMaskEvenWhenOtherReadyRocksAreInsideBox()
    {
        _jobs.CompleteAll();
        _world.SetMode(ViewMode.Command);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var slots = (WorldView.SectorSlot[])typeof(WorldView).GetField("_slots", flags)!.GetValue(_world)!;
        foreach (var item in slots) Array.Clear(item.Drawn);
        var slot = slots[0];
        slot.Galaxy = _snapshot.Galaxy;
        slot.State = WorldView.SectorSlot.Ready;
        slot.Displaced = true;
        slot.Coord = _snapshot.Galaxy!.SectorOf(_world.CameraPosition);
        var forward = (Vector3)typeof(WorldView).GetField("_forward", flags)!.GetValue(_world)!;
        var local = (_world.CameraPosition + forward * 1000).RelativeTo(_snapshot.Galaxy.CenterOf(slot.Coord));
        slot.Content.Asteroids = [new() { Radius = 100, LocalPosition = local, Rotation = Quaternion.Identity },
            new() { Radius = 100, LocalPosition = local, Rotation = Quaternion.Identity }];
        slot.Content.AsteroidCount = 2;
        slot.Offsets = new Vector3[2];
        slot.Drawn[0] = 2;
        // Remove hull priority from this fixture, so the full-screen box considers rocks.
        var count = _snapshot.HullCount;
        _snapshot.HullCount = 0;
        typeof(WorldView).GetMethod("SelectBox", flags)!.Invoke(_world, [_snapshot, float2.Zero, Screen, false]);
        _snapshot.HullCount = count;
        var selected = (RockRef[])typeof(WorldView).GetField("_selectedRocks", flags)!.GetValue(_world)!;
        Assert.Equal(1, (int)typeof(WorldView).GetField("_selectedRockCount", flags)!.GetValue(_world)!);
        Assert.Equal(new RockRef(slot.Coord, 1), selected[0]);
    }

    /// <summary>
    /// App ends an RTS measurement at the frame of its last sample, and a run that went on after it (the session
    /// closing and saving, or a quit before the script finished) at a time just after it, as here.
    /// </summary>
    [Fact]
    public void RtsMeasurementIsCompleteOnlyWhenItEndsAtTheLastRecordedWorldFrame()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[{\"pilot\":true,\"waitReady\":false,\"hold\":0}]");
            Frame();
            Assert.NotNull(_world.Galaxy);
            var stats = new Prospect.Client.Diagnostics.FrameStats();
            bool Run(float end)
            {
                var capture = new Prospect.Client.Diagnostics.RtsCapture(path);
                Assert.False(capture.Advance(_world, 0, 1f));
                capture.Record(_world, 1f, stats, (int)Screen.X, (int)Screen.Y, true);
                return capture.Report(false, 0, end, 1, 0);
            }

            Assert.True(Run(1f));
            Assert.False(Run(MathF.BitIncrement(1f)));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".csv");
            File.Delete(path + ".csv.meta.json");
        }
    }

    [Fact]
    public void APinnedWindowInFlightTakesNothingAndLeavesWAndBoostToTheHull()
    {
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        _floating = new FloatingWindow { Open = true, Pinned = true };
        Frame();
        Frame();
        Assert.True(_router.Captured);
        Bridge.Consume(out _, out _);

        Frame(() =>
        {
            Key(GlfwKey.W, true);
            Key(GlfwKey.Space, true);
        });
        var sent = Sent();
        Assert.True(sent.Forward > 0);
        Assert.True(sent.Boost);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.False(ImGui.GetIO().WantCaptureMouse);

        // Shift shows the pointer: the pinned window takes a press on its pin, and only the pointer. W and Space,
        // held throughout, still reach the hull once the click is done, as keyboard navigation never rests in it.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Move(PinOf(_floating)));
        Frame();
        Assert.False(_router.Captured);
        Assert.True(_router.PointerOverInterface);
        Frame(() => Click());
        Frame();
        Assert.False(_floating.Pinned);
        Assert.Equal(0, _buttonClicks);
        Bridge.Consume(out _, out _);
        Frame();
        sent = Sent();
        Assert.True(sent.Forward > 0);
        Assert.True(sent.Boost);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
    }

    [Fact]
    public void ADraggedWindowMovesByItsTitleStaysOnScreenAndTakesAClickWhereItNowIs()
    {
        _surfaceOpen = true;
        _floatingFull = true;
        _floating = new FloatingWindow { Open = true };
        Frame(() => Move(EmptySpace));
        Frame();
        var start = _floating.Min;
        Assert.Equal(FloatingAt, start);

        var grab = TitleOf(_floating);
        Frame(() => Move(grab));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Move(grab + new float2(120, 60)));
        Frame(() => Move(grab + new float2(200, 100)));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(start + new float2(200, 100), _floating.Min);

        // The very next poll clicks the close mark where the window now is.
        Frame(() =>
        {
            Move(CloseOf(_floating));
            Click();
        });
        Frame();
        Assert.Equal(1, _floatingCloses);

        // Dragged far past the top left, the title bar stays on screen and under the navigation bar.
        grab = TitleOf(_floating);
        Frame(() => Move(grab));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Move(grab - new float2(2000, 2000)));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(new float2(FloatingWindow.Margin, HudLayout.TopBarBottom(1f) + FloatingWindow.Margin), _floating.Min);
    }

    [Fact]
    public void DuringAHeldDragTheMarkersReserveExactlyWhereTheWindowIsDrawn()
    {
        _surfaceOpen = true;
        _floatingFull = true;
        _floating = new FloatingWindow { Open = true };
        Frame(() => Move(EmptySpace));
        Frame();
        var start = _floating.Min;
        var grab = TitleOf(_floating);
        Frame(() => Move(grab));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.Equal(start, _floating.Min);

        // Every frame of the drag: the reservation is the drawn rectangle, and each motion moves it exactly once.
        for (var step = 1; step <= 5; step++)
        {
            Frame(() => Move(grab + new float2(40, 25) * step));
            Assert.Equal(_floatingReserved, _floatingDrawn);
            Assert.Equal(start + new float2(40, 25) * step, _floating.Min);
        }

        // The window shrinks under the held drag, then the interface scale doubles: still one rectangle, on screen.
        _floatingDisplay = new float2(700, 420);
        Frame(() => Move(grab + new float2(240, 150)));
        Assert.Equal(_floatingReserved, _floatingDrawn);
        Assert.True(_floatingDrawn.Right <= 700 - FloatingWindow.Margin && _floatingDrawn.Bottom <= 420 - FloatingWindow.Margin, $"{_floatingDrawn}");
        _floatingScale = 2f;
        Frame(() => Move(grab + new float2(200, 120)));
        Assert.Equal(_floatingReserved, _floatingDrawn);
        Assert.True(_floatingDrawn.Top >= HudLayout.TopBarBottom(2f) + FloatingWindow.Margin * 2, $"{_floatingDrawn}");

        // Moved and let go in one poll: the release ends the drag, and the window stays where it was drawn.
        _floatingDisplay = Screen;
        _floatingScale = 1f;
        Frame();
        var held = _floating.Min;
        Frame(() =>
        {
            Move(grab + new float2(-300, 0));
            Button(GlfwMouseButton.Left, false);
        });
        Assert.Equal(_floatingReserved, _floatingDrawn);
        Assert.Equal(held, _floating.Min);
        Frame(() => Move(grab + new float2(-400, 0)));
        Assert.Equal(held, _floating.Min);
        Assert.Equal(_floatingReserved, _floatingDrawn);
    }

    [Fact]
    public void AWindowTakesNoClickInThePollItAppearsAndTheNextClickLandsOnIt()
    {
        _surfaceOpen = true;
        _floatingFull = true;
        var window = new FloatingWindow { Open = true };
        Frame(() => Move(EmptySpace));
        Frame(() =>
        {
            // The window appears under a pointer that clicks in the same poll: that click was not aimed at it.
            _floating = window;
            Move(PinOf(window) + (FloatingAt - window.Min));
            Click();
        });
        Frame();
        Assert.False(window.Pinned);
        Frame(() => Click());
        Frame();
        Assert.True(window.Pinned);
        Assert.Equal(0, _buttonClicks);
    }

    [Fact]
    public void TypingInAWindowOwnsTheKeysUntilTheWorkspaceLetsGoOfThem()
    {
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        _surfaceOpen = true;
        _floatingFull = true;
        _floatingField = true;
        _floating = new FloatingWindow { Open = true, Pinned = true };
        Frame(() => Move(EmptySpace));
        Frame(() => Move(FieldOf(_floating)));
        Frame(() => Click());
        Frame();
        Assert.True(ImGui.GetIO().WantTextInput);

        // The workspace closes; the pinned window stays with its field. Without letting go, the field would keep
        // every key from the hull.
        _surfaceOpen = false;
        _floatingFull = false;
        Frame();
        Assert.True(ImGui.GetIO().WantCaptureKeyboard);
        FloatingWindow.ReleaseKeyboard();
        Frame();
        Bridge.Consume(out _, out _);
        Frame(() => Key(GlfwKey.W, true));
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.True(Sent().Forward > 0);
        Assert.True(_floating.Open && _floating.Pinned);
    }

    [Fact]
    public void TheBarOverTheMapTakesItsClicksAndAMapDragAcrossItStaysTheMaps()
    {
        _barShown = true;
        OpenMap();
        var tab = BarTabMin + BarTabSize * 0.5f;
        Frame(() => Move(tab));
        Frame(() => Click());
        Frame();
        Assert.Equal(1, _barClicks);
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);

        // In the poll the pointer comes onto the bar it already belongs to the bar.
        Frame(() =>
        {
            Move(tab + new float2(10, 2));
            Click();
        });
        Frame();
        Assert.Equal(2, _barClicks);
        Assert.Equal(0, _mapPresses);

        Frame(() => Move(MapSpot));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Move(tab));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(1, _mapPresses);
        Assert.Equal(1, _mapReleases);
        Assert.Equal(2, _barClicks);
    }

    [Fact]
    public void F2TogglesTheSectorPanelInFlightAndLeavesWAndBoostToTheHull()
    {
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        _sectorShown = true;
        Frame();
        Frame();
        Assert.True(_router.Captured);
        Assert.False(_sector.Open);
        Bridge.Consume(out _, out _);

        // The key toggles the panel in the frame it goes down, and W and Space pressed in the same poll still fly.
        Frame(() =>
        {
            Key(GlfwKey.W, true);
            Key(GlfwKey.Space, true);
            Key(GlfwKey.F2, true);
        });
        Assert.True(_sector.Open);
        var sent = Sent();
        Assert.True(sent.Forward > 0);
        Assert.True(sent.Boost);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.True(_router.Captured);

        // Held, it does nothing more; pressed again, it closes the panel.
        Frame();
        Frame();
        Assert.True(_sector.Open);
        Frame(() => Key(GlfwKey.F2, false));
        Frame(() => Key(GlfwKey.F2, true));
        Assert.False(_sector.Open);

        // With the pointer captured a click is the hull's, never the control's.
        Frame(() => Key(GlfwKey.F2, false));
        Frame(() => Move(OverSector));
        Frame(() => Click());
        Frame();
        Assert.False(_sector.Open);

        // Not while a menu or a surface has the input.
        _sectorKeyAllowed = false;
        Frame(() => Key(GlfwKey.F2, true));
        Assert.False(_sector.Open);
    }

    [Fact]
    public void F2LeavesTheSectorPanelAloneWhileAFieldIsBeingTypedIn()
    {
        _sectorShown = true;
        _surfaceOpen = true;
        _floatingFull = true;
        _floatingField = true;
        _floating = new FloatingWindow { Open = true };
        Frame(() => Move(EmptySpace));
        Frame(() => Move(FieldOf(_floating)));
        Frame(() => Click());
        Frame();
        Assert.True(ImGui.GetIO().WantTextInput);
        Frame(() => Key(GlfwKey.F2, true));
        Frame();
        Assert.False(_sector.Open);
    }

    /// <summary>The command view without Shift, the pointer shown and resting on empty space, the own hull selected.</summary>
    private void CommandView()
    {
        _world.SetMode(ViewMode.Command);
        Frame();
        Frame(() => Move(EmptySpace));
        Frame();
        Assert.False(_router.Captured);
        Assert.Equal(1, _world.Selection.Length);
    }

    [Theory]
    [InlineData(FtlKind.Rift)]
    [InlineData(FtlKind.Wormhole)]
    [InlineData(FtlKind.Hyperspace)]
    public void HiddenTransitHullsHaveNoWorldMarkerOrBoxSelectionButRemainOnTheMap(FtlKind drive)
    {
        CommandView();
        for (var i = 0; i < 60; i++)
            Frame();
        _world.FtlPreview = drive;
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        own.Jump = JumpPhase.Tunnel;
        own.JumpTimer = _snapshot.Flight.FtlTunnelSeconds * 0.5f;
        Frame();
        Assert.False(_world.IsDrawn(own));
        Assert.True(_world.Project(_world.DrawnPosition(own), out var at));
        var start = at - new float2(20, 20);
        var end = at + new float2(20, 20);
        Frame(() => { Move(start); Button(GlfwMouseButton.Left, true); });
        Frame(() => Move(end));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.DoesNotContain(own.Id, _world.Selection.ToArray());

        var count = MapUnitList.Collect(_snapshot, _units);
        Assert.Contains(own.Id, _units.AsSpan(0, count).ToArray());
        _world.Select(own.Id, false);
        Assert.True(_world.IsSelected(own.Id));

        own.Jump = JumpPhase.Arrive;
        own.JumpTimer = _snapshot.Flight.FtlArriveSeconds * 0.8f;
        Frame();
        Assert.True(_world.IsDrawn(own));
    }

    /// <summary>The pilot view with Shift held, so the pointer is shown, resting on empty space.</summary>
    private void PilotWithShift()
    {
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Move(EmptySpace));
        Frame();
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.False(_router.Captured);
    }

    private Vector3 Nose => Vector3.Transform(-Vector3.UnitZ, _world.OwnOrientation);

    private PlayerControls Sent() => Bridge.Consume(out _, out _);

    // The map's layout at this test's screen, unscaled, under a sector panel ending where the game's does.
    private MapUnitLayout Units => MapUnitList.Layout(Screen, 1f, Math.Min(_unitCount, _mapRowLimit), 140f, MapUnitList.HoverCardLeft(Screen.X, 1f, 340f, MapUnitList.HoverRight));

    private static readonly float2 MapSpot = new(820, 420);

    // Where the unit list is this frame, as ScreenHost places it: its default place, then the player's shift.
    private MapUnitLayout PlacedUnits
    {
        get
        {
            var home = Units;
            return home with { Min = PanelShift.Place(home.Min, home.Size, Screen, 1f, _mapPanels.ShiftOf(MapPanel.Units)) };
        }
    }

    // The unit list's All and Clear buttons need fonts to measure; the test puts them in the right 90 pixels of the header.
    private const float UnitControlsWidth = 90f;

    private MapLegendLayout LegendHome => MapLegend.Layout(Screen, 1f, Units, LegendRows, LegendRowHeight);

    private MapLegendLayout PlacedLegend
    {
        get
        {
            var home = LegendHome;
            return home with { Min = PanelShift.Place(home.Min, home.Size, Screen, 1f, _mapPanels.ShiftOf(MapPanel.Legend)) };
        }
    }

    private float2 LayersHome => MapLayerBar.Min(Screen, HudLayout.TopBarBottom(1f), 1f);

    private float2 PlacedLayers => PanelShift.Place(LayersHome, MapLayerBar.Size(1f), Screen, 1f, _mapPanels.ShiftOf(MapPanel.Layers));

    /// <summary>The map and its unit list as <c>ScreenHost.DrawMap</c> submits them, without the drawing.</summary>
    private void DrawMapSurface()
    {
        _unitCount = MapUnitList.Collect(_snapshot, _units);
        var home = Units;
        var units = home with { Min = _mapPanels.Place(MapPanel.Units, home.Min, home.Size, Screen, 1f) };
        _map.Block(units.Min, units.Size);
        if (_barShown)
            _map.Block(float2.Zero, new float2(Screen.X, HudLayout.TopBarBottom(1f)));
        if (_menuOpen)
        {
            _menuTime += 1f / 60f;
            _map.Block(MenuShown, MenuSize);
        }

        MapLegendLayout legend = default;
        var barMin = float2.Zero;
        if (_exploreMap)
        {
            barMin = _mapPanels.Place(MapPanel.Layers, LayersHome, MapLayerBar.Size(1f), Screen, 1f);
            _map.Block(barMin, MapLayerBar.Size(1f));
            if (_card.Pinned)
                _map.Block(PinnedCardMin, PinnedCardSize);
            legend = LegendHome;
            if (legend.Shown)
            {
                legend = legend with { Min = _mapPanels.Place(MapPanel.Legend, legend.Min, legend.Size, Screen, 1f) };
                _map.Block(legend.Min, legend.Size);
            }
        }

        if (_noticeRect.Width > 0)
            _map.Block(new float2(_noticeRect.Left, _noticeRect.Top), new float2(_noticeRect.Width, _noticeRect.Height));
        _map.Begin(Screen);
        _mapPresses += _map.Pressed ? 1 : 0;
        _mapReleases += _map.BoxReleased ? 1 : 0;
        _mapRightClicks += _map.RightClicked ? 1 : 0;
        _mapWheel += _map.Wheel;
        _mapPan += _map.Pan;
        if (_map.RightClicked)
        {
            _menuMin = MapCourseMenu.Place(ImGui.GetIO().MousePos, MenuSize, Screen, 1f);
            _menuTime = 0;
            _menuOpen = true;
        }

        if (_exploreMap)
            ExploreMapInput();

        ImGui.End();

        MapUnitList.Begin(units, _map);
        _mapPanels.Grip(MapPanel.Units, units.Min, MapUnitList.GripSize(units, units.Min.X + units.Size.X - UnitControlsWidth));
        MapUnitList.BeginRows(units, _map);
        for (var i = 0; i < Math.Min(_unitCount, _mapRowLimit); i++)
            MapUnitList.Row(_world, _units[i], units.Row);
        MapUnitList.EndRows();
        MapUnitList.End();

        if (_barShown)
        {
            TopBar.Begin(Screen, 1f, _map);
            if (TopBar.Tab("##tab"u8, BarTabMin, BarTabSize))
                _barClicks++;
            TopBar.End();
        }

        if (_exploreMap)
            ExploreMapWindows(barMin, legend);

        if (_mapPanels.TakeChanged())
            _mapPanelSaves++;

        DrawNoticePanel(true);
        if (!_menuOpen)
            return;
        var shown = MenuShown;
        var rowSize = MapCourseMenu.RowSize(MenuSize, 1f);
        MapCourseMenu.Begin(shown, MenuSize, _map);
        if (MapCourseMenu.Item("Move here"u8, MapCourseMenu.RowMin(shown, 0, 1f), rowSize))
        {
            _world.OrderMoveSelected(Bridge, _menuTarget);
            _menuMoves++;
            _menuOpen = false;
        }

        MapCourseMenu.Item("Jump here"u8, MapCourseMenu.RowMin(shown, 1, 1f), rowSize);
        MapCourseMenu.End();
    }

    private const int LegendRows = MapLegend.FeatureRows + 5;
    private const float LegendRowHeight = 20f;
    private const float UnitHoverPixels = 14f;

    private MapProjection NavView => new(Screen * 0.5f, _navCenter, NavCell, _nav.Layer, _nav.TiltBlend * 58f * (MathF.PI / 180f), 2.2f);

    private float2 PinnedCardMin => MapSectorCard.Place(NavView.ToScreen(_card.Sector.X, _card.Sector.Y, _card.Sector.Z), NavCell * 0.5f, PinnedCardSize, Screen, HudLayout.TopBarBottom(1f), 14f, 16f);

    private float2 CardListMin => PinnedCardMin + new float2(8, 120);

    private static readonly float2 CardListSize = new(324, 36 * 4);

    private float2 CardScanCenter => PinnedCardMin + new float2(170, 100);

    /// <summary>As ScreenHost after the map's surface: keys, Escape, the card's click rule and what it shows.</summary>
    private void ExploreMapInput()
    {
        if (_nav.HandleKeys(_actions, _devices, true) && _card.Pinned)
            _nav.Layer = _card.Sector.Y;
        _nav.Advance(1f / 60f, 0f);
        _mapPanels.HandleKey(_actions, _devices, !ImGui.GetIO().WantTextInput);
        if (_actions.Pressed(_devices, InputAction.Pause, true) && !_card.Dismiss())
            _mapCloses++;
        var view = NavView;
        var hover = view.SectorAt(ImGui.GetIO().MousePos);
        // A right click on the map closes a pinned card, as any click outside it does; the menu above still opens.
        if (_map.RightClicked)
            _card.RightClick();
        if (_map.BoxReleased && !_map.BoxMoved)
            _card.Click(hover, MapBounds.Contains(_snapshot.Content.Galaxy.Shape, 0.01f, hover));
        // As ScreenHost's hull loop: the own hull nearest the pointer, within its radius, keeps the preview card away.
        _unitHover = new MapUnitHover(UnitHoverPixels);
        var size = _snapshot.Content.Galaxy.SectorSize;
        for (var i = 0; i < _snapshot.HullCount; i++)
        {
            ref var hull = ref _snapshot.Hulls[i];
            if (hull.Owner == _snapshot.PlayerId)
                _unitHover.Consider(hull.Id, view.ToScreen((float)(hull.Position.X / size), (float)(hull.Position.Y / size), (float)(hull.Position.Z / size)), ImGui.GetIO().MousePos);
        }

        _cardShown = _card.Shown(_map.Hovered && !_unitHover.Hit, hover, out _cardShownSector, out _cardPreview);
    }

    /// <summary>The layer bar and the pinned card, as windows over the map.</summary>
    private void ExploreMapWindows(float2 barMin, MapLegendLayout legend)
    {
        if (legend.Shown)
        {
            MapLegend.Begin(legend, _map);
            _mapPanels.Grip(MapPanel.Legend, legend.Min, MapLegend.GripSize(legend));
            MapLegend.End();
        }

        MapLayerBar.Begin(barMin, MapLayerBar.Size(1f), _map);
        _mapPanels.Grip(MapPanel.Layers, barMin, MapLayerBar.GripSize(1f));
        var up = MapLayerBar.Button("##layerup"u8, MapLayerBar.UpMin(barMin, 1f), MapLayerBar.ButtonSize(1f));
        var down = MapLayerBar.Button("##layerdown"u8, MapLayerBar.DownMin(barMin, 1f), MapLayerBar.ButtonSize(1f));
        var flat = MapLayerBar.Button("##mapflat"u8, MapLayerBar.FlatMin(barMin, 1f), MapLayerBar.ToggleSize(1f));
        var tilt = MapLayerBar.Button("##maptilt"u8, MapLayerBar.TiltMin(barMin, 1f), MapLayerBar.ToggleSize(1f));
        if (MapLayerBar.Apply(_nav, up, down, flat, tilt) && _card.Pinned)
            _nav.Layer = _card.Sector.Y;
        MapLayerBar.End();

        if (!_card.Pinned)
            return;
        var min = PinnedCardMin;
        MapSectorCard.Begin(min, PinnedCardSize, _map);
        if (MapSectorCard.Close(min, PinnedCardSize, 1f))
        {
            _card.Dismiss();
            _cardCloses++;
        }

        if (MapSectorCard.Button("##scan"u8, CardScanCenter - new float2(150, 14), new float2(300, 28)))
        {
            // As the real card: the button is the bar while a scan runs, and cancels it.
            if (_snapshot.Exploration.Scan.State == ScanState.Scanning)
                Bridge.CancelScan();
            else
                Bridge.RequestScan();
        }
        MapSectorCard.BeginList(CardListMin, CardListSize, _map);
        for (var i = 0; i < CardRows; i++)
            MapSectorCard.Row(i, 36);
        _cardScroll = ImGui.GetScrollY();
        MapSectorCard.EndList();
        MapSectorCard.End();
    }

    /// <summary>Opens the exploration map centred on the own sector, the pointer resting on the map.</summary>
    private void OpenExploreMap()
    {
        _exploreMap = true;
        var galaxy = _snapshot.Content.Galaxy;
        var own = _snapshot.Hulls[_snapshot.OwnHull].Position;
        _navCenter = new float2((float)(own.X / galaxy.SectorSize), (float)(own.Z / galaxy.SectorSize));
        _nav.Reset(galaxy.SectorOf(own).Y);
        _card.Dismiss();
        OpenMap();
    }

    /// <summary>The screen point at the centre of a sector of the chosen layer.</summary>
    private float2 SectorSpot(SectorCoord sector) => NavView.ToScreen(sector.X, sector.Y, sector.Z);

    private float2 MenuShown => MapCourseMenu.Shown(_menuMin, _menuTime, 1f);

    private float2 MenuRowCenter(int row) => MapCourseMenu.RowMin(MenuShown, row, 1f) + MapCourseMenu.RowSize(MenuSize, 1f) * 0.5f;

    /// <summary>Opens the map as a surface over the world, the pointer resting on the map.</summary>
    private void OpenMap()
    {
        _surfaceOpen = true;
        _mapShown = true;
        _map.Reset();
        Frame(() => Move(MapSpot));
        Frame();
        Frame();
        Assert.False(_router.Captured);
        Assert.Equal(3, _unitCount);
        _mapPresses = _mapReleases = _mapRightClicks = 0;
        _mapWheel = 0;
        _mapPan = default;
    }

    private float2 RowCenter(int row)
    {
        var units = PlacedUnits;
        return units.RowsMin + new float2(units.Size.X * 0.5f, units.Row * (row + 0.5f));
    }

    private SectorCoord OwnSector => _snapshot.Content.Galaxy.SectorOf(_snapshot.Hulls[_snapshot.OwnHull].Position);

    // The galaxy map's movable panels, as ScreenHost runs them with the production helper: a panel's place, its grip
    // in the title strip and the saved shift. The fixed size of the unit list's buttons stands in for the measured one.
    private float2 PanelMin(MapPanel panel) => panel switch
    {
        MapPanel.Units => PlacedUnits.Min,
        MapPanel.Legend => PlacedLegend.Min,
        _ => PlacedLayers,
    };

    private float2 PanelSize(MapPanel panel) => panel switch
    {
        MapPanel.Units => Units.Size,
        MapPanel.Legend => LegendHome.Size,
        _ => MapLayerBar.Size(1f),
    };

    private float2 PanelHome(MapPanel panel) => panel switch
    {
        MapPanel.Units => Units.Min,
        MapPanel.Legend => LegendHome.Min,
        _ => LayersHome,
    };

    /// <summary>A point on the panel's title strip clear of its controls.</summary>
    private float2 PanelGrab(MapPanel panel) => PanelMin(panel) + new float2(40, 12);

    private void OpenMapForPanels()
    {
        OpenExploreMap();
        Assert.True(LegendHome.Shown);
        _mapPanelSaves = 0;
    }

    private void DragOnMap(float2 from, float2 to)
    {
        Frame(() => Move(from));
        Frame();
        Frame(() => Button(GlfwMouseButton.Left, true));
        for (var i = 1; i <= 6; i++)
        {
            var at = from + (to - from) * (i / 6f);
            Frame(() => Move(at));
            // While a panel is held, the map takes no press, box, pan or wheel and shows no card.
            Assert.Equal(0, _mapPresses);
            Assert.False(_map.Hovered);
            Assert.False(_card.Pinned);
        }

        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Frame();
    }

    private float2 TowardCentreOf(MapPanel panel, float length)
    {
        var middle = PanelMin(panel) + PanelSize(panel) * 0.5f;
        return new float2(middle.X < Screen.X * 0.5f ? length : -length, middle.Y < Screen.Y * 0.5f ? length * 0.5f : -length * 0.5f);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AMapPanelIsDraggedByItsHeaderWithoutTheMapTakingAnyOfIt(int index)
    {
        var panel = (MapPanel)index;
        OpenMapForPanels();
        var before = PanelMin(panel);
        var delta = TowardCentreOf(panel, 160);
        var grab = PanelGrab(panel);

        DragOnMap(grab, grab + delta);

        var after = PanelMin(panel);
        Assert.Equal(before.X + delta.X, after.X, 1f);
        Assert.True(MathF.Abs(after.Y - before.Y) <= MathF.Abs(delta.Y) + 1f);
        // The press, the drag and the release were the panel's, not a box, a click that pins a card or a pan.
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.False(_card.Pinned);
        Assert.Equal(float2.Zero, _mapPan);

        // The place is saved under the panel's name, once, when the grip is let go; the others are not moved.
        Assert.Equal((after - before) / 1f, _mapPanels.ShiftOf(panel));
        Assert.Single(_mapSettings.PanelPositions);
        Assert.True(_mapSettings.PanelPositions.ContainsKey(MapPanels.KeyOf(panel)));
        Assert.Equal(1, _mapPanelSaves);
        for (var other = MapPanel.Units; other < MapPanel.Count; other++)
        {
            if (other != panel)
                Assert.Equal(PanelHome(other), PanelMin(other));
        }

        // The old place is the map's again.
        Frame(() => Move(grab));
        Frame(() => Click());
        Frame();
        Assert.Equal(1, _mapPresses);
    }

    [Fact]
    public void APressOnAMapPanelsControlsOrBodyIsNeverADrag()
    {
        OpenMapForPanels();
        var far = new float2(Screen.X * 0.5f, Screen.Y * 0.5f);

        // The unit list: the buttons' end of the header, and a row.
        var units = PlacedUnits;
        DragOnMap(units.Min + new float2(units.Size.X - 40, 12), far);
        DragOnMap(RowCenter(0), far);
        Assert.Equal(float2.Zero, _mapPanels.ShiftOf(MapPanel.Units));

        // The layer bar: the buttons, and the flat and tilt halves.
        var bar = PlacedLayers;
        DragOnMap(MapLayerBar.UpMin(bar, 1f) + MapLayerBar.ButtonSize(1f) * 0.5f, far);
        DragOnMap(MapLayerBar.DownMin(bar, 1f) + MapLayerBar.ButtonSize(1f) * 0.5f, far);
        DragOnMap(MapLayerBar.FlatMin(bar, 1f) + MapLayerBar.ToggleSize(1f) * 0.5f, far);
        DragOnMap(MapLayerBar.TiltMin(bar, 1f) + MapLayerBar.ToggleSize(1f) * 0.5f, far);
        Assert.Equal(float2.Zero, _mapPanels.ShiftOf(MapPanel.Layers));

        // The legend below its header.
        var legend = PlacedLegend;
        DragOnMap(legend.Min + new float2(40, legend.Header + 10), far);
        Assert.Equal(float2.Zero, _mapPanels.ShiftOf(MapPanel.Legend));

        Assert.Empty(_mapSettings.PanelPositions);
        Assert.Equal(0, _mapPanelSaves);
        // Nor did any of those presses reach the map: they were on panels.
        Assert.Equal(0, _mapPresses);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ADraggedMapPanelStopsInsideTheScreenAndStaysThereWhenTheWindowOrScaleChanges(int index)
    {
        var panel = (MapPanel)index;
        OpenMapForPanels();
        var size = PanelSize(panel);
        var top = HudLayout.TopBarBottom(1f) + FloatingWindow.Margin;
        DragOnMap(PanelGrab(panel), new float2(-4000, -4000));
        var min = PanelMin(panel);
        Assert.True(min.X >= FloatingWindow.Margin - 0.5f && min.Y >= top - 0.5f);
        DragOnMap(PanelGrab(panel), new float2(9000, 9000));
        min = PanelMin(panel);
        Assert.True(min.X + size.X <= Screen.X - FloatingWindow.Margin + 0.5f && min.Y + size.Y <= Screen.Y - FloatingWindow.Margin + 0.5f);

        // What is saved is what stays on screen, not the pointer's distance.
        var shift = _mapPanels.ShiftOf(panel);
        Assert.True(MathF.Abs(shift.X) < Screen.X && MathF.Abs(shift.Y) < Screen.Y);

        // The same shift in a smaller window and at twice the interface scale is still wholly on screen.
        foreach (var (display, scale) in new[] { (new float2(900, 520), 1f), (new float2(1280, 720), 2f), (new float2(960, 540), 2f) })
        {
            var scaled = new float2(MathF.Round(size.X * scale), MathF.Round(size.Y * scale));
            scaled = FloatingWindow.Fit(scaled, display, scale);
            var at = PanelShift.Place(PanelHome(panel) * scale, scaled, display, scale, shift);
            var margin = MathF.Round(FloatingWindow.Margin * scale);
            Assert.True(at.X >= margin - 0.5f && at.Y >= HudLayout.TopBarBottom(scale) + margin - 0.5f);
            Assert.True(at.X + scaled.X <= display.X - margin + 0.5f && at.Y + scaled.Y <= display.Y - margin + 0.5f);
        }
    }

    [Fact]
    public void MapPanelPositionsSurviveClosingTheMapAndANewSessionAndAHandEditedFileCannotBreakThem()
    {
        OpenMapForPanels();
        var moved = new Dictionary<MapPanel, float2>();
        for (var panel = MapPanel.Units; panel < MapPanel.Count; panel++)
        {
            var delta = TowardCentreOf(panel, 90 + 20 * (int)panel);
            DragOnMap(PanelGrab(panel), PanelGrab(panel) + delta);
            moved[panel] = PanelMin(panel);
            Assert.NotEqual(PanelHome(panel), moved[panel]);
        }

        Assert.Equal(3, _mapSettings.PanelPositions.Count);

        // Closed and opened again in the same game.
        _mapShown = false;
        Frame();
        Frame();
        OpenMap();
        for (var panel = MapPanel.Units; panel < MapPanel.Count; panel++)
            Assert.Equal(moved[panel], PanelMin(panel));

        // Quit and load: the settings file, read by a new client, places the panels where they were.
        var folder = Path.Combine(Path.GetTempPath(), "prospect-panels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "settings.json");
            _mapSettings.Save(path);
            var loaded = ClientSettings.Load(path);
            _mapSettings = loaded;
            _mapPanels = new MapPanels(loaded);
            Frame();
            Frame();
            for (var panel = MapPanel.Units; panel < MapPanel.Count; panel++)
                Assert.Equal(moved[panel], PanelMin(panel));

            // A file that says anything: not a number, far off screen, too many names, a name too long.
            var text = "{\"PanelPositions\": {\"Map.Units\": {\"X\": 1e30, \"Y\": -1e30}, \"Map.Legend\": {\"X\": 0, \"Y\": 0}, \"" + new string('x', 200) + "\": {\"X\": 1, \"Y\": 1}";
            for (var i = 0; i < 40; i++)
                text += ", \"extra" + i + "\": {\"X\": 1, \"Y\": 1}";
            File.WriteAllText(path, text + "}}");
            var odd = ClientSettings.Load(path);
            Assert.True(odd.PanelPositions.Count <= ClientSettings.MaxPanelPositions);
            Assert.All(odd.PanelPositions, entry => Assert.True(entry.Key.Length <= ClientSettings.MaxTipPositionKeyLength && MathF.Abs(entry.Value.X) <= ClientSettings.MaxTipShift && MathF.Abs(entry.Value.Y) <= ClientSettings.MaxTipShift));
            _mapPanels = new MapPanels(odd);
            Frame();
            Frame();
            var size = PanelSize(MapPanel.Units);
            var min = PanelMin(MapPanel.Units);
            Assert.True(min.X >= 0 && min.Y >= 0 && min.X + size.X <= Screen.X && min.Y + size.Y <= Screen.Y);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void TheResetKeyAndTheSettingsButtonPutEveryMapPanelBackAtItsDefaultPlace()
    {
        OpenMapForPanels();
        for (var panel = MapPanel.Units; panel < MapPanel.Count; panel++)
            DragOnMap(PanelGrab(panel), PanelGrab(panel) + TowardCentreOf(panel, 120));
        Assert.Equal(3, _mapSettings.PanelPositions.Count);
        _mapPanelSaves = 0;

        // The key: it is rebindable, and a text field keeps it.
        Assert.False(_mapPanels.HandleKey(_actions, _devices, false));
        Frame(() => Key(GlfwKey.L, true));
        Frame(() => Key(GlfwKey.L, false));
        Frame();
        for (var panel = MapPanel.Units; panel < MapPanel.Count; panel++)
            Assert.Equal(PanelHome(panel), PanelMin(panel));
        Assert.Empty(_mapSettings.PanelPositions);
        Assert.Equal(1, _mapPanelSaves);

        // The button: the same reset, and with nothing moved it changes and saves nothing.
        DragOnMap(PanelGrab(MapPanel.Layers), PanelGrab(MapPanel.Layers) + TowardCentreOf(MapPanel.Layers, 100));
        Assert.NotEqual(LayersHome, PlacedLayers);
        _mapPanelSaves = 0;
        _mapPanels.Reset();
        Frame();
        Assert.Equal(LayersHome, PlacedLayers);
        Assert.Empty(_mapSettings.PanelPositions);
        Assert.Equal(1, _mapPanelSaves);
        _mapPanels.Reset();
        Frame();
        Assert.Equal(1, _mapPanelSaves);
    }

    [Fact]
    public void TheMapPanelResetKeyIsFreeOfEveryOtherBindingAndShownInTheControls()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "content", "input", "bindings.json");
        var keys = _actions.Bindings(InputAction.ResetMapPanels).ToArray();
        Assert.Equal([new InputBinding(InputBinding.Source.Key, (int)GlfwKey.L)], keys);
        for (var i = 0; i < (int)InputAction.Count; i++)
        {
            if ((InputAction)i == InputAction.ResetMapPanels)
                continue;
            Assert.DoesNotContain(keys[0], _actions.Bindings((InputAction)i).ToArray());
        }

        for (var i = 0; i < (int)InputAxis.Count; i++)
        {
            foreach (var axis in _actions.Bindings((InputAxis)i))
                Assert.True(axis.Negative != keys[0] && axis.Positive != keys[0], path);
        }

        var rows = new ControlsCatalog(_actions).Rows;
        Assert.Contains(rows, row => row.Category == "Galaxy map" && row.Binding == "L" && row.Action.Contains("Reset"));
    }

    [Fact]
    public void AHoveredSectorShowsAPreviewAClickPinsItAndAnotherClickReplacesIt()
    {
        OpenExploreMap();
        var a = OwnSector.Offset(3, 0, 1);
        var b = OwnSector.Offset(-2, 0, -3);

        Frame(() => Move(SectorSpot(a)));
        Frame();
        Assert.True(_cardShown);
        Assert.True(_cardPreview);
        Assert.Equal(a, _cardShownSector);
        Assert.False(_card.Pinned);

        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Assert.Equal(a, _card.Sector);
        Assert.False(_cardPreview);

        Frame(() => Move(SectorSpot(b)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Assert.Equal(b, _card.Sector);
        Assert.Equal(b, _cardShownSector);
    }

    [Fact]
    public void ARightClickAnywhereOnTheMapClosesAPinnedCardAndOpensTheMenuWhileClicksOnTheCardsControlsDoNot()
    {
        OpenExploreMap();
        var a = OwnSector.Offset(3, 0, 1);
        var b = OwnSector.Offset(-2, 0, -3);
        Frame(() => Move(SectorSpot(a)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);

        // The card's own surface, its list and its scan button take both buttons without closing it.
        foreach (var button in new[] { GlfwMouseButton.Left, GlfwMouseButton.Right })
        {
            Frame(() => Move(CardListMin + CardListSize * 0.5f));
            Frame(() => Click(button));
            Frame();
            Frame(() => Move(CardScanCenter));
            Frame(() => Click(button));
            Frame();
            Assert.True(_card.Pinned);
            Assert.Equal(a, _card.Sector);
        }

        Assert.Equal(0, _mapRightClicks);
        Assert.False(_menuOpen);

        // A right click on another sector closes it and opens the course menu there; it pins nothing.
        Frame(() => Move(SectorSpot(b)));
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Assert.False(_card.Pinned);
        Assert.True(_menuOpen);
        Assert.Equal(1, _mapRightClicks);

        // The same on the pinned sector itself.
        _menuOpen = false;
        Frame(() => Move(SectorSpot(a)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Assert.False(_card.Pinned);
    }

    [Fact]
    public void AnyLeftClickOutsideThePinnedCardPinsTheSectorClickedAndOnlyOutsideTheGalaxyLeavesNothing()
    {
        OpenExploreMap();
        var a = OwnSector.Offset(3, 0, 1);
        var b = OwnSector.Offset(-2, 0, -3);
        Frame(() => Move(SectorSpot(a)));
        Frame(() => Click());
        Frame();
        Frame(() => Move(SectorSpot(b)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Assert.Equal(b, _card.Sector);

        // The pinned sector clicked again stays pinned.
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Assert.Equal(b, _card.Sector);
    }

    [Fact]
    public void TheScanKeyAsksTheRealServerOnceAndTheCooldownDisablesItUntilItEnds()
    {
        var scan = () => _snapshot.Exploration.Scan;
        var here = () => _snapshot.Content.Galaxy.SectorOf(_snapshot.Hulls[_snapshot.OwnHull].Position);
        var asked = 0;
        void Press()
        {
            Frame(() => Key(GlfwKey.K, true), () =>
            {
                if (ScanRules.HandleKey(_actions, _devices, true, _snapshot.Exploration.Scan, here(), _snapshot.ServerTick, Bridge))
                    asked++;
                return false;
            });
            Frame(() => Key(GlfwKey.K, false));
            Tick(8);
        }

        Press();
        Assert.Equal(1, asked);
        Assert.Equal(ScanState.Scanning, scan().State);
        Assert.Equal(ScanGate.Running, ScanRules.Gate(scan(), here(), _snapshot.ServerTick));

        Tick(_snapshot.Content.Exploration.ScanTicks + 10);
        Assert.Equal(ScanState.Completed, scan().State);
        Assert.Equal(ScanGate.Cooling, ScanRules.Gate(scan(), here(), _snapshot.ServerTick));
        Assert.True(ScanRules.CooldownSeconds(scan(), here(), _snapshot.ServerTick) > 0);
        var strip = ScanRules.Strip(scan(), _snapshot.Hulls[_snapshot.OwnHull].Id, here(), _snapshot.ServerTick, 0f, 6f);
        Assert.True(strip.Any && strip.ResultWindow && strip.CooldownSeconds > 0 && !strip.Running);

        // During the cooldown the key does nothing: no request goes out, so no refusal comes back either.
        Press();
        Assert.Equal(1, asked);
        Assert.Equal(ScanState.Completed, scan().State);

        // After it, the key scans again.
        Tick(_snapshot.Content.Exploration.ScanCooldownTicks + 5);
        Assert.Equal(ScanGate.Ready, ScanRules.Gate(scan(), here(), _snapshot.ServerTick));
        Assert.Equal(0, ScanRules.CooldownSeconds(scan(), here(), _snapshot.ServerTick));
        Press();
        Assert.Equal(2, asked);
        Assert.Equal(ScanState.Scanning, scan().State);
    }

    [Fact]
    public void TheScanKeyAgainCancelsTheRunningScanOnTheRealServerAndTheCooldownHoldsIt()
    {
        var scan = () => _snapshot.Exploration.Scan;
        var here = () => _snapshot.Content.Galaxy.SectorOf(_snapshot.Hulls[_snapshot.OwnHull].Position);
        var asked = 0;
        void Press()
        {
            Frame(() => Key(GlfwKey.K, true), () =>
            {
                if (ScanRules.HandleKey(_actions, _devices, true, _snapshot.Exploration.Scan, here(), _snapshot.ServerTick, Bridge))
                    asked++;
                return false;
            });
            Frame(() => Key(GlfwKey.K, false));
            Tick(8);
        }

        // The first press starts it; the second, while it runs, cancels it and loses the progress.
        Press();
        Assert.Equal(ScanState.Scanning, scan().State);
        Press();
        Assert.Equal(2, asked);
        Assert.Equal(ScanState.Cancelled, scan().State);
        Tick(_snapshot.Content.Exploration.ScanTicks + 10);
        Assert.Equal(ScanState.Cancelled, scan().State);
        Assert.Equal(0, _snapshot.Exploration.ChartCount);

        // The strip tells of it, and of the cooldown a cancel starts; the key waits that out like after any scan.
        var own = _snapshot.Hulls[_snapshot.OwnHull].Id;
        var strip = ScanRules.Strip(scan(), own, here(), _snapshot.ServerTick, 0f, 6f);
        Assert.True(strip.ResultWindow && strip.CooldownSeconds > 0 && !strip.Running);
        Press();
        Assert.Equal(2, asked);
        Tick(_snapshot.Content.Exploration.ScanCooldownTicks + 5);
        Press();
        Assert.Equal(3, asked);
        Assert.Equal(ScanState.Scanning, scan().State);
    }

    [Fact]
    public void TheStripFollowsTheScanOfTheShipFlownAcrossTheMapAndNothingShowsAfterASwitch()
    {
        var here = () => _snapshot.Content.Galaxy.SectorOf(_snapshot.Hulls[_snapshot.OwnHull].Position);
        var own = () => _snapshot.Hulls[_snapshot.OwnHull].Id;
        var strip = () => ScanRules.Strip(_snapshot.Exploration.Scan, own(), here(), _snapshot.ServerTick, float.MaxValue, 6f);

        // Started from the map card's request, as the button sends it.
        OpenExploreMap();
        Bridge.RequestScan();
        Tick(8);
        Assert.True(strip().Running);
        Assert.Equal(own(), _snapshot.Exploration.Scan.Hull);

        // Leaving the map with the same ship at the controls: the same scan, still running, strip still there.
        _surfaceOpen = false;
        _mapShown = false;
        Frame();
        Tick(8);
        Assert.True(strip().Running);

        // Another ship: the server ends the scan, the new hull is not the scan's, and no strip shows, neither bar,
        // result nor cooldown.
        var began = own();
        Bridge.RequestControl(0);
        for (var i = 0; i < 3000 && !_snapshot.OwnIsDrone; i++)
            Tick(1, sleep: true);
        Assert.True(_snapshot.OwnIsDrone);
        Tick(5);
        Assert.NotEqual(began, own());
        Assert.Equal(began, _snapshot.Exploration.Scan.Hull);
        Assert.Equal(ScanState.Idle, _snapshot.Exploration.Scan.State);
        Assert.Equal(ScanStrip.None, strip());
        Assert.Equal(ScanStrip.None, ScanRules.Strip(_snapshot.Exploration.Scan, own(), here(), _snapshot.ServerTick, 0f, 6f));
    }

    [Fact]
    public void HoveringAnotherSectorWhileACardIsPinnedShowsNoSecondPreviewAndLeavesItAlone()
    {
        OpenExploreMap();
        var a = OwnSector.Offset(3, 0, 1);
        Frame(() => Move(SectorSpot(a)));
        Frame(() => Click());
        Frame();
        Assert.Equal(a, _card.Sector);

        Frame(() => Move(SectorSpot(OwnSector.Offset(-2, 0, -3))));
        Frame();
        Assert.True(_cardShown);
        Assert.False(_cardPreview);
        Assert.Equal(a, _cardShownSector);
        Assert.Equal(a, _card.Sector);

        // A pointer on the layer bar is not on the map: with nothing pinned, no preview shows there.
        Frame(() => Key(GlfwKey.Escape, true));
        Frame(() => Key(GlfwKey.Escape, false));
        Assert.False(_card.Pinned);
        var bar = MapLayerBar.Min(Screen, HudLayout.TopBarBottom(1f), 1f);
        Frame(() => Move(bar + new float2(40, 60)));
        Frame();
        Assert.False(_cardShown);
    }

    private static float2 CloseSpot(float2 cardMin) =>
        MapSectorCard.CloseMin(cardMin, PinnedCardSize, 1f) + MapSectorCard.CloseExtent(1f) * 0.5f;

    [Fact]
    public void TheCardsCloseButtonUnpinsItLikeEscapeAndItsPressNeverReachesTheMap()
    {
        OpenExploreMap();
        _world.Select(_snapshot.Hulls[_snapshot.OwnHull].Id, false);
        var a = OwnSector.Offset(3, 0, 1);
        Frame(() => Move(SectorSpot(a)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        var selected = _world.Selection.Length;
        Assert.True(selected > 0);
        _mapPresses = _mapReleases = 0;

        // A click on the card beside the button does not close it.
        var closeSize = MapSectorCard.CloseExtent(1f);
        Frame(() => Move(CloseSpot(PinnedCardMin) - new float2(closeSize.X + 4f, 0)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Assert.Equal(0, _cardCloses);

        // On the button: pinned no more, the map saw no press and no release, the selection and the map stand.
        Frame(() => Move(CloseSpot(PinnedCardMin)));
        Frame(() => Click());
        Frame();
        Assert.False(_card.Pinned);
        Assert.Equal(1, _cardCloses);
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Equal(selected, _world.Selection.Length);
        Assert.Equal(0, _mapCloses);
    }

    [Fact]
    public void TheCloseButtonSitsInTheCardsTopRightCornerInsideItAndClearOfItsLabel()
    {
        var min = new float2(100, 100);
        foreach (var scale in new[] { 1f, 2f })
        {
            var size = new float2(340 * scale, 320 * scale);
            var corner = MapSectorCard.CloseMin(min, size, scale);
            var extent = MapSectorCard.CloseExtent(scale);
            Assert.True(corner.X >= min.X + size.X - 40f * scale && corner.X + extent.X <= min.X + size.X);
            Assert.True(corner.Y >= min.Y && corner.Y + extent.Y <= min.Y + 36f * scale);
        }
    }

    [Fact]
    public void AnOwnUnitUnderThePointerKeepsThePreviewCardAwayAndThePinnedCardStays()
    {
        OpenExploreMap();
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        var size = _snapshot.Content.Galaxy.SectorSize;
        var unit = NavView.ToScreen((float)(own.Position.X / size), (float)(own.Position.Y / size), (float)(own.Position.Z / size));

        Frame(() => Move(unit + new float2(4, 3)));
        Frame();
        Assert.True(_unitHover.Hit);
        Assert.False(_cardShown);

        // Off every unit, in the same map: the sector's card is back.
        var away = OwnSector.Offset(3, 0, 2);
        Frame(() => Move(SectorSpot(away)));
        Frame();
        Assert.False(_unitHover.Hit);
        Assert.True(_cardShown);
        Assert.True(_cardPreview);
        Assert.Equal(away, _cardShownSector);

        // A card pinned stays shown while the pointer is on a unit.
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Frame(() => Move(unit));
        Frame();
        Assert.True(_unitHover.Hit);
        Assert.True(_cardShown);
        Assert.False(_cardPreview);
        Assert.Equal(away, _cardShownSector);
    }

    [Fact]
    public void ThePointerJustOutsideTheUnitRadiusIsNotOnTheUnit()
    {
        var hover = new MapUnitHover(UnitHoverPixels);
        hover.Consider(7, new float2(100, 100), new float2(100 + UnitHoverPixels + 1, 100));
        Assert.False(hover.Hit);
        hover.Consider(8, new float2(100, 100), new float2(100 + UnitHoverPixels - 1, 100));
        hover.Consider(9, new float2(130, 100), new float2(100 + UnitHoverPixels - 1, 100));
        Assert.Equal(8u, hover.Hull);
    }

    [Fact]
    public void APressOnTheLegendNeverReachesTheMap()
    {
        OpenExploreMap();
        var legend = MapLegend.Layout(Screen, 1f, Units, LegendRows, LegendRowHeight);
        Assert.True(legend.Shown);
        _mapPresses = _mapReleases = 0;
        Frame(() => Move(legend.Min + legend.Size * 0.5f));
        Frame(() => Click());
        Frame();
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.False(_card.Pinned);
    }

    [Fact]
    public void EscapeClosesThePinnedCardBeforeTheMapAndAClickOutsideTheGalaxyDismissesIt()
    {
        OpenExploreMap();
        Frame(() => Move(SectorSpot(OwnSector.Offset(3, 0, 1))));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);

        Frame(() => Key(GlfwKey.Escape, true));
        Frame(() => Key(GlfwKey.Escape, false));
        Assert.False(_card.Pinned);
        Assert.Equal(0, _mapCloses);
        Frame(() => Key(GlfwKey.Escape, true));
        Frame(() => Key(GlfwKey.Escape, false));
        Assert.Equal(1, _mapCloses);

        // Pinned again, then a click on a sector beyond the galaxy's edge: empty space dismisses the card.
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        var shape = _snapshot.Content.Galaxy.Shape;
        _navCenter = new float2(shape.Center.X + MapBounds.EdgeRadius(shape) + 30f, shape.Center.Z);
        Frame(() => Click());
        Frame();
        Assert.False(_card.Pinned);
        Assert.False(MapBounds.Contains(shape, 0.01f, NavView.SectorAt(MapSpot)));
    }

    [Fact]
    public void TheCardsScanButtonRequestsAScanAndTheWheelScrollsItsShipsNotTheMap()
    {
        OpenExploreMap();
        Frame(() => Move(SectorSpot(OwnSector)));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Bridge.ConsumeScan();
        _mapPresses = _mapReleases = 0;

        Frame(() =>
        {
            Move(CardScanCenter);
            Click();
        });
        Frame();
        Frame();
        Assert.Equal(ScanIntent.Start, Bridge.ConsumeScan());
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Equal(OwnSector, _card.Sector);

        // The same button, with the scan running, asks the server to cancel it instead, and the server does.
        Bridge.RequestScan();
        Tick(8);
        Assert.Equal(ScanState.Scanning, _snapshot.Exploration.Scan.State);
        Frame(() =>
        {
            Move(CardScanCenter);
            Click();
        });
        Frame();
        Frame();
        Tick(8);
        Assert.Equal(ScanState.Cancelled, _snapshot.Exploration.Scan.State);
        Assert.Equal(0, _mapPresses);

        Frame(() => Move(CardListMin + CardListSize * 0.5f));
        Frame(() => Wheel(-2));
        Frame();
        Frame();
        Assert.True(_cardScroll > 0f);
        Assert.Equal(0f, _mapWheel);
        Assert.True(_card.Pinned);
    }

    [Fact]
    public void WithTheBarTheMenuTheLayerBarAndAPinnedCardAllShownAPressOnTheCardNeverReachesTheMap()
    {
        _barShown = true;
        OpenExploreMap();
        Frame(() => Move(SectorSpot(OwnSector.Offset(6, 0, 4))));
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Assert.True(_menuOpen);

        // A right click closes a pinned card, so the card is pinned afterwards (as a scripted view does) to have both up.
        _card.Pin(OwnSector.Offset(-3, 0, -3));
        Frame();
        Assert.True(_card.Pinned);
        _mapPresses = _mapReleases = 0;

        // Every surface the map can show at once is up: the unit list, the bar, the layer bar, the menu and the card.
        Frame(() => Move(CardListMin + new float2(20, 10)));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.True(_card.Pinned);
    }

    [Fact]
    public void PageKeysAndTheLayerBarChangeLayerAndTheTiltedViewPicksOnTheChosenLayer()
    {
        OpenExploreMap();
        var start = _nav.Layer;
        Frame(() => Key(GlfwKey.PageUp, true));
        Frame(() => Key(GlfwKey.PageUp, false));
        Assert.Equal(start + 1, _nav.Layer);
        Frame(() => Key(GlfwKey.PageDown, true));
        Frame(() => Key(GlfwKey.PageDown, false));
        Frame(() => Key(GlfwKey.PageDown, true));
        Frame(() => Key(GlfwKey.PageDown, false));
        Assert.Equal(start - 1, _nav.Layer);

        var bar = MapLayerBar.Min(Screen, HudLayout.TopBarBottom(1f), 1f);
        Frame(() =>
        {
            Move(MapLayerBar.UpMin(bar, 1f) + MapLayerBar.ButtonSize(1f) * 0.5f);
            Click();
        });
        Frame();
        Frame();
        Assert.Equal(start, _nav.Layer);
        Assert.Equal(0, _mapPresses);

        // Tilt by key: the point clicked names the sector of the chosen layer under it in the tilted projection.
        Frame(() => Key(GlfwKey.V, true));
        Frame(() => Key(GlfwKey.V, false));
        Frame();
        Assert.True(_nav.Tilt);
        Assert.Equal(1f, _nav.TiltBlend);
        var spot = new float2(800, 250);
        var flat = new MapProjection(Screen * 0.5f, _navCenter, NavCell, _nav.Layer, 0f, 2.2f).SectorAt(spot);
        Frame(() => Move(spot));
        Frame(() => Click());
        Frame();
        Assert.True(_card.Pinned);
        Assert.Equal(NavView.SectorAt(spot), _card.Sector);
        Assert.NotEqual(flat, _card.Sector);
        Assert.Equal(_nav.Layer, _card.Sector.Y);

        // Page away, then flatten with the bar: the flat view shows the pinned sector's layer.
        Frame(() => Key(GlfwKey.PageUp, true));
        Frame(() => Key(GlfwKey.PageUp, false));
        Assert.Equal(start + 1, _nav.Layer);
        Frame(() =>
        {
            Move(MapLayerBar.FlatMin(bar, 1f) + MapLayerBar.ToggleSize(1f) * 0.5f);
            Click();
        });
        Frame();
        Frame();
        Assert.False(_nav.Tilt);
        Assert.Equal(start, _nav.Layer);
        Assert.Equal(_card.Sector.Y, _nav.Layer);

        Frame(() =>
        {
            Move(MapLayerBar.TiltMin(bar, 1f) + MapLayerBar.ToggleSize(1f) * 0.5f);
            Click();
        });
        Frame();
        Frame();
        Assert.True(_nav.Tilt);
    }

    [Fact]
    public void AClickInNewlyGrownUnitRowsSelectsTheHullWithoutReachingTheMap()
    {
        _mapRowLimit = 1;
        OpenMap();
        _world.ClearSelection();
        Frame(() =>
        {
            _mapRowLimit = 3;
            Move(RowCenter(2));
            Click();
        });
        Frame();
        Frame();
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Single(_world.Selection.ToArray());
        Assert.True(_world.IsSelected(_units[2]));
    }

    [Fact]
    public void APressAndReleaseInSeparatePollsOnANewlyGrownRowSelectsItsHull()
    {
        _mapRowLimit = 1;
        OpenMap();
        _world.ClearSelection();

        // The list grows to two rows in the poll that moves onto the second and presses; the release comes later.
        Frame(() =>
        {
            _mapRowLimit = 2;
            Move(RowCenter(1));
            Button(GlfwMouseButton.Left, true);
        });
        Frame();
        Assert.Empty(_world.Selection.ToArray());
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Single(_world.Selection.ToArray());
        Assert.True(_world.IsSelected(_units[1]));
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Equal(default, _mapPan);
    }

    [Fact]
    public void AMapPressHeldWhileTheListGrowsUnderItStaysTheMapsAndPressesNoRow()
    {
        _mapRowLimit = 1;
        OpenMap();
        _world.ClearSelection();

        // Pressed on the map where the third row will be; the list grows under the held button, which is let go there.
        Frame(() =>
        {
            Move(RowCenter(2));
            Button(GlfwMouseButton.Left, true);
        });
        Assert.Equal(1, _mapPresses);
        Frame(() =>
        {
            _mapRowLimit = 3;
            Move(RowCenter(2) + new float2(0, 2));
        });
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(1, _mapPresses);
        Assert.Equal(1, _mapReleases);
        Assert.Empty(_world.Selection.ToArray());
    }

    [Fact]
    public void AClickInThePollThatOpensTheMapReachesNeitherTheMapNorARow()
    {
        CommandView();
        var own = _world.Own.Id;
        _unitCount = MapUnitList.Collect(_snapshot, _units);
        var row = Array.IndexOf(_units, own, 0, _unitCount);

        // The map opens as a shortcut does, after the interface frame began: nothing of it was on screen.
        Frame(() =>
        {
            Move(RowCenter(row));
            Click();
        }, () =>
        {
            _surfaceOpen = true;
            _mapShown = true;
            _map.Reset();
            return true;
        });
        Frame();
        Frame();
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Equal([own], _world.Selection.ToArray());

        // The first click after the list is shown is the row's.
        Frame(() => Click());
        Frame();
        Assert.Empty(_world.Selection.ToArray());
        Assert.Equal(0, _mapPresses);
    }

    [Fact]
    public void ACourseMenuOpenedAndClickedInOnePollOrdersTheSelectionWithoutAMapClick()
    {
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        OpenMap();
        _world.SelectAllOwned();
        _menuTarget = _world.OwnPosition + new Vector3(800, 0, 0);
        Bridge.Consume(out _, out _);
        Bridge.ConsumeFleetOrders(fleet);

        // A right click on the map and a click on the menu it opens, in one poll.
        var menu = MapCourseMenu.Place(MapSpot, MenuSize, Screen, 1f);
        var move = MapCourseMenu.RowMin(menu, 0, 1f) + MapCourseMenu.RowSize(MenuSize, 1f) * 0.5f;
        Frame(() =>
        {
            Click(GlfwMouseButton.Right);
            Move(move);
            Click();
        });
        for (var i = 0; i < 4; i++)
            Frame();

        Assert.Equal(1, _mapRightClicks);
        Assert.Equal(1, _menuMoves);
        Assert.False(_menuOpen);
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Equal(default, _mapPan);
        Bridge.Consume(out var hasOrder, out var order);
        Assert.True(hasOrder);
        Assert.Equal(OrderKind.MoveTo, order.Kind);
        Assert.Equal(2, Bridge.ConsumeFleetOrders(fleet));
    }

    [Fact]
    public void ACourseMenuMovedByARightClickTakesTheNextClickAtItsNewPlace()
    {
        OpenMap();
        _world.SelectAllOwned();
        _menuTarget = _world.OwnPosition + new Vector3(800, 0, 0);
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Frame();
        Assert.True(_menuOpen);
        var first = _menuMin;

        // Moved by a right click elsewhere on the map, then clicked at its new place, all in one poll.
        var elsewhere = new float2(700, 200);
        var moved = MapCourseMenu.Place(elsewhere, MenuSize, Screen, 1f);
        Assert.NotEqual(first, moved);
        var move = MapCourseMenu.RowMin(moved, 0, 1f) + MapCourseMenu.RowSize(MenuSize, 1f) * 0.5f;
        Frame(() =>
        {
            Move(elsewhere);
            Click(GlfwMouseButton.Right);
            Move(move);
            Click();
        });
        for (var i = 0; i < 4; i++)
            Frame();

        Assert.Equal(moved, _menuMin);
        Assert.Equal(2, _mapRightClicks);
        Assert.Equal(1, _menuMoves);
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
    }

    [Fact]
    public void UnitRowsChangedWhileTheCourseMenuIsOpenDecideWhatItOrders()
    {
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        OpenMap();
        _world.SelectAllOwned();
        _menuTarget = _world.OwnPosition + new Vector3(800, 0, 0);
        Bridge.Consume(out _, out _);
        Bridge.ConsumeFleetOrders(fleet);
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Frame();
        Assert.True(_menuOpen);

        // One fleet hull taken out in the list; the menu stays open.
        var own = _world.Own.Id;
        var dropped = Array.FindIndex(_units, 0, _unitCount, id => id != own);
        var kept = Array.FindLastIndex(_units, _unitCount - 1, _unitCount, id => id != own);
        Frame(() =>
        {
            Move(RowCenter(dropped));
            Click();
        });
        Frame();
        Assert.True(_menuOpen);
        Assert.Equal(2, _world.Selection.Length);

        // Move here, pressed and let go in separate polls: the hull being flown and the one fleet hull left.
        Frame(() =>
        {
            Move(MenuRowCenter(0));
            Button(GlfwMouseButton.Left, true);
        });
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(1, _menuMoves);
        Bridge.Consume(out var hasOrder, out _);
        Assert.True(hasOrder);
        Assert.Equal(1, Bridge.ConsumeFleetOrders(fleet));
        Assert.Equal(_units[kept], fleet[0].Hull);

        // Cleared with the menu open again: Move here orders nothing at all.
        _world.ClearSelection();
        Frame(() =>
        {
            Move(MapSpot);
            Click(GlfwMouseButton.Right);
        });
        Frame();
        Frame();
        Frame(() =>
        {
            Move(MenuRowCenter(0));
            Click();
        });
        Frame();
        Assert.Equal(2, _menuMoves);
        Bridge.Consume(out hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Equal(0, Bridge.ConsumeFleetOrders(fleet));
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
    }

    [Fact]
    public void AUnitRowClickAddsOrRemovesThatHullAndLeavesTheOthers()
    {
        OpenMap();
        _world.SelectAllOwned();
        Assert.Equal(3, _world.Selection.Length);
        var picked = _units[1];

        // A move onto the row and a click in one poll: the row's, not the map's.
        Frame(() =>
        {
            Move(RowCenter(1));
            Click();
        });
        Frame();
        Assert.Equal(2, _world.Selection.Length);
        Assert.False(_world.IsSelected(picked));
        Assert.True(_world.IsSelected(_units[0]));
        Assert.True(_world.IsSelected(_units[2]));

        // The rows did not move under the pointer: the same click puts it back.
        Frame(() => Click());
        Frame();
        Assert.Equal(3, _world.Selection.Length);
        Assert.True(_world.IsSelected(picked));

        // From an empty selection a row adds just its hull.
        _world.ClearSelection();
        Frame(() => Click());
        Frame();
        Assert.Equal(1, _world.Selection.Length);
        Assert.True(_world.IsSelected(picked));
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
    }

    [Fact]
    public void WheelRightClickAndMiddleDragOnTheUnitListNeverReachTheMap()
    {
        OpenMap();
        Frame(() =>
        {
            Move(RowCenter(0));
            Wheel(2);
        });
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Frame(() => Button(GlfwMouseButton.Middle, true));
        Frame(() => Move(RowCenter(0) + new float2(200, 0)));
        Frame(() => Move(MapSpot));
        Frame(() => Button(GlfwMouseButton.Middle, false));
        Assert.Equal(0f, _mapWheel);
        Assert.Equal(0, _mapRightClicks);
        Assert.Equal(default, _mapPan);
        Assert.Equal(0, _mapPresses);

        // The same on the map is the map's.
        Frame(() => Wheel(2));
        Frame(() => Click(GlfwMouseButton.Right));
        Frame();
        Frame(() => Button(GlfwMouseButton.Middle, true));
        Frame(() => Move(MapSpot + new float2(40, 10)));
        Frame(() => Button(GlfwMouseButton.Middle, false));
        Assert.Equal(2f, _mapWheel);
        Assert.Equal(1, _mapRightClicks);
        Assert.NotEqual(default, _mapPan);
    }

    [Fact]
    public void ADragBegunOnTheUnitListNeverBecomesAMapBoxAndAMapBoxPressesNoRow()
    {
        OpenMap();
        _world.SelectAllOwned();

        // Pressed on a row, let go on the map: no map gesture, and no row click either.
        Frame(() =>
        {
            Move(RowCenter(0));
            Button(GlfwMouseButton.Left, true);
        });
        Frame(() => Move(MapSpot));
        Frame(() => Move(MapSpot + new float2(60, 60)));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(0, _mapPresses);
        Assert.Equal(0, _mapReleases);
        Assert.Equal(3, _world.Selection.Length);

        // Pressed on the map, dragged across the list and let go on a row: the map's box, and no row click.
        Frame(() =>
        {
            Move(MapSpot);
            Button(GlfwMouseButton.Left, true);
        });
        Frame(() => Move(RowCenter(1) + new float2(30, 0)));
        Frame(() => Move(RowCenter(1)));
        Assert.True(_map.Boxing);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(1, _mapPresses);
        Assert.Equal(1, _mapReleases);
        Assert.True(_map.BoxMoved);
        Assert.Equal(3, _world.Selection.Length);
    }

    [Fact]
    public void MapMovesGoToExactlyTheSelectedHullsAndNowhereWhenNoneIsSelected()
    {
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        var target = _world.OwnPosition + new Vector3(800, 0, 0);
        var own = _world.Own.Id;
        _unitCount = MapUnitList.Collect(_snapshot, _units);
        var others = _units.AsSpan(0, _unitCount).ToArray().Where(id => id != own).ToArray();
        Assert.Equal(2, others.Length);
        Bridge.Consume(out _, out _);
        Bridge.ConsumeFleetOrders(fleet);

        // All three, then one fleet hull taken out of the list: the two left are ordered, the third is not.
        _world.SelectAllOwned();
        Assert.Equal(3, _world.Selection.Length);
        foreach (var id in _world.Selection)
        {
            Assert.True(_world.TryGetHull(id, out var hull));
            Assert.Equal(_snapshot.PlayerId, hull.Owner);
        }

        _world.Select(others[0], true);
        _world.OrderMoveSelected(Bridge, target);
        Bridge.Consume(out var hasOrder, out var order);
        Assert.True(hasOrder);
        Assert.Equal(OrderKind.MoveTo, order.Kind);
        Assert.Equal(1, Bridge.ConsumeFleetOrders(fleet));
        Assert.Equal(others[1], fleet[0].Hull);
        Assert.Equal(OrderKind.MoveTo, fleet[0].Order.Kind);

        // The hull being flown taken out as well: only the one fleet hull is ordered.
        _world.Select(own, true);
        _world.OrderMoveSelected(Bridge, target);
        Bridge.Consume(out hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Equal(1, Bridge.ConsumeFleetOrders(fleet));
        Assert.Equal(others[1], fleet[0].Hull);

        // Cleared: nothing is ordered, not even the hull being flown.
        _world.ClearSelection();
        _world.OrderMoveSelected(Bridge, target);
        Bridge.Consume(out hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Equal(0, Bridge.ConsumeFleetOrders(fleet));

        // A hull that is gone is dropped from the selection, and does not make it fall back to the own hull.
        _world.Select(0xFFFF_FF00u, false);
        _world.OrderMoveSelected(Bridge, target);
        Assert.Equal(0, _world.Selection.Length);
        Bridge.Consume(out hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Equal(0, Bridge.ConsumeFleetOrders(fleet));

        // Outside the map an empty selection still means the hull being flown.
        _world.OrderMove(Bridge, target);
        Bridge.Consume(out hasOrder, out order);
        Assert.True(hasOrder);
        Assert.Equal(OrderKind.MoveTo, order.Kind);
    }

    [Fact]
    public void TheMapTakesControlOfExactlyOneSelectedOwnShipWithoutClosing()
    {
        var own = _world.Own.Id;
        _unitCount = MapUnitList.Collect(_snapshot, _units);
        var others = _units.AsSpan(0, _unitCount).ToArray().Where(id => id != own).ToArray();
        Assert.Equal(2, others.Length);
        Bridge.ConsumeControlRequest(out _);
        // The map is a surface: flight's own T handling is off while it is open.
        _surfaceOpen = true;

        bool Press(bool keyboard = true)
        {
            var sent = false;
            Frame(() => Key(GlfwKey.T, true));
            sent = _world.SwitchToSelectedFromMap(Bridge, keyboard);
            Frame(() => Key(GlfwKey.T, false));
            return sent;
        }

        // Nothing selected, the hull being flown, several, a rock with a hull, a stale id: no request.
        _world.ClearSelection();
        Assert.False(Press());
        _world.Select(own, false);
        Assert.False(Press());
        _world.Select(others[0], true);
        Assert.False(Press());
        _world.ClearSelection();
        _world.Select(0xFFFF_FF00u, false);
        Assert.False(Press());
        Assert.False(Bridge.ConsumeControlRequest(out _));

        // Typing owns the keyboard.
        _world.Select(others[0], false);
        Assert.False(Press(false));
        Assert.False(Bridge.ConsumeControlRequest(out _));

        // One other own ship: the request names it, the selection stays, and nothing moves until a snapshot says so.
        Assert.True(Press());
        Assert.True(Bridge.ConsumeControlRequest(out var requested));
        Assert.Equal(others[0], requested);
        Assert.Equal(1, _world.Selection.Length);
        Assert.Equal(others[0], _world.Selection[0]);
        Assert.Equal(own, _world.Own.Id);

        // A held key sends nothing more: only the frame of the press counts.
        Frame(() => Key(GlfwKey.T, true));
        Assert.True(_world.SwitchToSelectedFromMap(Bridge, true));
        Assert.True(Bridge.ConsumeControlRequest(out _));
        Frame();
        Assert.False(_world.SwitchToSelectedFromMap(Bridge, true));
        Frame(() => Key(GlfwKey.T, true));
        Assert.False(_world.SwitchToSelectedFromMap(Bridge, true));
        Assert.False(Bridge.ConsumeControlRequest(out _));
        Frame(() => Key(GlfwKey.T, false));
    }

    [Fact]
    public void TheMapSwitchKeyFollowsTheBindingFileNotTheLetterT()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"actions":{"SwitchHull":["Key:G"]},"axes":{}}""");
            var rebound = new WorldView(_devices, ActionMap.Load(path), new ClientSettings(), _jobs, null!, FleetContent.Value.Designs);
            _unitCount = MapUnitList.Collect(_snapshot, _units);
            var other = _units.AsSpan(0, _unitCount).ToArray().First(id => id != _world.Own.Id);
            Bridge.ConsumeControlRequest(out _);

            bool Press(GlfwKey key)
            {
                _devices.BeginFrame();
                Key(key, true);
                rebound.Update(_snapshot, Bridge, 1f / 60f, false, Screen, Screen, false);
                var sent = rebound.SwitchToSelectedFromMap(Bridge, true);
                _devices.BeginFrame();
                Key(key, false);
                return sent;
            }

            rebound.Update(_snapshot, Bridge, 1f / 60f, false, Screen, Screen, false);
            rebound.Select(other, false);
            Assert.Equal("G", rebound.SwitchKeyName);
            Assert.False(Press(GlfwKey.T));
            Assert.False(Bridge.ConsumeControlRequest(out _));
            Assert.True(Press(GlfwKey.G));
            Assert.True(Bridge.ConsumeControlRequest(out var requested));
            Assert.Equal(other, requested);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheMapSwitchRefusesARockWithAShipAndAHullThatIsNotTheirs()
    {
        _surfaceOpen = true;
        _unitCount = MapUnitList.Collect(_snapshot, _units);
        var other = _units.AsSpan(0, _unitCount).ToArray().First(id => id != _world.Own.Id);
        Bridge.ConsumeControlRequest(out _);

        bool Press()
        {
            Frame(() => Key(GlfwKey.T, true));
            var sent = _world.SwitchToSelectedFromMap(Bridge, true);
            Frame(() => Key(GlfwKey.T, false));
            return sent;
        }

        // A ship and an asteroid selected together: not one ship, so nothing is taken. The asteroid list is private
        // to the view and only the command view fills it, so the test fills it as a pick there would.
        _world.Select(other, false);
        var rocks = typeof(WorldView).GetField("_selectedRocks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var count = typeof(WorldView).GetField("_selectedRockCount", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((RockRef[])rocks.GetValue(_world)!)[0] = new RockRef(new SectorCoord(0, 0, 0), 0);
        count.SetValue(_world, 1);
        Assert.False(Press());
        Assert.False(Bridge.ConsumeControlRequest(out _));
        _world.ClearSelection();

        // A hull another player owns cannot be selected for this: it is pruned and nothing is requested.
        ref var hull = ref FindHull(other);
        var owner = hull.Owner;
        hull.Owner = owner + 1;
        try
        {
            _world.Select(other, false);
            Assert.False(Press());
            Assert.Equal(0, _world.Selection.Length);
            Assert.False(Bridge.ConsumeControlRequest(out _));
        }
        finally
        {
            hull.Owner = owner;
        }
    }

    private ref HullView FindHull(uint id)
    {
        for (var i = 0; i < _snapshot.HullCount; i++)
        {
            if (_snapshot.Hulls[i].Id == id)
                return ref _snapshot.Hulls[i];
        }

        throw new InvalidOperationException("no such hull");
    }

    [Fact]
    public void TheMapSwitchKeyIsNotReadWhileTypingOrWhileAMenuOrControlsOwnTheKeyboard()
    {
        // A real text field takes focus through the frame path, then the production gate says no key is available.
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
        _surfaceOpen = true;
        _floatingFull = true;
        _floatingField = true;
        _floating = new FloatingWindow { Open = true, Pinned = true };
        _unitCount = MapUnitList.Collect(_snapshot, _units);
        var other = _units.AsSpan(0, _unitCount).ToArray().First(id => id != _world.Own.Id);
        Bridge.ConsumeControlRequest(out _);
        Frame(() => Move(EmptySpace));
        Frame(() => Move(FieldOf(_floating)));
        Frame(() => Click());
        Frame();
        Assert.True(ImGui.GetIO().WantTextInput);

        _world.Select(other, false);
        Frame(() => Key(GlfwKey.T, true));
        var typing = ImGui.GetIO().WantTextInput;
        var available = WorldView.MapSwitchKeyAvailable(false, false, false, typing);
        Assert.False(available);
        Assert.False(_world.SwitchToSelectedFromMap(Bridge, available));
        Assert.False(Bridge.ConsumeControlRequest(out _));

        // The same press with nothing in the way is available, and each owner of the keyboard alone takes it away.
        Assert.True(WorldView.MapSwitchKeyAvailable(false, false, false, false));
        Assert.False(WorldView.MapSwitchKeyAvailable(true, false, false, false));
        Assert.False(WorldView.MapSwitchKeyAvailable(false, true, false, false));
        Assert.False(WorldView.MapSwitchKeyAvailable(false, false, true, false));
        FloatingWindow.ReleaseKeyboard();
    }

    [Fact]
    public void AMoveOntoAQuickButtonAndAClickInOnePollAreTheButtonsNotTheWorlds()
    {
        CommandView();
        Frame(() =>
        {
            Move(OverButton);
            Click();
        });
        Frame();

        // The world did not select behind the button; Dear ImGui completed the click on the next frame.
        Assert.Equal(1, _world.Selection.Length);
        Assert.Equal(1, _buttonClicks);

        // The same click on empty space is the world's: it clears the selection.
        Frame(() =>
        {
            Move(EmptySpace);
            Click();
        });
        Assert.Equal(0, _world.Selection.Length);
        Assert.Equal(1, _buttonClicks);
    }

    [Theory]
    [InlineData("ToggleControls")]
    [InlineData("TogglePlayers")]
    [InlineData("ToggleSocial")]
    [InlineData("ToggleChat")]
    public void MouseShortcutsUseCurrentHoverAndIgnoreCaptureTransitionClicks(string actionName)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, $$$"""{"actions":{"{{{actionName}}}":["Mouse:Left"]},"axes":{}}""");
            var actions = ActionMap.Load(path);
            var action = Enum.Parse<InputAction>(actionName);
            var shortcuts = 0;
            bool Shortcut()
            {
                var pressed = actions.InterfaceShortcutPressed(_devices, action, ImGui.GetIO().WantTextInput, _ui.PointerOverInterface);
                if (pressed)
                    shortcuts++;
                return pressed;
            }

            // Shift and a click in one poll from the captured pilot view: the click belongs to neither owner.
            Frame(() =>
            {
                Key(GlfwKey.LeftShift, true);
                Move(EmptySpace);
                Click();
            }, Shortcut);
            Assert.Equal(0, shortcuts);
            _world.SetMode(ViewMode.Command);
            Frame();

            Frame(() =>
            {
                Move(OverButton);
                Click();
            }, Shortcut);
            Frame();
            Assert.Equal(0, shortcuts);
            Assert.Equal(1, _buttonClicks);

            // Leaving the button and clicking empty space in one poll must enable the shortcut immediately.
            Frame(() =>
            {
                Move(EmptySpace);
                Click();
            }, Shortcut);
            Assert.Equal(1, shortcuts);
            Assert.Equal(1, _world.Selection.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ShortcutsOpenAndCloseSurfacesWithTheCorrectCursorInTheSameFrame()
    {
        Assert.True(_router.Captured);
        Frame(shortcut: () => { _surfaceOpen = true; return true; });
        Assert.False(_router.Captured);
        Frame(shortcut: () => { _surfaceOpen = false; return true; });
        Assert.True(_router.Captured);
    }

    [Fact]
    public void TheCommandViewShowsCoverageOfTheSelectedShipsOnlyAndTheFlownOneWhenNothingIsSelected()
    {
        CommandView();
        var coverage = new SensorCoverage();
        coverage.Collect(_snapshot, _world);
        Assert.Equal(3, coverage.Count);

        // CommandView leaves the flown ship selected; clearing it falls back to the flown ship's own sensor.
        _world.ClearSelection();
        coverage.SelectActive(_world.Selection);
        Assert.Equal(1, coverage.ActiveCount);
        Assert.True(coverage.Piloted[coverage.ActiveIndex(0)]);

        _world.SelectAllOwned();
        coverage.SelectActive(_world.Selection);
        Assert.Equal(3, coverage.ActiveCount);

        // Only the other ship selected: only its sensor shows, not the flown one's.
        _world.ClearSelection();
        for (var i = 0; i < _snapshot.HullCount; i++)
        {
            ref var hull = ref _snapshot.Hulls[i];
            if (hull.Owner == _snapshot.PlayerId && !hull.IsOwn)
            {
                _world.AddToSelection(hull.Id);
                break;
            }
        }

        coverage.SelectActive(_world.Selection);
        Assert.Equal(1, coverage.ActiveCount);
        Assert.False(coverage.Piloted[coverage.ActiveIndex(0)]);
    }

    [Fact]
    public void WheelAndMiddleDragOverAQuickButtonLeaveTheCommandCameraAlone()
    {
        CommandView();
        var distance = _world.CommandDistance;
        Frame(() =>
        {
            Move(OverButton);
            Wheel(3);
        });
        Assert.Equal(distance, _world.CommandDistance);

        Frame(() => Button(GlfwMouseButton.Middle, true));
        Frame(() => Move(OverButton + new float2(-60, 8)));
        Frame(() => Move(EmptySpace));
        Frame(() => Move(EmptySpace + new float2(40, -40)));
        Assert.True(_world.CommandFollowing);
        Frame(() => Button(GlfwMouseButton.Middle, false));

        // Over empty space the wheel is the world's.
        Frame(() => Wheel(3));
        Assert.NotEqual(distance, _world.CommandDistance);
    }

    [Fact]
    public void ShiftAndAClickInOnePollReachNeitherTheHiddenInterfaceNorTheWorld()
    {
        Frame(() => Move(OverButton));
        Frame();
        Assert.True(_router.Captured);

        // Hidden: a click over where the button is reaches nothing.
        Frame(() => Click());
        Frame();
        Assert.Equal(0, _buttonClicks);

        // Shift and a right press in the same poll: made while the pointer was hidden, so neither the button nor
        // the camera drag gets it, even while it stays held and moves.
        Frame(() =>
        {
            Key(GlfwKey.LeftShift, true);
            Click();
            Button(GlfwMouseButton.Right, true);
        });
        Frame(() => Move(OverButton + new float2(-80, 30)));
        Frame(() => Move(EmptySpace));
        Assert.False(_router.Captured);
        Assert.False(_world.FreeLook);
        Assert.Equal(0, _buttonClicks);
        Frame(() => Button(GlfwMouseButton.Right, false));

        // Nothing is stuck: the next click on the button is the interface's.
        Frame(() => Move(OverButton));
        Frame(() => Click());
        Frame();
        Assert.Equal(1, _buttonClicks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShiftReleaseAndAClickInOnePollPressNoButton(bool releaseInSamePoll)
    {
        PilotWithShift();
        Frame(() => Move(OverButton));
        Frame(() =>
        {
            Button(GlfwMouseButton.Left, true);
            if (releaseInSamePoll)
                Button(GlfwMouseButton.Left, false);
            Key(GlfwKey.LeftShift, false);
        });
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Frame();
        Assert.True(_router.Captured);
        Assert.Equal(0, _buttonClicks);
        Assert.False(_world.FreeLook);
    }

    [Fact]
    public void CapturingCancelsMouseInputWithoutDiscardingQueuedKeyboardAndText()
    {
        PilotWithShift();
        Frame(() => Move(OverButton));
        var io = ImGui.GetIO();
        Frame(() =>
        {
            Button(GlfwMouseButton.Left, true);
            io.AddKeyEvent(ImGuiKey.F1, true);
            io.AddInputCharacter('x');
            Wheel(3);
            Button(GlfwMouseButton.Left, false);
            Key(GlfwKey.LeftShift, false);
        }, shortcut: () =>
        {
            // Text is available during the frame, then ImGui clears it at EndFrame.
            Assert.Equal((uint)'x', (uint)Assert.Single(io.InputQueueCharacters));
            return false;
        });
        Assert.True(_router.Captured);
        Assert.True(ImGui.IsKeyDown(ImGuiKey.F1));
        Assert.Equal(0f, io.MouseWheel);
        Assert.Equal(UiPointerInput.Absent, io.MousePos);
        Frame(() => io.AddKeyEvent(ImGuiKey.F1, false));
        Frame();
        Assert.False(ImGui.IsKeyDown(ImGuiKey.F1));
        Assert.Equal(0, _buttonClicks);
    }

    [Fact]
    public void CapturingCancelsAnActiveMousePressBeforeItsLaterRelease()
    {
        PilotWithShift();
        Frame(() => Move(OverButton));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(ImGui.IsAnyItemActive());
        Frame(() => Key(GlfwKey.LeftShift, false));
        Assert.False(ImGui.IsAnyItemActive());
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame();
        Assert.Equal(0, _buttonClicks);
        Frame(() => Click());
        Frame();
        Assert.Equal(1, _buttonClicks);
    }

    [Fact]
    public void SwitchingToCommandGivesTheNewViewNoneOfTheSwitchFramesMouse()
    {
        Frame(() => Move(EmptySpace));
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.True(_router.Captured);

        // N, a click and the wheel in one poll from the pilot view, where the world owned the mouse.
        Frame(() =>
        {
            Key(GlfwKey.N, true);
            Click();
            Wheel(3);
        });
        Assert.Equal(ViewMode.Command, _world.Mode);
        Assert.Equal(150f, _world.CommandDistance);
        Assert.Equal(1, _world.Selection.Length);
    }

    /// <summary>
    /// A control being captured on the Controls page is taken before the world reads anything: the key reaches
    /// neither the command-view toggle nor flight, held keys steer nothing, and the key is only let go at the end of
    /// the frame the capture finished in, so the press that ended it is not read by anything after it either.
    /// </summary>
    [Fact]
    public void ACapturedKeyIsSwallowedAndNothingReachesTheWorldUntilTheFrameAfter()
    {
        Frame(() => Move(EmptySpace));
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Sent();
        var capture = new ControlCapture(_actions);
        capture.Begin(ControlSlot.Of(InputAction.Boost), 0);
        Assert.True(_actions.Suspended);

        // W is held for thrust and N, which opens the command view, goes down in the same poll.
        var result = CaptureResult.Waiting;
        Frame(() => Key(GlfwKey.W, true));
        Assert.Equal(0f, Sent().Forward);
        Frame(() => Key(GlfwKey.N, true), () => (result = capture.Update(_devices)) != CaptureResult.Waiting);
        Assert.Equal(CaptureResult.Captured, result);
        Assert.Equal(new InputBinding(InputBinding.Source.Key, (int)GlfwKey.N), capture.Binding);
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        var sent = Sent();
        Assert.Equal(0f, sent.Forward);
        Assert.False(sent.Boost);
        Assert.False(sent.ToggleDampeners);

        // Nothing after the capture in the same frame sees the press either: Escape and the command key read as up.
        Assert.False(_actions.Pressed(_devices, InputAction.ToggleCommand, true));
        capture.EndFrame();
        Assert.False(_actions.Suspended);

        // Released and pressed again, the key is the world's once more.
        Frame(() => Key(GlfwKey.N, false));
        Frame(() => Key(GlfwKey.N, true));
        Assert.Equal(ViewMode.Command, _world.Mode);
    }

    [Fact]
    public void EscapeCancelsACaptureWithoutBeingTheBackPressOrTheMenu()
    {
        Frame(() => Move(EmptySpace));
        var capture = new ControlCapture(_actions);
        capture.Begin(ControlSlot.Of(InputAction.Boost), -1);
        var result = CaptureResult.Waiting;
        var backSeen = false;
        Frame(() => Key(GlfwKey.Escape, true), () =>
        {
            result = capture.Update(_devices);
            // The page reads Escape as "back" after the capture; with the map suspended it must not.
            backSeen = _actions.Pressed(_devices, InputAction.Pause, true) || _actions.InterfaceShortcutPressed(_devices, InputAction.Pause, false, false);
            return true;
        });
        Assert.Equal(CaptureResult.Cancelled, result);
        Assert.False(backSeen);
        capture.EndFrame();
        Assert.False(_actions.Suspended);
        Assert.Equal(ViewMode.Pilot, _world.Mode);
    }

    [Fact]
    public void TheCommandKeyShowsThePointerInItsOwnFrameAndThePilotViewTakesItBack()
    {
        Frame(() => Move(EmptySpace));
        Assert.True(_router.Captured);

        // N without Shift: shown in the same frame, no release and recapture in between.
        Frame(() => Key(GlfwKey.N, true));
        Assert.Equal(ViewMode.Command, _world.Mode);
        Assert.False(_router.Captured);
        Frame(() => Key(GlfwKey.N, false));
        Frame(() => Move(EmptySpace));
        Assert.False(_router.Captured);

        // The following frames are the world's: wheel zoom, middle-drag pan, a click on empty space.
        var distance = _world.CommandDistance;
        Frame(() => Wheel(2));
        Assert.NotEqual(distance, _world.CommandDistance);
        Frame(() => Button(GlfwMouseButton.Middle, true));
        Frame(() => Move(EmptySpace + new float2(40, -40)));
        Frame(() => Button(GlfwMouseButton.Middle, false));
        Assert.False(_world.CommandFollowing);
        Assert.Equal(1, _world.Selection.Length);
        Frame(() => Click());
        Assert.Equal(0, _world.Selection.Length);

        // Shift in the command view changes nothing: the pointer stays shown either way.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Assert.False(_router.Captured);
        Frame(() => Key(GlfwKey.LeftShift, false));
        Assert.False(_router.Captured);

        // Back to the pilot view: captured again in the same frame.
        Frame(() => Key(GlfwKey.N, true));
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.True(_router.Captured);
        Frame(() => Key(GlfwKey.N, false));

        // With Shift held, returning to the pilot view leaves the pointer shown.
        Frame(() => Key(GlfwKey.N, true));
        Frame(() => Key(GlfwKey.N, false));
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Key(GlfwKey.N, true));
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.False(_router.Captured);
    }

    [Fact]
    public void ShiftPressedOrReleasedDuringACommandDragDoesNotEndIt()
    {
        CommandView();
        Frame(() => Button(GlfwMouseButton.Middle, true));
        Frame(() =>
        {
            Key(GlfwKey.LeftShift, true);
            Move(EmptySpace + new float2(20, -20));
        });
        Frame(() =>
        {
            Key(GlfwKey.LeftShift, false);
            Move(EmptySpace + new float2(40, -40));
        });
        // The pan reached the world through both Shift changes and broke the follow on the own hull.
        Assert.False(_world.CommandFollowing);
        Frame(() => Button(GlfwMouseButton.Middle, false));
    }

    [Fact]
    public void ShiftKeepsItsCommandViewMeaningsWithoutCapturingThePointer()
    {
        CommandView();
        var focus = _world.CommandFocus;

        // Shift + left drag slides the plane, with the pointer shown throughout.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Move(EmptySpace + new float2(0, -120)));
        Assert.False(_router.Captured);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame(() => Key(GlfwKey.LeftShift, false));
        Assert.NotEqual(focus.Y, _world.CommandFocus.Y);
        Assert.False(_router.Captured);
    }

    [Fact]
    public void PilotSpaceBoostsAndRAndFMoveVerticallyWithoutCommandFocus()
    {
        Frame();
        Bridge.Consume(out _, out _);
        Frame(() => Key(GlfwKey.Space, true));
        var sent = Sent();
        Assert.True(sent.Boost);
        Assert.Equal(0f, sent.Vertical);
        Frame(() => Key(GlfwKey.Space, false));

        Frame(() => Key(GlfwKey.R, true));
        sent = Sent();
        Assert.Equal(1f, sent.Vertical);
        Assert.False(sent.Boost);
        Frame(() => Key(GlfwKey.R, false));

        var following = _world.CommandFollowing;
        Frame(() => Key(GlfwKey.F, true));
        sent = Sent();
        Assert.Equal(-1f, sent.Vertical);
        Assert.False(sent.Boost);
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.Equal(following, _world.CommandFollowing);
        Assert.True(_router.Captured);
    }

    [Theory]
    [InlineData(JumpPhase.Align)]
    [InlineData(JumpPhase.Charge)]
    [InlineData(JumpPhase.Tunnel)]
    [InlineData(JumpPhase.Arrive)]
    public void BoostPressedHeldTappedOrLetGoDuringAJumpSendsNoOrderAndKeepsThePrompt(JumpPhase phase)
    {
        var destination = Ahead(100000);
        CommandView();
        _world.OrderJump(Bridge, destination);
        for (var i = 0; i < 3; i++)
            Frame();
        Assert.Equal(destination, _world.NavTarget);
        _world.SetMode(ViewMode.Pilot);
        Frame();
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Bridge.Consume(out _, out _);

        // The hull is part way through the jump the pilot started.
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        own.Jump = phase;
        own.Order = phase == JumpPhase.Arrive ? default : new HullOrder { Kind = OrderKind.Jump, Target = destination };
        var expected = phase switch
        {
            JumpPhase.Align => JumpPrompt.Aligning,
            JumpPhase.Charge => JumpPrompt.Working,
            JumpPhase.Tunnel => JumpPrompt.Transit,
            _ => JumpPrompt.None,
        };
        var refusedAt = _world.NavRefusedAt;

        void Settled(string what)
        {
            var sent = Bridge.Consume(out var hasOrder, out var order);
            Assert.False(hasOrder, $"{what} sent order {order.Kind}");
            Assert.Equal(expected, HudLayout.Prompt(_world.NavTarget is not null, _world.NavAimed, false, _snapshot.Hulls[_snapshot.OwnHull].Jump, _snapshot.Hulls[_snapshot.OwnHull].Order.Kind == OrderKind.Jump, false));
            Assert.Equal(refusedAt, _world.NavRefusedAt);
            _ = sent;
        }

        // Pressed, held, released, then tapped within one poll.
        Frame(() => Key(GlfwKey.Space, true));
        Settled("press");
        for (var i = 0; i < 5; i++)
        {
            Frame();
            Settled("hold");
        }

        Frame(() => Key(GlfwKey.Space, false));
        Settled("release");
        Frame(() =>
        {
            Key(GlfwKey.Space, true);
            Key(GlfwKey.Space, false);
        });
        Settled("tap");
        Frame(() => Key(GlfwKey.Space, true));
        Frame(() => Key(GlfwKey.Space, false));
        Settled("tap over frames");

        // Halt is the cancel: it sends the empty order.
        Frame(() => Key(GlfwKey.H, true));
        Bridge.Consume(out var cancelled, out var halt);
        Assert.True(cancelled);
        Assert.Equal(OrderKind.None, halt.Kind);
    }

    [Fact]
    public void StartingAJumpClearsTheTargetButPlottingItDoesNot()
    {
        var destination = Ahead(100000);
        CommandView();
        _world.OrderJump(Bridge, destination);
        for (var i = 0; i < 3; i++)
            Frame();
        _world.SetMode(ViewMode.Pilot);
        Frame();
        _world.TargetNearestHull();
        Assert.NotEqual(0u, _world.TargetHull);

        // A plotted course is a route: the target stays.
        Frame();
        Assert.NotEqual(0u, _world.TargetHull);

        // The drive starting on it takes the target away, and it stays gone for the rest of the jump.
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        own.Jump = JumpPhase.Align;
        own.Order = new HullOrder { Kind = OrderKind.Jump, Target = destination };
        Frame();
        Assert.Equal(0u, _world.TargetHull);
        Assert.Null(_world.TargetRock);
        own.Jump = JumpPhase.Charge;
        Frame();
        Assert.Equal(0u, _world.TargetHull);
    }

    [Fact]
    public void AClickHeldThroughTheCommandKeyNeverBecomesACommandAction()
    {
        Frame(() => Move(EmptySpace));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Key(GlfwKey.N, true));
        Assert.Equal(ViewMode.Command, _world.Mode);
        Assert.Equal(1, _world.Selection.Length);

        // Dragged and released in the command view: no box, no click that clears the selection.
        Frame(() => Move(EmptySpace + new float2(200, -150)));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.Equal(1, _world.Selection.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwitchingToPilotDoesNotTurnTheViewWithTheSwitchFramesMotion(bool alt)
    {
        CommandView();
        if (alt)
            Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() =>
        {
            Key(GlfwKey.N, true);
            Move(EmptySpace + new float2(300, 0));
        });
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.Equal(!alt, _router.Captured);
        var aim = Sent().Aim;
        Assert.True(Vector3.Distance(aim, Nose) < 1e-4f, $"aim {aim} nose {Nose}");
    }

    private uint OwnId => _snapshot.Hulls[_snapshot.OwnHull].Id;

    private uint RemoteOwnedId()
    {
        for (var i = 0; i < _snapshot.HullCount; i++)
            if (!_snapshot.Hulls[i].IsOwn && _snapshot.Hulls[i].Owner == _snapshot.PlayerId)
                return _snapshot.Hulls[i].Id;
        throw new InvalidOperationException("no other owned hull");
    }

    /// <summary>Opens the command view's menu at an empty place with the pointer there, settled and drawn.</summary>
    private void OpenCourseMenu(Double3 target)
    {
        CommandView();
        _courseMenuShown = true;
        Frame(() => Move(EmptySpace));
        _world.CourseMenu.Open(EmptySpace, target, _world.Time);
        for (var i = 0; i < 10; i++)
            Frame();
        Assert.True(_world.CourseMenu.IsOpen);
        Bridge.Consume(out _, out _);
        Span<FleetOrder> drain = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        Bridge.ConsumeFleetOrders(drain);
        Bridge.ConsumePlot(out _);
    }

    private Double3 Ahead(double metres) => _world.OwnPosition + new Double3(0, 0, -metres);

    private int FleetOrdersSent(Span<FleetOrder> into) => Bridge.ConsumeFleetOrders(into);

    [Fact]
    public void ARightClickInTheCommandViewOpensTheCourseMenuAndOrdersNothing()
    {
        CommandView();
        _courseMenuShown = true;
        Frame(() =>
        {
            Move(EmptySpace);
            Button(GlfwMouseButton.Right, true);
        });
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.True(_world.CourseMenu.IsOpen);
        Assert.Equal(EmptySpace, _world.CourseMenu.At);
        // The point is on the command plane, where the pointer was when the button came up.
        Assert.InRange(Math.Abs(_world.CourseMenu.Target.Y - _world.CommandFocus.Y), 0.0, 1.0);
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        Bridge.Consume(out var hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Equal(0, Bridge.ConsumeFleetOrders(fleet));
        Assert.False(Bridge.ConsumePlot(out _));
        Assert.Null(_world.NavTarget);
    }

    [Fact]
    public void ARightDragInTheCommandViewStillOnlyTurnsTheCamera()
    {
        CommandView();
        _courseMenuShown = true;
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(120, -30)));
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.False(_world.CourseMenu.IsOpen);
    }

    [Fact]
    public void AClickElsewhereClosesTheCourseMenuAndOnlyCloses()
    {
        OpenCourseMenu(Ahead(100000));
        Assert.Equal(1, _world.Selection.Length);
        Frame(() =>
        {
            Move(EmptySpace + new float2(500, -300));
            Click();
        });
        Frame();
        Assert.False(_world.CourseMenu.IsOpen);
        // A plain click on empty space clears the selection; this one was only the menu's.
        Assert.Equal(1, _world.Selection.Length);
        Assert.Equal(0, _courseMoves + _courseJumps);

        // A right click elsewhere closes it and opens another at the new point.
        OpenCourseMenu(Ahead(100000));
        var elsewhere = EmptySpace + new float2(500, -300);
        Frame(() =>
        {
            Move(elsewhere);
            Button(GlfwMouseButton.Right, true);
        });
        Assert.False(_world.CourseMenu.IsOpen);
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.True(_world.CourseMenu.IsOpen);
        Assert.Equal(elsewhere, _world.CourseMenu.At);
    }

    [Fact]
    public void EscapeClosesTheCourseMenuBeforeTheCommandViewAndLeavesTheViewAlone()
    {
        OpenCourseMenu(Ahead(100000));
        Assert.Equal(ScreenHost.BackStep.CourseMenu, ScreenHost.NextBackStep(false, false, _world.CourseMenu.IsOpen, false, false, false, ViewMode.Command));
        Assert.Equal(ScreenHost.BackStep.SessionMenu, ScreenHost.NextBackStep(false, true, true, false, false, false, ViewMode.Command));
        Assert.Equal(ScreenHost.BackStep.PilotView, ScreenHost.NextBackStep(false, false, false, false, false, false, ViewMode.Command));
        Assert.Equal(ScreenHost.BackStep.OpenMenu, ScreenHost.NextBackStep(false, false, false, false, false, false, ViewMode.Pilot));
        Assert.True(_world.CourseMenu.Close());
        Frame();
        Assert.Equal(ViewMode.Command, _world.Mode);
        Assert.False(_world.CourseMenu.Close());

        // Leaving the command view takes the menu with it.
        _world.CourseMenu.Open(EmptySpace, Ahead(100000), _world.Time);
        _world.SetMode(ViewMode.Pilot);
        Assert.False(_world.CourseMenu.IsOpen);
    }

    [Fact]
    public void MoveHereInTheCourseMenuIssuesTheMoveAndClosesIt()
    {
        OpenCourseMenu(Ahead(100000));
        Frame(() =>
        {
            Move(CourseRow(0));
            Click();
        });
        for (var i = 0; i < 3; i++)
            Frame();
        Assert.Equal(1, _courseMoves);
        Assert.False(_world.CourseMenu.IsOpen);
        Bridge.Consume(out var hasOrder, out var order);
        Assert.True(hasOrder);
        Assert.Equal(OrderKind.MoveTo, order.Kind);
        Assert.Equal(1, _world.Selection.Length);
    }

    [Fact]
    public void JumpHerePlotsTheShipBeingFlownAndOrdersTheOthers()
    {
        var far = Ahead(100000);
        OpenCourseMenu(far);

        // The ship being flown: only plotted. The pilot starts it with NAV and boost.
        var plan = _world.PlanJump(far);
        Assert.Equal(JumpBlock.None, plan.Block);
        Assert.Equal(1, plan.Ready);
        Assert.True(plan.PlotsOnly);
        Assert.True(plan.Reference.Blind);
        Assert.InRange(plan.Reference.Risk, 0.027f, 0.028f);
        Frame(() =>
        {
            Move(CourseRow(1));
            Click();
        });
        for (var i = 0; i < 3; i++)
            Frame();
        Assert.Equal(1, _courseJumps);
        Assert.False(_world.CourseMenu.IsOpen);
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        Bridge.Consume(out var hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Equal(0, Bridge.ConsumeFleetOrders(fleet));
        Assert.True(Bridge.ConsumePlot(out var plot));
        Assert.Equal(OwnId, plot.Hull);
        Assert.Equal(far, plot.Target);
        Assert.Equal(far, _world.NavTarget);

        // A ship nobody flies: an order it carries out by itself, and no plot.
        var remote = RemoteOwnedId();
        _world.ClearSelection();
        _world.Select(remote, false);
        _world.CourseMenu.Open(EmptySpace, far, _world.Time);
        for (var i = 0; i < 10; i++)
            Frame();
        plan = _world.PlanJump(far);
        Assert.Equal(1, plan.ReadyRemote);
        Assert.False(plan.PlotsOnly);
        Frame(() =>
        {
            Move(CourseRow(1));
            Click();
        });
        for (var i = 0; i < 3; i++)
            Frame();
        Assert.Equal(2, _courseJumps);
        Assert.Equal(1, Bridge.ConsumeFleetOrders(fleet));
        Assert.Equal(remote, fleet[0].Hull);
        Assert.Equal(OrderKind.Jump, fleet[0].Order.Kind);
        Assert.Equal(far, fleet[0].Order.Target);
        Assert.False(Bridge.ConsumePlot(out _));
        Bridge.Consume(out hasOrder, out _);
        Assert.False(hasOrder);
    }

    [Fact]
    public void ASelectionOfBothPlotsTheOwnShipAndOrdersTheRest()
    {
        var far = Ahead(100000);
        CommandView();
        _world.SelectAllOwned();
        var plan = _world.PlanJump(far);
        Assert.Equal(3, plan.Ready);
        Assert.Equal(1, plan.ReadyPiloted);
        Assert.Equal(2, plan.ReadyRemote);
        Assert.True(plan.Mixed);
        Assert.False(plan.PlotsOnly);
        _world.OrderJump(Bridge, far);
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        Assert.Equal(2, Bridge.ConsumeFleetOrders(fleet));
        Assert.True(Bridge.ConsumePlot(out var plot));
        Assert.Equal(OwnId, plot.Hull);
        Bridge.Consume(out var hasOrder, out _);
        Assert.False(hasOrder);
    }

    [Theory]
    [InlineData(3000.0, "TooClose")]
    [InlineData(900000.0, "TooFar")]
    public void ATargetOutOfRangeLeavesTheJumpRowDisabledWithItsReason(double metres, string reason)
    {
        var target = Ahead(metres);
        OpenCourseMenu(target);
        var plan = _world.PlanJump(target);
        Assert.Equal(Enum.Parse<JumpBlock>(reason), plan.Block);
        Assert.Equal(0, plan.Ready);
        Assert.Equal(metres, plan.Reference.Distance, 1.0);
        Assert.Equal(800000.0, plan.MaxDistance);
        Assert.Equal(5000.0, plan.MinDistance);

        // The row takes the click and does nothing: the menu stays open and nothing is sent.
        Frame(() =>
        {
            Move(CourseRow(1));
            Click();
        });
        for (var i = 0; i < 3; i++)
            Frame();
        Assert.Equal(0, _courseJumps);
        Assert.True(_world.CourseMenu.IsOpen);
        Span<FleetOrder> fleet = stackalloc FleetOrder[FleetOrdersMessage.MaxOrders];
        Assert.Equal(0, Bridge.ConsumeFleetOrders(fleet));
        Assert.False(Bridge.ConsumePlot(out _));
        Bridge.Consume(out var hasOrder, out _);
        Assert.False(hasOrder);
        Assert.Null(_world.NavTarget);

        // Move here still works from the same menu: it has no range.
        Frame(() =>
        {
            Move(CourseRow(0));
            Click();
        });
        Frame();
        Assert.Equal(1, _courseMoves);
    }

    [Fact]
    public void ADestinationInTheOwnSectorCanBePlottedAndOrdered()
    {
        var near = Ahead(10000);
        Assert.Equal(_snapshot.Galaxy!.SectorOf(_world.OwnPosition), _snapshot.Galaxy.SectorOf(near));
        OpenCourseMenu(near);
        var plan = _world.PlanJump(near);
        Assert.Equal(JumpBlock.None, plan.Block);
        Assert.Equal(1, plan.Ready);
        Assert.True(plan.PlotsOnly);
        Frame(() =>
        {
            Move(CourseRow(1));
            Click();
        });
        for (var i = 0; i < 3; i++)
            Frame();
        Assert.Equal(1, _courseJumps);
        Assert.True(Bridge.ConsumePlot(out var plot));
        Assert.Equal(near, plot.Target);
        Assert.Equal(near, _world.NavTarget);

        // The other ships are ordered to jump inside the sector too.
        _world.SelectAllOwned();
        var all = _world.PlanJump(near);
        Assert.Equal(3, all.Ready);
        Assert.Equal(2, all.ReadyRemote);
    }

    [Fact]
    public void AnAnsweredNavPointInTheHullsOwnSectorIsNotClearedUntilTheJumpLands()
    {
        var near = Ahead(10000);
        CommandView();
        _world.OrderJump(Bridge, near);
        for (var i = 0; i < 5; i++)
            Frame();
        Assert.Equal(near, _world.NavTarget);

        // Leaving and being in transit keeps it; landing clears it.
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        own.Jump = JumpPhase.Tunnel;
        Frame();
        Assert.Equal(near, _world.NavTarget);
        own.Jump = JumpPhase.Arrive;
        Frame();
        Assert.Equal(near, _world.NavTarget);
        own.Jump = JumpPhase.None;
        Frame();
        Assert.Null(_world.NavTarget);
    }

    [Fact]
    public void WithNothingSelectedBothRowsAreOffAndTheFiguresAreTheShipBeingFlowns()
    {
        var far = Ahead(100000);
        OpenCourseMenu(far);
        _world.ClearSelection();
        var plan = _world.PlanJump(far);
        Assert.Equal(JumpBlock.NoShips, plan.Block);
        Assert.Equal(0, plan.Ships);
        Assert.True(plan.HasReference);
        Assert.InRange(plan.Reference.Risk, 0.027f, 0.028f);
        Frame(() =>
        {
            Move(CourseRow(0));
            Click();
        });
        Frame(() =>
        {
            Move(CourseRow(1));
            Click();
        });
        Frame();
        Assert.Equal(0, _courseMoves + _courseJumps);
        Assert.True(_world.CourseMenu.IsOpen);
    }

    [Fact]
    public void AChartedDestinationHasNoBlindRisk()
    {
        var far = Ahead(100000);
        CommandView();
        var blind = _world.PlanJump(far);
        Assert.True(blind.Reference.Blind);
        Assert.True(blind.Reference.Risk > 0f);
        _snapshot.Exploration.Charts[_snapshot.Exploration.ChartCount++] = new SectorChart(_snapshot.PlayerId, _snapshot.Galaxy!.SectorOf(far), 1);
        Frame();
        var charted = _world.PlanJump(far);
        Assert.False(charted.Reference.Blind);
        Assert.Equal(0f, charted.Reference.Risk);
        Assert.Equal(JumpBlock.None, charted.Block);
    }

    [Fact]
    public void AnAnsweredPlotKeepsTheNavPointAndARefusedOneGivesBackTheServersOwn()
    {
        var far = Ahead(100000);
        CommandView();
        var own = OwnId;
        _world.OrderJump(Bridge, far);
        Assert.Equal(far, _world.NavTarget);

        // Accepted: the server's answer holds the point, and nothing changes.
        _snapshot.Exploration.Navigation = new NavigationView { Hull = own, ResultHull = own, HasPlot = true, Target = far };
        Frame();
        Assert.Equal(far, _world.NavTarget);
        Assert.Equal(JumpRefusal.None, _world.NavRefusal);

        // Refused: the marker returns to what the server holds, and the refusal is news.
        _world.OrderJump(Bridge, Ahead(250000));
        Assert.NotEqual(far, _world.NavTarget);
        _snapshot.Exploration.Navigation = new NavigationView { Hull = own, ResultHull = own, HasPlot = true, Target = far, Refusal = JumpRefusal.TooFar };
        Frame();
        Assert.Equal(far, _world.NavTarget);
        Assert.Equal(JumpRefusal.TooFar, _world.NavRefusal);
        Assert.True(_world.Time - _world.NavRefusalAt < 0.5f);

        // A refusal of a jump start (the hull drifted) is news too, with no plot waiting.
        _snapshot.Exploration.Navigation = new NavigationView { Hull = own, ResultHull = own, HasPlot = true, Target = far, Refusal = JumpRefusal.TooClose };
        Frame();
        Assert.Equal(JumpRefusal.TooClose, _world.NavRefusal);
        Assert.Equal(far, _world.NavTarget);
    }

    [Fact]
    public void TakingControlFromCommandEndsTheFramesCommandMouse()
    {
        CommandView();
        var distance = _world.CommandDistance;
        Frame(() =>
        {
            Key(GlfwKey.T, true);
            Wheel(3);
        });
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.Equal(distance, _world.CommandDistance);
        Assert.True(_router.Captured);
    }

    [Fact]
    public void ShiftAndARightDragOverTheWorldTurnTheCameraButNotTheHull()
    {
        PilotWithShift();
        Frame(() => Key(GlfwKey.W, true));
        Assert.True(Vector3.Distance(Sent().Aim, Nose) < 1e-4f);

        // Without the right button, the shown pointer turns nothing.
        Frame(() => Move(EmptySpace + new float2(150, 0)));
        Assert.True(Vector3.Distance(Sent().Aim, Nose) < 1e-4f);

        // Right press over the world, then drag: free look. The camera turns; under thrust the hull is not
        // told to align with it, and nothing is clicked or targeted.
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(400, 40)));
        var sent = Sent();
        Assert.True(_world.FreeLook);
        Assert.False(_router.Captured);
        Assert.True(sent.Forward > 0);
        Assert.False(sent.Align);
        Assert.True(Vector3.Distance(sent.Aim, Nose) > 0.05f, $"aim {sent.Aim} nose {Nose}");
        Assert.Equal(0u, _world.TargetHull);
        Assert.Equal(0, _buttonClicks);

        // Over the quick buttons mid-drag the drag stays the camera's and presses nothing.
        Frame(() => Move(OverButton));
        Assert.True(_world.FreeLook);

        // Letting go keeps the view where the drag left it, as free look does.
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.False(_world.FreeLook);
        Assert.True(Vector3.Distance(Sent().Aim, Nose) > 0.05f);
        Assert.Equal(0, _buttonClicks);
    }

    // Turns the view off the nose with the yaw keys, with the pointer captured and no thrust.
    private void LookAside()
    {
        Frame();
        Frame(() => Key(GlfwKey.Right, true));
        for (var i = 0; i < 10; i++)
            Frame();
        Frame(() => Key(GlfwKey.Right, false));
        var sent = Sent();
        Assert.False(sent.Align);
        Assert.True(Vector3.Dot(Nose, sent.Aim) < 0.99f);
    }

    [Fact]
    public void TheLeftButtonAlignsTheHullWithoutThrustAndAClickKeepsAligningUntilTheNoseIsOnTheView()
    {
        LookAside();
        Assert.True(_router.Captured);

        // Held: align is on, nothing is thrusting.
        Frame(() => Button(GlfwMouseButton.Left, true));
        var sent = Sent();
        Assert.True(sent.Align);
        Assert.Equal(0f, sent.Forward);
        Assert.True(Vector3.Dot(sent.Aim, Nose) < 0.99f);

        // Let go: the click carries on until the nose is within the stop angle of the view, then it stops.
        Frame(() => Button(GlfwMouseButton.Left, false));
        var stop = PilotTuning.Load().AlignStopCosine;
        var carried = 0;
        for (var i = 0; i < 2000; i++)
        {
            sent = Sent();
            if (!sent.Align)
                break;
            Assert.True(Vector3.Dot(Nose, sent.Aim) < stop, "a click that has reached the view must have stopped");
            carried++;
            Tick();
            Frame();
        }

        Assert.True(carried > 0);
        Assert.False(sent.Align);
        Assert.True(Vector3.Dot(Nose, sent.Aim) >= stop);
    }

    [Fact]
    public void ShiftFreeLookAndThrustKeepTheLeftButtonFromAligningAndAnyOfThemEndsAClick()
    {
        // Free look: the right button wins over a held left.
        LookAside();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(_world.FreeLook);
        Assert.False(Sent().Align);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.False(Sent().Align);

        // Shift shows the pointer: the same click is the windows', not a turn.
        LookAside();
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.False(Sent().Align);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame();
        Assert.False(Sent().Align);

        // A click, then thrust: thrust aligns by itself, and when it stops the click is gone.
        LookAside();
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.True(Sent().Align);
        Frame(() => Key(GlfwKey.W, true));
        Frame(() => Key(GlfwKey.W, false));
        Frame();
        Assert.False(Sent().Align);
    }

    // Gives the flown pod a mining laser in action group 1 on the front face of its hyperdrive, through a real edit.
    private void FitALaser()
    {
        OpenEditorInSelectTool();
        var editor = _world.Editor;
        var content = _snapshot.Content;
        var pod = content.Designs[_snapshot.Hulls[_snapshot.OwnHull].Design];
        var hyperdrive = -1;
        for (var i = 0; i < pod.Boxes.Length && hyperdrive < 0; i++)
            if (pod.Boxes[i].Type.Id == "hyperdrive") hyperdrive = i;
        var mounts = pod.Mounts.ToArray().Append(new DesignMount(hyperdrive, BlockFacing.Front, 2, 2, content.Blocks.Get("miningLaser"), 1)).ToArray();
        var design = new BoxDesign(pod.Name, pod.BlockSize, pod.Boxes.ToArray(), content.Blocks.Limits, "laser test", pod.Class, pod.Color, mounts);
        Assert.Equal(DraftEdit.Done, editor.ReplaceDraft(design));
        for (var i = 0; i < 600 && !(editor.Check == DraftCheck.Ready && editor.CheckedVersion == editor.Draft!.Version); i++)
        {
            FinishJobs();
            EditorFrame();
        }

        Assert.True(editor.CanApply);
        Tick((int)(content.Editor.CommitSeconds + 1) * TickLoop.SimulationHz);
        Assert.True(editor.Apply(Bridge));
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        for (var i = 0; i < 10; i++)
        {
            Tick();
            Frame();
        }
    }

    [Fact]
    public void TheNumberKeysToggleActionGroupsAndWhileOneIsOnTheLeftButtonFiresInsteadOfAligning()
    {
        FitALaser();
        Assert.Equal(ActionGroups.Bit(1), _world.ActionGroupsPresent);
        Assert.Equal(0, _world.ActionGroupsOn);

        // A key whose group has no part does nothing.
        Frame(() => Key(GlfwKey.Number2, true));
        Frame(() => Key(GlfwKey.Number2, false));
        Assert.Equal(0, _world.ActionGroupsOn);

        // All off: the left button aligns, as it always has, and nothing fires.
        LookAside();
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(Sent().Align);
        Assert.False(_world.LasersFiring);
        Frame(() => Button(GlfwMouseButton.Left, false));
        // A click carries the turn on until the nose is on the view.
        for (var i = 0; i < 2000 && Sent().Align; i++)
        {
            Tick();
            Frame();
        }

        Bridge.ConsumeLaserAim(out _);

        // Group 1 on: the same button fires along the view and does not align.
        LookAside();
        Frame(() => Key(GlfwKey.Number1, true));
        Frame(() => Key(GlfwKey.Number1, false));
        Assert.Equal(ActionGroups.Bit(1), _world.ActionGroupsOn);
        Frame(() => Button(GlfwMouseButton.Left, true));
        var sent = Sent();
        Assert.False(sent.Align);
        Assert.True(_world.LasersFiring);
        Assert.True(Bridge.ConsumeLaserAim(out var aim));
        Assert.Equal(ActionGroups.Bit(1), aim.Groups);
        Assert.Equal(_snapshot.Hulls[_snapshot.OwnHull].Id, aim.Hull);
        Assert.True(Vector3.Dot(aim.Direction, sent.Aim) > 0.9999f, $"aim {aim.Direction} view {sent.Aim}");

        // Shift shows the pointer: the click is the windows', so nothing fires and the server is told so.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Assert.False(_world.LasersFiring);
        Assert.True(Bridge.ConsumeLaserAim(out aim));
        Assert.Equal(0, aim.Groups);
        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Frame();
        Assert.False(_world.LasersFiring);

        // The key again: all off, and the button aligns once more.
        Frame(() => Key(GlfwKey.Number1, true));
        Frame(() => Key(GlfwKey.Number1, false));
        Assert.Equal(0, _world.ActionGroupsOn);
        LookAside();
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(Sent().Align);
        Assert.False(_world.LasersFiring);
        Frame(() => Button(GlfwMouseButton.Left, false));
    }

    [Fact]
    public void TheAlignLockKeepsTheHullOnTheViewUntilFreeLookShiftOrTheKeyTurnsItOff()
    {
        LookAside();
        Assert.False(_world.AlignLockOn);

        // On: align with no button and no thrust, frame after frame, until the nose is on the view.
        Frame(() => Key(GlfwKey.V, true));
        Frame(() => Key(GlfwKey.V, false));
        Assert.True(_world.AlignLockOn);
        var sent = Sent();
        Assert.True(sent.Align);
        Assert.Equal(0f, sent.Forward);
        Assert.True(Vector3.Dot(sent.Aim, Nose) < 0.99f);

        // Free look pauses it and returns it when released.
        Frame(() => Button(GlfwMouseButton.Right, true));
        Assert.True(_world.FreeLook);
        Assert.False(Sent().Align);
        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame();
        Assert.True(_world.AlignLockOn);

        // Looking aside again, still locked: it follows the new view without any click.
        Frame(() => Key(GlfwKey.Right, true));
        for (var i = 0; i < 10; i++)
            Frame();
        Frame(() => Key(GlfwKey.Right, false));
        Assert.True(Sent().Align);

        // Shift shows the pointer and pauses it; the toggle keeps its state.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame();
        Assert.False(Sent().Align);
        Assert.True(_world.AlignLockOn);
        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame();
        Assert.True(Sent().Align);

        // Off: nothing turns the hull any more.
        Frame(() => Key(GlfwKey.V, true));
        Frame(() => Key(GlfwKey.V, false));
        Assert.False(_world.AlignLockOn);
        Assert.False(Sent().Align);
    }

    [Fact]
    public void TheAlignLockKeepsItsStateInTheCommandViewButActsOnlyInThePilotView()
    {
        LookAside();
        Frame(() => Key(GlfwKey.V, true));
        Frame(() => Key(GlfwKey.V, false));
        Assert.True(_world.AlignLockOn);
        CommandView();
        Assert.True(_world.AlignLockOn);
        Assert.False(Sent().Align);
    }

    [Fact]
    public void TheComputerKeyAsksForTheSwitchAndWithTheComputerOffOnlyTheHeldButtonTurnsTheHull()
    {
        LookAside();

        // The key asks once a press; the simulation decides whether the flown hull has a computer to switch off.
        Frame(() => Key(GlfwKey.GraveAccent, true));
        Assert.True(Sent().ToggleComputer);
        Frame();
        Assert.False(Sent().ToggleComputer);
        Frame(() => Key(GlfwKey.GraveAccent, false));
        Assert.False(Sent().ToggleComputer);

        // The computer on: thrust swings the hull onto the view.
        Frame(() => Key(GlfwKey.W, true));
        var sent = Sent();
        Assert.True(sent.Align);
        Assert.True(sent.Forward > 0f);

        // Off, as the session says of a ship of parts: thrust fires its jets and turns nothing.
        _snapshot.ComputerOff = true;
        Frame();
        sent = Sent();
        Assert.False(sent.Align);
        Assert.True(sent.Forward > 0f);

        // The held button turns the hull, beside the thrust that no longer does.
        Frame(() => Button(GlfwMouseButton.Left, true));
        sent = Sent();
        Assert.True(sent.Align);
        Assert.True(sent.Forward > 0f);
        Assert.True(Vector3.Dot(sent.Aim, Nose) < 0.99f);

        // Let go, the turn jets stop at once: nothing would end a click's turn on the view, so none carries on.
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.False(Sent().Align);
        Frame(() => Key(GlfwKey.W, false));
        Frame(() => Button(GlfwMouseButton.Left, true));
        Assert.True(Sent().Align);
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.False(Sent().Align);
        Frame();
        Assert.False(Sent().Align);

        // The lock is a held button: it turns the hull with the computer off too.
        Frame(() => Key(GlfwKey.V, true));
        Frame(() => Key(GlfwKey.V, false));
        Assert.True(_world.AlignLockOn);
        Assert.True(Sent().Align);

        // On again: a click finishes its turn as it always did.
        Frame(() => Key(GlfwKey.V, true));
        Frame(() => Key(GlfwKey.V, false));
        _snapshot.ComputerOff = false;
        Frame(() => Button(GlfwMouseButton.Left, true));
        Frame(() => Button(GlfwMouseButton.Left, false));
        Assert.True(Sent().Align);
    }

    [Fact]
    public void ARightDragBegunOnTheInterfaceNeverTurnsTheCamera()
    {
        PilotWithShift();
        Frame(() => Move(OverButton));
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace));
        Frame(() => Move(EmptySpace + new float2(300, 0)));
        Assert.False(_world.FreeLook);
        Assert.True(Vector3.Distance(Sent().Aim, Nose) < 1e-4f);
        Frame(() => Button(GlfwMouseButton.Right, false));
        Assert.Equal(0, _buttonClicks);
    }

    [Fact]
    public void ANewRightPressOnTheInterfaceCannotInheritACameraDrag()
    {
        PilotWithShift();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(200, 0)));
        Assert.True(_world.FreeLook);
        Frame(() => Move(OverButton));
        var held = Sent().Aim;

        // Both edges arrive in one poll: the new UI press must not continue the old world drag.
        Frame(() =>
        {
            Button(GlfwMouseButton.Right, false);
            Button(GlfwMouseButton.Right, true);
        });
        Frame(() => Move(EmptySpace));
        Frame(() => Move(EmptySpace + new float2(300, 0)));
        Assert.False(_world.FreeLook);
        Assert.True(Vector3.Distance(Sent().Aim, held) < 1e-4f);
        Assert.Equal(0, _buttonClicks);

        Frame(() => Button(GlfwMouseButton.Right, false));
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(400, 0)));
        Assert.True(_world.FreeLook);
    }

    [Fact]
    public void ReleaseMoveOntoUiAndPressInOnePollNeverStartsAnotherCameraDrag()
    {
        PilotWithShift();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(100, 0)));
        Assert.True(_world.FreeLook);
        var held = Sent().Aim;
        Frame(() =>
        {
            Button(GlfwMouseButton.Right, false);
            Move(OverButton);
            Button(GlfwMouseButton.Right, true);
        });
        Assert.False(_world.FreeLook);
        Assert.True(Vector3.Distance(Sent().Aim, held) < 1e-4f);
        Frame(() => Move(OverButton + new float2(20, 0)));
        Frame(() => Move(EmptySpace));
        Assert.False(_world.FreeLook);
    }

    [Fact]
    public void AUiPressFollowedByMotionInTheSamePollKeepsItsStartingPosition()
    {
        PilotWithShift();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(100, 0)));
        var held = Sent().Aim;
        Frame(() =>
        {
            Button(GlfwMouseButton.Right, false);
            Move(OverButton);
            Button(GlfwMouseButton.Right, true);
            Move(EmptySpace + new float2(200, 0));
        });
        Assert.False(_world.FreeLook);
        Assert.True(Vector3.Distance(Sent().Aim, held) < 1e-4f);
        Frame(() => Move(EmptySpace + new float2(300, 0)));
        Assert.False(_world.FreeLook);
    }

    [Fact]
    public void ANewRightPressOverSpaceCanStartAnotherCameraDragInTheSamePoll()
    {
        PilotWithShift();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(100, 0)));
        Assert.True(_world.FreeLook);
        Frame(() =>
        {
            Button(GlfwMouseButton.Right, false);
            Button(GlfwMouseButton.Right, true);
        });
        Frame(() => Move(EmptySpace + new float2(200, 0)));
        Assert.True(_world.FreeLook);
        Assert.True(Vector3.Distance(Sent().Aim, Nose) > 0.05f);
    }

    [Fact]
    public void LettingGoOfShiftEndsTheCameraDragAndTheHeldButtonStaysMasked()
    {
        PilotWithShift();
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(200, 0)));
        Assert.True(_world.FreeLook);

        // Shift up with the button held: captured again, the drag ends and the held button is not free look.
        Frame(() => Key(GlfwKey.LeftShift, false));
        Assert.True(_router.Captured);
        Frame();
        Assert.False(_world.FreeLook);

        // Shift again with the same press still held: the drag does not come back.
        Frame(() => Key(GlfwKey.LeftShift, true));
        Frame(() => Move(EmptySpace + new float2(300, 0)));
        Assert.False(_world.FreeLook);
        Frame(() => Button(GlfwMouseButton.Right, false));

        // A fresh press is a drag again.
        Frame(() => Button(GlfwMouseButton.Right, true));
        Frame(() => Move(EmptySpace + new float2(100, 0)));
        Assert.True(_world.FreeLook);
        Frame(() => Button(GlfwMouseButton.Right, false));
    }

    [Theory]
    [InlineData(0x0000_0001_0000_0007UL, 0x0000_0002_0000_0007UL)]
    [InlineData(0x0000_0001_0000_0007UL, 0x0000_0001_0000_0008UL)]
    public void APressOnAnInvitationCannotAcceptItsReplacement(ulong shown, ulong replacement)
    {
        // Press Accept on one invitation; it is replaced before the release, the new card in the same place.
        var accepted = 0;
        void Card(ulong identity)
        {
            ImGui.GetIO().DisplaySize = Screen;
            ImGui.GetIO().DeltaTime = 1f / 60f;
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new float2(100, 100));
            ImGui.SetNextWindowSize(new float2(300, 100));
            ImGui.Begin("##social"u8, ImGuiWindowFlags.NoDecoration);
            Kit.PushId(identity);
            ImGui.SetCursorScreenPos(new float2(120, 140));
            if (ImGui.InvisibleButton("Accept"u8, new float2(120, 40)))
                accepted++;
            Kit.PopId();
            ImGui.End();
            ImGui.Render();
        }

        var io = ImGui.GetIO();
        Card(shown);
        io.AddMousePosEvent(150, 160);
        Card(shown);
        io.AddMouseButtonEvent(0, true);
        Card(shown);
        io.AddMouseButtonEvent(0, false);
        Card(replacement);
        Card(replacement);
        Assert.Equal(0, accepted);

        // The same card is accepted by the same press and release.
        io.AddMouseButtonEvent(0, true);
        Card(replacement);
        io.AddMouseButtonEvent(0, false);
        Card(replacement);
        Assert.Equal(1, accepted);
    }

    // The pilot console at this test's screen, unscaled, and the middle of each of its rows.
    private static readonly FlightConsoleLayout Bars = FlightConsole.Layout(Screen, 1f);

    private static float2 MiddleOf(ConsoleBar bar)
    {
        var rect = FlightConsole.BarRect(Bars, bar);
        return new float2((rect.Left + rect.Right) * 0.5f, (rect.Top + rect.Bottom) * 0.5f);
    }

    /// <summary>The row the console lights this frame, from what ScreenHost passes it: pilot view, nothing open, the release key's pointer.</summary>
    private ConsoleBar ConsoleHovered => FlightConsole.Hovered(Bars, ImGui.GetIO().MousePos,
        !_surfaceOpen && _world.Mode == ViewMode.Pilot && _router.ReleaseHeld && !_router.Captured, _router.PointerOverInterface);

    [Fact]
    public void AConsoleRowIsPointedAtOnlyWithTheReleaseKeyAndLeavesWAndTheWorldAlone()
    {
        // Flying: the hidden pointer is over the shield bar, but the interface never sees it.
        Frame(() =>
        {
            Key(GlfwKey.W, true);
            Move(MiddleOf(ConsoleBar.Shield));
        });
        Frame();
        Assert.True(_router.Captured);
        Assert.Equal(ConsoleBar.None, ConsoleHovered);

        // Shift shows the pointer; each row is found where it is drawn, the gap between rows is none of them.
        PilotWithShift();
        Assert.Equal(ConsoleBar.None, ConsoleHovered);
        for (var bar = ConsoleBar.Shield; bar <= ConsoleBar.Heat; bar++)
        {
            Frame(() => Move(MiddleOf(bar)));
            Assert.Equal(bar, ConsoleHovered);
            Assert.False(ImGui.GetIO().WantCaptureMouse);
            Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        }

        Frame(() => Move(new float2(MiddleOf(ConsoleBar.Hull).X, Bars.Top + Bars.Row + Bars.RowGap * 0.5f)));
        Assert.Equal(ConsoleBar.None, ConsoleHovered);

        // Pointing and clicking at a row takes nothing: W still reaches the hull, no interface button is pressed.
        Frame(() => Move(MiddleOf(ConsoleBar.Shield)));
        Frame(() => Click());
        Assert.Equal(ConsoleBar.Shield, ConsoleHovered);
        Bridge.Consume(out _, out _);
        Frame();
        Assert.True(Sent().Forward > 0);
        Assert.Equal(0, _buttonClicks);

        // Letting go of Shift captures the pointer again, and the interface forgets where it was.
        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame();
        Assert.True(_router.Captured);
        Assert.False(FlightConsole.BarRect(Bars, ConsoleBar.Shield).Contains(ImGui.GetIO().MousePos));
        Assert.Equal(ConsoleBar.None, ConsoleHovered);

        // An open surface (chat, a menu) shows the pointer for itself: the interface sees it over the bar, and the
        // console still does not take it.
        _surfaceOpen = true;
        Frame();
        Frame(() => Move(MiddleOf(ConsoleBar.Shield)));
        Assert.False(_router.Captured);
        Assert.True(FlightConsole.BarRect(Bars, ConsoleBar.Shield).Contains(ImGui.GetIO().MousePos));
        Assert.Equal(ConsoleBar.None, ConsoleHovered);
    }

    /// <summary>
    /// The fuel row's click as ScreenHost reads it after the world: the console's own pointer rule, the fuel under
    /// the pointer, and Dear ImGui's click of this frame.
    /// </summary>
    private FuelKind PointFuel(FuelCallout callout)
    {
        var own = _snapshot.Hulls[_snapshot.OwnHull];
        callout.Follow(own.Id, own.Fuel);
        return callout.Point(Bars, own.Fuel, ImGui.GetIO().MousePos,
            !_surfaceOpen && _world.Mode == ViewMode.Pilot && _router.ReleaseHeld && !_router.Captured, _router.PointerOverInterface,
            ImGui.IsMouseClicked(ImGuiMouseButton.Left));
    }

    [Fact]
    public void AClickOnAFuelOpensItsCalloutReachesNoWorldButtonAndEscapeClosesIt()
    {
        var own = _snapshot.Hulls[_snapshot.OwnHull];
        Assert.True(ConsoleFuel.Count(own.Fuel) > 0, "the spawned hull carries fuel");
        var cell = ConsoleFuel.CellRect(Bars, own.Fuel, 0);
        var middle = new float2((cell.Left + cell.Right) * 0.5f, (cell.Top + cell.Bottom) * 0.5f);
        var first = ConsoleFuel.CellAt(Bars, own.Fuel, middle);
        Assert.NotEqual(FuelKind.None, first);
        var callout = new FuelCallout();
        var pointed = FuelKind.None;
        _drawOver = () => pointed = PointFuel(callout);

        // Flying with the pointer captured, a click over the fuel row is the hull's and opens nothing.
        Frame(() => Move(middle));
        Frame(() => Click());
        Assert.True(_router.Captured);
        Assert.False(callout.IsOpen);

        // With Shift the cell is pointed at, and a click opens its fuel; no interface button and no world press.
        PilotWithShift();
        Frame(() => Move(middle));
        Assert.Equal(first, pointed);
        var selected = _world.Selection.Length;
        Frame(() => Click());
        Assert.Equal(first, callout.Open);
        Assert.Equal(0, _buttonClicks);
        Assert.Equal(selected, _world.Selection.Length);

        // Letting go of Shift keeps it open; the pointer is the hull's again.
        Frame(() => Key(GlfwKey.LeftShift, false));
        Frame();
        Assert.True(_router.Captured);
        Assert.Equal(first, callout.Open);

        // Escape takes the callout before the menu, in the pilot view, and the view stays.
        var steps = new List<ScreenHost.BackStep>();
        bool Shortcut()
        {
            if (!_actions.Pressed(_devices, InputAction.Pause, true))
                return false;
            var step = ScreenHost.NextBackStep(false, false, false, callout.IsOpen, false, false, _world.Mode);
            steps.Add(step);
            if (step == ScreenHost.BackStep.FuelCallout)
                callout.Close();
            return true;
        }

        Frame(() => Key(GlfwKey.Escape, true), Shortcut);
        Frame(() => Key(GlfwKey.Escape, false));
        Assert.Equal([ScreenHost.BackStep.FuelCallout], steps);
        Assert.False(callout.IsOpen);
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.Equal(ScreenHost.BackStep.OpenMenu, ScreenHost.NextBackStep(false, false, false, callout.IsOpen, false, false, _world.Mode));

        // Opened again, the same fuel's click closes it; in the command view Escape still takes it first.
        // Dear ImGui reads a press and its release in two frames, so each click gets a frame to finish.
        PilotWithShift();
        Frame(() => Move(middle));
        Frame(() => Click());
        Frame();
        Assert.Equal(first, callout.Open);
        Frame(() => Click());
        Frame();
        Assert.False(callout.IsOpen);
        Frame(() => Click());
        Frame();
        Assert.Equal(first, callout.Open);
        Assert.Equal(ScreenHost.BackStep.FuelCallout, ScreenHost.NextBackStep(false, false, false, callout.IsOpen, false, false, ViewMode.Command));

        // A gap between cells, or the bars above, opens nothing and closes nothing.
        Frame(() => Move(MiddleOf(ConsoleBar.Shield)));
        Frame(() => Click());
        Frame();
        Assert.Equal(first, callout.Open);
        _drawOver = null;
    }

    [Fact]
    public void APinnedWindowOverTheConsoleKeepsItsRowsFromThePointer()
    {
        _floating = new FloatingWindow { Open = true, Pinned = true, Placed = true, Min = new float2(Bars.LeftX, Screen.Y - FloatingSize.Y - 4f) };
        PilotWithShift();
        Frame();
        Assert.True(_floatingDrawn.Contains(MiddleOf(ConsoleBar.Shield)), $"window {_floatingDrawn}");

        Frame(() => Move(MiddleOf(ConsoleBar.Shield)));
        Frame();
        Assert.True(_router.PointerOverInterface);
        Assert.Equal(ConsoleBar.None, ConsoleHovered);

        // The other group is in the clear.
        Frame(() => Move(MiddleOf(ConsoleBar.Energy)));
        Assert.False(_floatingDrawn.Contains(MiddleOf(ConsoleBar.Energy)));
        Assert.Equal(ConsoleBar.Energy, ConsoleHovered);
    }

    /// <summary>Collects a console row's details as text, as the tooltip would show them.</summary>
    private struct TipRecorder(List<string> lines) : IConsoleTipSink
    {
        public void Title(ReadOnlySpan<byte> title, ReadOnlySpan<byte> state, uint stateColor) =>
            lines.Add($"{Encoding.UTF8.GetString(title)}: {Encoding.UTF8.GetString(state)}");

        public void Line(ReadOnlySpan<byte> label, ReadOnlySpan<byte> value, uint valueColor) =>
            lines.Add($"{Encoding.UTF8.GetString(label)}: {Encoding.UTF8.GetString(value)}");

        public void Note(ReadOnlySpan<byte> text, uint color) => lines.Add(Encoding.UTF8.GetString(text));
    }

    private static List<string> Tip(ConsoleBar bar, in HullView own, in FlightParams flight)
    {
        UiText.ResetArena();
        var lines = new List<string>();
        var recorder = new TipRecorder(lines);
        ConsoleTip.Write(ref recorder, bar, own, flight);
        return lines;
    }

    [Fact]
    public void ARowsDetailsAreTheHullsOwnLiveFigures()
    {
        // A restart rule other than the shipped one: the threshold follows it.
        var flight = _snapshot.Flight;
        flight.ShieldCapacity = 3000f;
        flight.ShieldRestartFraction = 0.4f;
        flight.ShieldRecharge = 45f;
        flight.ShieldDelay = 2.5f;
        flight.ShieldRestartPower = 18f;
        var own = _snapshot.Hulls[_snapshot.OwnHull];
        own.Energy = flight.EnergyStorage;
        own.Shield = 600f;
        own.ShieldOffline = true;

        var offline = Tip(ConsoleBar.Shield, own, flight);
        Assert.Equal("SHIELD: OFFLINE", offline[0]);
        Assert.Contains("STORED: 600 / 3000", offline);
        Assert.Contains("RESTARTS AT: 1200 (40 %)", offline);
        Assert.Contains("PROGRESS: 50 %", offline);
        Assert.Contains("RECHARGE: 45 /S", offline);
        Assert.Contains("DELAY: 2.5 S AFTER DAMAGE", offline);
        Assert.Contains("RESTART DRAW: 18 MW", offline);
        Assert.Contains("NO PROTECTION UNTIL IT RESTARTS", offline);
        Assert.Equal(0.4f, FlightConsole.RestartMark(flight));

        // Online: the same rule is told as what a break would mean, and nothing says the hull is unprotected.
        own.ShieldOffline = false;
        own.Shield = 2400f;
        var online = Tip(ConsoleBar.Shield, own, flight);
        Assert.Equal("SHIELD: ONLINE", online[0]);
        Assert.Contains("CHARGE: 2400 / 3000", online);
        Assert.Contains("IF BROKEN: RESTARTS AT 40 %", online);
        Assert.DoesNotContain("NO PROTECTION UNTIL IT RESTARTS", online);

        // A flat battery stops the charge, and the details say so.
        own.Energy = 0f;
        Assert.Contains("BATTERY EMPTY: CHARGING ON SPARE POWER ONLY", Tip(ConsoleBar.Shield, own, flight));

        // No emitter: no threshold and no stored charge to speak of.
        flight.ShieldCapacity = 0f;
        own.ShieldOffline = true;
        var none = Tip(ConsoleBar.Shield, own, flight);
        Assert.Equal("SHIELD: NONE", none[0]);
        Assert.DoesNotContain(none, line => line.StartsWith("RESTARTS AT", StringComparison.Ordinal) || line.StartsWith("STORED", StringComparison.Ordinal));
        Assert.Equal(0f, FlightConsole.RestartMark(flight));

        // The battery's own rate is read again each time it is asked for.
        own.Energy = flight.EnergyStorage * 0.5f;
        own.EnergyRate = -12.5f;
        Assert.Contains("BATTERY: -12.5 MW", Tip(ConsoleBar.Energy, own, flight));
        own.EnergyRate = 3f;
        Assert.Contains("BATTERY: +3.0 MW", Tip(ConsoleBar.Energy, own, flight));

        // The power flow lists each draw and sums to the net figure: a shield recharging, thrust, and the base draw.
        flight.ShieldCapacity = 3000f;
        own.ShieldOffline = false;
        own.Power = new PowerFlow { Generated = 6f, Idle = 0.7f, Thrust = 4.1f, Shield = 3f };
        flight.PowerGenerated = 6f;
        var flow = Tip(ConsoleBar.Energy, own, flight);
        Assert.Contains("GENERATION: 6 MW", flow);
        Assert.Contains("IDLE DRAW: 0.7 MW", flow);
        Assert.Contains("THRUST DRAW: 4.1 MW", flow);
        Assert.Contains("SHIELD RECHARGE: 3 MW", flow);
        Assert.Contains("NET FLOW: -1.8 MW", flow);
        flight.FtlPower = 0f;
        Assert.DoesNotContain(Tip(ConsoleBar.Energy, own, flight), line => line.StartsWith("JUMP DRIVE", StringComparison.Ordinal));
        own.Power = new PowerFlow { Generated = 6f, Idle = 0.7f, Thrust = 4.1f, Shield = 3f, Ftl = 2f };
        Assert.Contains("JUMP DRIVE: 2 MW", Tip(ConsoleBar.Energy, own, flight));
        own.Power = new PowerFlow { Generated = 6f, Idle = 0.7f, Thrust = 4.1f, Shield = 3f };
        own.ShieldOffline = true;
        Assert.Contains("SHIELD RESTART: 3 MW", Tip(ConsoleBar.Energy, own, flight));
        own.ShieldOffline = false;

        // A scan's draw has its own row while it runs, from the power flow, and none while no scan takes power.
        own.Power = new PowerFlow { Generated = 6f, Idle = 1f, Modules = 9f };
        var scanning = Tip(ConsoleBar.Energy, own, flight);
        Assert.Contains("MODULES: 9 MW", scanning);
        Assert.Contains("NET FLOW: -4.0 MW", scanning);
        own.Power = new PowerFlow { Generated = 6f, Idle = 1f };
        Assert.DoesNotContain(Tip(ConsoleBar.Energy, own, flight), line => line.StartsWith("MODULES", StringComparison.Ordinal));

        // A full battery turns the surplus away, and the flow still says what the shield takes.
        own.Energy = flight.EnergyStorage;
        own.EnergyRate = 0f;
        own.Power = new PowerFlow { Generated = 6f, Idle = 0.7f, Shield = 3f };
        var full = Tip(ConsoleBar.Energy, own, flight);
        Assert.Contains("BATTERY: FULL", full);
        Assert.Contains("SHIELD RECHARGE: 3 MW", full);
        Assert.Contains("NET FLOW: +2.3 MW", full);
        Assert.Contains("BATTERY FULL: SPARE POWER IS NOT STORED", full);

        // Hull points, and the heat at which an overheated drive unlocks.
        own.Hull = flight.HullPoints * 0.25f;
        Assert.Contains($"POINTS: {flight.HullPoints * 0.25f:0} / {flight.HullPoints:0}", Tip(ConsoleBar.Hull, own, flight));
        own.Heat = 1f;
        own.BoostLocked = true;
        var heat = Tip(ConsoleBar.Heat, own, flight);
        Assert.Equal("BOOST HEAT: OVERHEATED", heat[0]);
        Assert.Contains($"UNLOCKS AT: {FlightModel.BoostUnlockHeat * 100f:0} %", heat);
    }

    [Theory]
    [InlineData(1280f, 720f, 1f)]
    [InlineData(1655f, 688f, 1f)]
    [InlineData(1920f, 1080f, 1f)]
    [InlineData(1280f, 720f, 2f)]
    [InlineData(1655f, 688f, 2f)]
    [InlineData(1920f, 1080f, 2f)]
    public void EveryRowsDetailsAndTheOfflineShieldFitTheScreenWithTheShippedFonts(float width, float height, float scale)
    {
        var shipped = ShippedFonts();
        var (mono, sans) = (shipped.Mono, shipped.SansMedium);
        ImGui.GetStyle().FontScaleMain = scale;
        _ui.NewFrame();
        try
        {
            UiText.ResetArena();
            var display = new float2(width, height);
            var layout = FlightConsole.Layout(display, scale);
            var side = MathF.Round(FlightConsole.Side * scale);

            // The largest figures the console prints in full, every state with its longest words.
            var flight = _snapshot.Flight;
            flight.ShieldCapacity = 99_999f;
            flight.HullPoints = 99_999f;
            flight.EnergyStorage = 99_999f;
            flight.PowerGenerated = 9_999f;
            flight.ShieldRestartPower = 999.9f;
            flight.ShieldPower = 999.9f;
            flight.ShieldDelay = 99.9f;
            flight.ShieldRecharge = 9_999f;
            flight.BoostEnergyFloor = 99_999f;
            var own = _snapshot.Hulls[_snapshot.OwnHull];
            own.Shield = 99_999f;
            own.Hull = 99_999f;
            own.EnergyRate = -9_999f;
            own.Power = new PowerFlow { Generated = 9_999f, Idle = 999.9f, Thrust = 9_999f, Shield = 999.9f, Ftl = 9_999f };
            foreach (var state in new[] { 0, 1, 2 })
            {
                own.ShieldOffline = state == 1;
                own.BoostLocked = state == 1;
                own.Energy = state == 2 ? 0f : 99_999f;
                for (var bar = ConsoleBar.Shield; bar <= ConsoleBar.Heat; bar++)
                {
                    var size = ConsoleTip.Measure(mono, sans, scale, bar, own, flight);
                    var rect = FlightConsole.TipRect(layout, bar, size, display, scale);
                    Assert.Equal(size.X, rect.Width);
                    Assert.True(rect.Left >= side && rect.Right <= width - side, $"{bar} {state}: {rect}");
                    Assert.True(rect.Top >= 0f && rect.Bottom <= layout.Top, $"{bar} {state}: {rect}, console {layout.Top}");
                }
            }

            // Each fuel's details, the longest figures and a lost tank, go above its own cell inside the margins.
            own.Fuel = new FuelFlow
            {
                Amount = new FuelTanks { Nitrogen = 9_999f, Hydrazine = 9_999f, Bipropellant = 9_999f },
                Capacity = new FuelTanks { Nitrogen = 9_999f, Hydrazine = 9_999f, Bipropellant = 9_999f },
                Burn = new FuelTanks { Nitrogen = 99f, Hydrazine = 0.0009f, Bipropellant = 9f },
            };
            for (var i = 0; i < ConsoleFuel.Kinds; i++)
            {
                var kind = ConsoleFuel.KindAt(i);
                var pick = new FuelPick(kind, 255, 254, true);
                var size = ConsoleTip.Measure(mono, sans, scale, ConsoleBar.Fuel, own, flight, pick);
                var rect = FlightConsole.TipRect(layout, ConsoleFuel.CellRect(layout, own.Fuel, i), true, size, display, scale);
                Assert.Equal(size.X, rect.Width);
                Assert.True(rect.Left >= side && rect.Right <= width - side, $"{kind}: {rect}");
                Assert.True(rect.Top >= 0f && rect.Bottom <= layout.Top, $"{kind}: {rect}, console {layout.Top}");
            }

            // Measuring a row's details every frame allocates nothing.
            own.ShieldOffline = true;
            ConsoleTip.Measure(mono, sans, scale, ConsoleBar.Shield, own, flight);
            var allocation = new AllocationProbe();
            for (var bar = ConsoleBar.Shield; bar <= ConsoleBar.Heat; bar++)
                while (allocation.Measuring()) ConsoleTip.Measure(mono, sans, scale, bar, own, flight);
            Assert.Equal(0, allocation.Bytes);

            // An offline shield's words fit its reading column; a compact row has OFFLINE beside its label.
            float Px(float design) => MathF.Round(design * scale);
            if (!layout.Compact)
            {
                Assert.InRange(Kit.Measure(mono, Theme.FontCaption, "RESTART 100 %"u8).X, 1f, Px(FlightConsole.ReadingColumn));
                Assert.InRange(Kit.Measure(sans, Theme.FontSmall, "OFFLINE"u8).X, 1f, Px(FlightConsole.ReadingColumn));
            }
            else
            {
                var room = layout.GroupWidth - Px(FlightConsole.Slant + 2 * FlightConsole.Pad + FlightConsole.ColumnGap) - Kit.Measure(sans, Theme.FontSmall, "SHIELD"u8).X;
                Assert.InRange(Kit.Measure(sans, Theme.FontSmall, "OFFLINE"u8).X, 1f, room);
            }
        }
        finally
        {
            ImGui.Render();
        }
    }

    /// <summary>Ticks the server and this client as their loops would, then takes the client's newest snapshot.</summary>
    private void Tick(int count = 1, bool sleep = false)
    {
        for (var i = 0; i < count; i++)
        {
            ((ITickHandler)_server).Tick(_tick);
            ((ITickHandler)_client).Tick(_tick++);
            if (sleep)
                Thread.Sleep(1);
        }

        _snapshot = _client.AcquireSnapshot();
    }

    /// <summary>
    /// One frame with the ship editor's keys read in the shortcut phase, as <c>ScreenHost.HandleEditorShortcut</c>
    /// reads them, and the job system pumped first, as <c>App.Run</c> pumps it.
    /// </summary>
    private void EditorFrame(Action? poll = null)
    {
        _jobs.Pump();
        Frame(poll, () => _world.Editor.HandleKeys(_actions, _devices, _snapshot.Hulls[_snapshot.OwnHull], Bridge, ImGui.GetIO().WantTextInput, _router.PointerOverInterface));
    }

    /// <summary>
    /// Draws frames until the editor's worker has checked the draft as it stands. A check that is running
    /// finishes before the next frame is drawn, so the frames that pass are the ones the editor waits before it
    /// checks an edit, and not however long its worker was kept from a processor. A frame is a sixtieth of a
    /// second here whatever the clock says, so 600 of them are ten seconds of the editor's time.
    /// </summary>
    private void AwaitCheck()
    {
        var editor = _world.Editor;
        for (var i = 0; i < 600 && !(editor.Check == DraftCheck.Ready && editor.CheckedVersion == editor.Draft!.Version); i++)
        {
            FinishJobs();
            EditorFrame();
        }
    }

    /// <summary>Waits for the jobs that are scheduled or running, pumping as the frame loop does; one that never ends fails the test.</summary>
    private void FinishJobs()
    {
        var limit = TimeSpan.FromSeconds(30);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var spin = new SpinWait();
        while (true)
        {
            _jobs.Pump();
            if (_jobs.Pending == 0)
                return;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > limit)
                Assert.Fail($"{_jobs.Pending} job(s) were still running after {limit.TotalSeconds:0} s; the editor's check is {_world.Editor.Check}");
            spin.SpinOnce(-1);
        }
    }

    /// <summary>Simulates and draws, as the game does, until a condition holds; the renderer reports every design installed.</summary>
    private bool PlayUntil(Func<bool> condition, int steps = 3000)
    {
        for (var i = 0; i < steps && !condition(); i++)
        {
            Tick(1, sleep: true);
            Bridge.ReportInstalledDesigns(_snapshot.Content.Designs.Length);
            EditorFrame();
        }

        return condition();
    }

    /// <summary>Presses and lets go of the editor key, then plays until the server's grant has opened the editor.</summary>
    private void OpenEditor()
    {
        OpenEditorInSelectTool();
        // Most editor tests exercise placing, so they start with the remembered part held.
        _world.Editor.ChoosePart(_world.Editor.Part);
    }

    /// <summary>Opens the editor as the player does and leaves it as it opens: in the select tool.</summary>
    private void OpenEditorInSelectTool()
    {
        EditorFrame(() => Key(GlfwKey.B, true));
        EditorFrame(() => Key(GlfwKey.B, false));
        Assert.True(PlayUntil(() => _world.Editor.Shown), $"the editor should open, not {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason} {_world.Editor.Stage}");
        Assert.False(_world.Editor.Placing);
        Assert.False(_world.Editor.HasGhost);
    }

    [Fact]
    public void TheEditorAlwaysOpensInTheSelectToolEvenAfterAPartWasChosenInAnEarlierEdit()
    {
        OpenEditorInSelectTool();
        var editor = _world.Editor;
        editor.ChoosePart(editor.Part);
        Assert.True(editor.Placing);

        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.Equal(EditorStage.Closed, editor.Stage);
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.True(PlayUntil(() => _snapshot.Editor.Phase == EditorPhase.Closed));
        EditorFrame();

        OpenEditorInSelectTool();
        Assert.False(editor.Placing);
    }

    /// <summary>Where the edited hull's centre is on screen this frame.</summary>
    private float2 HullOnScreen()
    {
        Assert.True(_world.Project(_world.OwnDrawnPosition, out var at));
        return at;
    }

    [Fact]
    public void TheEditorKeyAsksFirstAndTheGrantShowsTheEditorWithThePointerAndNothingForTheHull()
    {
        Frame();
        Assert.True(_router.Captured);
        Frame(() => Key(GlfwKey.W, true));
        Assert.True(Sent().Forward > 0);

        // The key asks the server; until it answers the world flies on as before, the pointer still steers.
        EditorFrame(() => Key(GlfwKey.B, true));
        Assert.Equal(EditorStage.Requesting, _world.Editor.Stage);
        EditorFrame(() => Key(GlfwKey.B, false));
        Assert.False(_world.Editor.Shown);
        Assert.True(_router.Captured);
        Assert.True(Sent().Forward > 0);

        // The frame that sees the grant shows the editor, frees the pointer and gives the hull no controls, with W
        // still held.
        for (var i = 0; i < 600 && _snapshot.Editor.Phase != EditorPhase.Open; i++)
            Tick();
        Assert.Equal(EditorPhase.Open, _snapshot.Editor.Phase);
        EditorFrame();
        Assert.True(_world.Editor.Shown);
        Assert.True(_world.PointerView);
        Assert.False(_router.Captured);
        var sent = Sent();
        Assert.Equal((0f, false, false), (sent.Forward, sent.Boost, sent.Align));

        // Boost, the command key and Halt are not flight's while the editor is open.
        EditorFrame(() =>
        {
            Key(GlfwKey.Space, true);
            Key(GlfwKey.N, true);
            Key(GlfwKey.H, true);
        });
        sent = Sent();
        Assert.Equal(ViewMode.Pilot, _world.Mode);
        Assert.False(sent.Boost);
        Assert.Equal(0f, sent.Forward);
        Assert.Equal(OrderKind.None, _snapshot.Hulls[_snapshot.OwnHull].Order.Kind);
    }

    [Fact]
    public void EscapeClosesTheEditorAndKeysHeldThroughItWaitToBeLetGo()
    {
        OpenEditor();
        EditorFrame(() => Key(GlfwKey.W, true));
        Assert.Equal(0f, Sent().Forward);

        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.Equal(EditorStage.Closed, _world.Editor.Stage);
        Assert.Null(_world.Editor.Draft);
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.True(_router.Captured);
        Assert.True(_world.FlightHeld);
        EditorFrame();
        Assert.Equal(0f, Sent().Forward);

        // W let go and pressed again flies.
        EditorFrame(() => Key(GlfwKey.W, false));
        Assert.False(_world.FlightHeld);
        EditorFrame(() => Key(GlfwKey.W, true));
        Assert.True(Sent().Forward > 0);
        Assert.True(PlayUntil(() => _snapshot.Editor.Phase == EditorPhase.Closed));
        Assert.Equal(EditorReason.Cancelled, _snapshot.Editor.Reason);
    }

    [Fact]
    public void TheEditorKeyIsLeftToATextFieldThatHasTheKeyboard()
    {
        _floating = new FloatingWindow { Open = true, Pinned = false };
        _floatingFull = true;
        _floatingField = true;
        _surfaceOpen = true;
        Frame();
        Frame(() => Move(FieldOf(_floating)));
        Frame(() => Click());
        Frame();
        Assert.True(ImGui.GetIO().WantTextInput);
        EditorFrame(() => Key(GlfwKey.B, true));
        Assert.Equal(EditorStage.Closed, _world.Editor.Stage);
    }

    [Fact]
    public void ThePointerOverAPanelNeitherPlacesNorOrbitsAndOverTheShipItPlaces()
    {
        OpenEditor();
        var editor = _world.Editor;
        var blocks = editor.Draft!.Boxes.Length;
        for (var i = 0; i < 30; i++)
            EditorFrame();

        // Over the ship the part's ghost shows where it would go, and fits.
        var hull = HullOnScreen();
        EditorFrame(() => Move(hull));
        Assert.True(editor.HasHover);
        Assert.True(editor.HasGhost);
        Assert.Equal(DraftEdit.Done, editor.GhostCheck);

        // Over a panel: no ghost, and a click there is the panel's.
        EditorFrame(() => Move(OverButton));
        EditorFrame();
        Assert.True(_router.PointerOverInterface);
        Assert.False(editor.HasHover);
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(1, _buttonClicks);
        Assert.Equal(blocks, editor.Draft!.Boxes.Length);

        // A right drag begun on the panel does not orbit; one begun over space does.
        Vector3 Camera() => _world.CameraPosition.RelativeTo(_world.OwnDrawnPosition);
        var before = Camera();
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Move(EmptySpace + new float2(120, 0)));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.True((Camera() - before).Length() < 0.05f, $"moved {(Camera() - before).Length()}");
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Move(EmptySpace + new float2(-120, 0)));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.True((Camera() - before).Length() > 1f);

        // A click over the ship places the part, and Ctrl+Z takes it back.
        hull = HullOnScreen();
        EditorFrame(() => Move(hull));
        Assert.Equal(DraftEdit.Done, editor.GhostCheck);
        EditorFrame(() => Click());
        Assert.Equal(blocks + 1, editor.Draft!.Boxes.Length);
        EditorFrame(() =>
        {
            Key(GlfwKey.LeftControl, true);
            Key(GlfwKey.Z, true);
        });
        Assert.Equal(blocks, editor.Draft!.Boxes.Length);
        EditorFrame(() => Key(GlfwKey.Z, false));
        EditorFrame(() => Key(GlfwKey.Y, true));
        Assert.Equal(blocks + 1, editor.Draft!.Boxes.Length);
    }

    [Fact]
    public void AutomaticCargoChangesReuseCheckedGeometryAndTakeNoFrameMemory()
    {
        OpenEditor();
        AwaitCheck();
        FinishJobs();
        var editor = _world.Editor;
        editor.Track(_snapshot, Bridge, 1);
        var design = editor.Checked.Design;
        var rack = Array.FindIndex(editor.Source!.Types, type => type.Cargo > 0);
        HoldContainer[] cargo = [new(rack, 0, 0, 100, 50, default)];
        var probe = new AllocationProbe();
        while (probe.Run())
            for (var i = 0; i < 20; i++)
            {
                _snapshot.Hulls[_snapshot.OwnHull].Cargo = i % 2 == 0 ? cargo : ReadOnlyMemory<HoldContainer>.Empty;
                probe.Start();
                editor.Track(_snapshot, Bridge, 1);
                probe.Stop();
                FinishJobs();
                probe.Start();
                editor.Track(_snapshot, Bridge, 1);
                probe.Stop();
                Assert.True(editor.CargoFits);
                Assert.Equal(i % 2 == 0 ? 1 : 0, editor.DraftCargo.Length);
                Assert.Same(design, editor.Checked.Design);
            }
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void CargoPreviewDisablesApplyForRackRemovalAndUndoRestoresPackedDrawing()
    {
        OpenEditor();
        var editor = _world.Editor;
        var source = editor.Source!;
        var rack = Array.FindIndex(source.Types, type => type.Cargo > 0);
        var index = (int)(_snapshot.Hulls[_snapshot.OwnHull].Id & 0xFFFF);
        Assert.True(ServerHulls.BlockStates.TryAddCargo(ServerHulls.Info(index).BlockState, _snapshot.Content,
            new(rack, 0, 0, 100, 50, default), new byte[1024]));
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Cargo.Length == 1));
        editor.StopPlacing();
        editor.Select(rack, false);
        editor.DeleteSelected();
        AwaitCheck();
        Assert.False(editor.CargoFits);
        Assert.False(editor.CanApply);
        Assert.False(editor.Apply(Bridge));
        editor.Undo();
        AwaitCheck();
        Assert.True(editor.CargoFits);
        Assert.Equal(1, editor.DraftCargo.Length);
        Assert.Equal(100, editor.DraftCargo[0].Amount);
    }

    [Fact]
    public void FuelPreviewKeepsGrowthAndWarnsWhenShrinkingBelowTheLevel()
    {
        OpenEditor();
        var editor = _world.Editor;
        var tank = editor.Source!.Tanks[0].Block;
        editor.StopPlacing();
        editor.Select(tank, false);
        Assert.True(editor.BeginBlockResize(true));
        var side = -1;
        for (var candidate = 0; candidate < 6; candidate++)
            if (editor.Draft!.CanResize(tank, candidate, 2) == DraftEdit.Done) { side = candidate; break; }
        Assert.True(side >= 0);
        editor.SizeBlockFace(side, 2);
        editor.EndBlockResize();
        AwaitCheck();
        Assert.False(editor.DumpsFuel);
        Assert.True(editor.Apply(Bridge));
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed));
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id == _snapshot.Editor.Hull));
        var hull = (int)(_snapshot.Editor.Hull & 0xFFFF);
        TankHarness.Fill(ServerHulls, hull, 1f);
        OpenEditor();
        editor.StopPlacing();
        editor.Select(tank, false);
        Assert.True(editor.BeginBlockResize(true));
        editor.SizeBlockFace(side, 1);
        editor.EndBlockResize();
        AwaitCheck();
        Assert.True(editor.DumpsFuel);
        Assert.True(editor.FuelDump[editor.Source!.Tanks[0].Kind] > 0);
    }

    // One edit that leaves the draft different from the blueprint: the first tank deleted.
    private void MakeAnEdit()
    {
        var editor = _world.Editor;
        var tank = editor.Source!.Tanks[0].Block;
        editor.StopPlacing();
        editor.Select(tank, false);
        editor.DeleteSelected();
        Assert.True(editor.Dirty);
    }

    [Fact]
    public void TheEditorKeyWithChangesAsksBeforeDiscardingAndKeepEditingKeepsTheDraft()
    {
        OpenEditor();
        var editor = _world.Editor;
        MakeAnEdit();
        var version = editor.Draft!.Version;
        var blocks = editor.Draft.Boxes.Length;

        EditorFrame(() => Key(GlfwKey.B, true));
        EditorFrame(() => Key(GlfwKey.B, false));
        Assert.True(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Editing, editor.Stage);
        Assert.Equal(version, editor.Draft!.Version);

        // Enter keeps editing; so do Escape and the editor key again, and each time the draft is whole.
        foreach (var key in new[] { GlfwKey.Enter, GlfwKey.Escape, GlfwKey.B })
        {
            EditorFrame(() => Key(key, true));
            EditorFrame(() => Key(key, false));
            Assert.False(editor.ConfirmDiscard);
            Assert.Equal(EditorStage.Editing, editor.Stage);
            Assert.Equal(blocks, editor.Draft!.Boxes.Length);
            Assert.Equal(version, editor.Draft.Version);
            EditorFrame(() => Key(GlfwKey.B, true));
            EditorFrame(() => Key(GlfwKey.B, false));
            Assert.True(editor.ConfirmDiscard);
        }

        // Nothing else is read while it is up: the key to flight and the edit's own keys do nothing.
        EditorFrame(() => Key(GlfwKey.W, true));
        Assert.True(editor.ConfirmDiscard);
        Assert.Equal(0f, Sent().Forward);
        EditorFrame(() => Key(GlfwKey.W, false));

        // Discard is what the question's button does: the edit ends and the draft goes.
        editor.Cancel(Bridge);
        Assert.False(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.Null(editor.Draft);
    }

    [Fact]
    public void EscapeAndTheCancelButtonWithChangesAskAndWithoutChangesLeaveAtOnce()
    {
        OpenEditor();
        var editor = _world.Editor;
        MakeAnEdit();
        EditorFrame(() => Key(GlfwKey.Escape, true));
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.True(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Editing, editor.Stage);
        editor.KeepEditing();

        // The Cancel button is the same call.
        Assert.False(editor.Leave(Bridge));
        Assert.True(editor.ConfirmDiscard);
        editor.KeepEditing();

        // An edit taken back is no change: the way out is open again, with no question.
        editor.Undo();
        Assert.False(editor.Dirty);
        EditorFrame(() => Key(GlfwKey.Escape, true));
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.False(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Closed, editor.Stage);
    }

    [Fact]
    public void TheEditorKeyWithNoChangesClosesAtOnceWithNoQuestion()
    {
        OpenEditor();
        var editor = _world.Editor;
        Assert.False(editor.Dirty);
        EditorFrame(() => Key(GlfwKey.B, true));
        EditorFrame(() => Key(GlfwKey.B, false));
        Assert.False(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.Null(editor.Draft);
    }

    [Fact]
    public void ClosingTheWindowWithChangesAsksBeforeQuittingAndWithoutChangesQuits()
    {
        // The frame loop hands a close request, the window's close button or Alt+F4, to this rule. GLFW's close
        // flag cannot be driven headless, so what is checked here is the decision and the question it puts up;
        // answering it with Discard is App.Quit, which needs the whole app.
        OpenEditor();
        var editor = _world.Editor;

        // Nothing to lose: the close request quits at once, and no question is put up.
        Assert.False(editor.WouldLoseChanges);
        Assert.False(ScreenHost.CloseAsksFirst(editor));
        Assert.False(editor.ConfirmDiscard);

        // A change in the draft: the window stays open and the question stands over the edit.
        MakeAnEdit();
        Assert.True(ScreenHost.CloseAsksFirst(editor));
        Assert.True(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Editing, editor.Stage);

        // Keep editing cancels the close: the draft is whole, and the next close request asks again.
        editor.KeepEditing();
        Assert.False(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Editing, editor.Stage);
        Assert.True(editor.Dirty);
        Assert.True(ScreenHost.CloseAsksFirst(editor));
        Assert.True(editor.ConfirmDiscard);

        // Discard is the question's own button: the edit ends and the draft goes, so nothing asks after it.
        editor.Cancel(Bridge);
        Assert.False(editor.ConfirmDiscard);
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.Null(editor.Draft);
        Assert.False(ScreenHost.CloseAsksFirst(editor));
    }

    [Fact]
    public void AnEditTheServerEndsTakesTheQuestionAwayAndIsNotAskedAbout()
    {
        OpenEditor();
        var editor = _world.Editor;
        MakeAnEdit();
        Assert.True(editor.AskDiscard());
        Assert.True(editor.ConfirmDiscard);
        // The server ends the edit: the player's cancel (the bridge's) arrives as the edit closing under the question.
        Bridge.CancelEdit();
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed));
        Assert.False(editor.ConfirmDiscard);
    }

    [Fact]
    public void FuelLossNeedsTwoAppliesAndEscapeOrAnEditResetsConfirmation()
    {
        OpenEditor();
        var editor = _world.Editor;
        var tank = editor.Source!.Tanks[0].Block;
        editor.StopPlacing();
        editor.Select(tank, false);
        editor.DeleteSelected();
        AwaitCheck();
        Assert.True(editor.FuelKnown);
        Assert.True(editor.DumpsFuel);
        Assert.False(editor.Apply(Bridge));
        Assert.True(editor.ConfirmDump);
        EditorFrame(() => Key(GlfwKey.Escape, true));
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.False(editor.ConfirmDump);
        Assert.Equal(EditorStage.Editing, editor.Stage);
        Assert.False(editor.Apply(Bridge));
        editor.Undo();
        Assert.False(editor.ConfirmDump);
        AwaitCheck();
        Assert.False(editor.DumpsFuel);
        editor.Select(tank, false);
        editor.DeleteSelected();
        AwaitCheck();
        Assert.False(editor.Apply(Bridge));
        Assert.True(editor.Apply(Bridge));
    }

    [Fact]
    public void AnEditPlacedWithTheMouseIsAppliedByTheServerAndTheNewShipFlies()
    {
        OpenEditor();
        var editor = _world.Editor;
        var old = _snapshot.Hulls[_snapshot.OwnHull].Id;
        var oldBlocks = BlockSet.Count(_snapshot.Hulls[_snapshot.OwnHull].Blocks.Span);
        var designs = _snapshot.Content.Designs.Length;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.False(editor.CanApply);

        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Click());
        Assert.True(editor.Draft!.CanUndo);
        // Apply waits for the worker's check of exactly this version.
        Assert.False(editor.CanApply);
        AwaitCheck();

        Assert.Equal(DraftCheck.Ready, editor.Check);
        Assert.True(editor.CanApply);
        Assert.Equal(oldBlocks + 1, editor.Checked.Design!.BlockCount);

        Assert.True(editor.Apply(Bridge));
        Assert.Equal(EditorStage.Applying, editor.Stage);
        Assert.False(editor.CanEdit);
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.True(editor.NoticeApplied, $"{editor.Notice}");
        Assert.Null(editor.Draft);
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id != old));
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        Assert.Equal(_snapshot.Editor.Hull, own.Id);
        Assert.Equal(designs, own.Design);
        Assert.Equal(oldBlocks + 1, BlockSet.Count(own.Blocks.Span));

        // The pilot view is back, and the new ship takes the controls.
        EditorFrame();
        Assert.False(_world.Editor.Shown);
        Assert.True(_router.Captured);
        EditorFrame(() => Key(GlfwKey.W, true));
        Assert.True(Sent().Forward > 0);
    }

    [Fact]
    public void DamageClosesTheEditKeepsTheDraftAndTheNextGrantGoesOnWithIt()
    {
        OpenEditor();
        var editor = _world.Editor;
        var blocks = editor.Draft!.Boxes.Length;
        var token = editor.Token;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Click());
        Assert.Equal(blocks + 1, editor.Draft!.Boxes.Length);

        // A hit while the edit is open: the server ends it, the editor says why and keeps the player's changes.
        var hulls = (HullStore)typeof(ServerHost).GetField("_hulls", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(_server)!;
        var own = (int)(_snapshot.Hulls[_snapshot.OwnHull].Id & 0xFFFF);
        var board = new NoticeBoard(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"), _actions));
        var tracker = new EditorNoticeTracker();
        tracker.Update(board, editor, static (_, _, _) => default);
        hulls.Info(own).DamageTick = _tick;
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed));
        Assert.Equal(EditorReason.Damaged, editor.Notice);
        Assert.True(editor.DraftKept);
        // The server's refusal is one notice that says the reason it was given.
        tracker.Update(board, editor, static (reason, _, kept) => kept && reason == EditorReason.Damaged ? "closed, kept"u8 : "wrong"u8);
        Assert.Equal(1, board.Count);
        Assert.Equal(NoticeKinds.EditRefused, board.NoticeAt(0).Id);
        Assert.Equal("closed, kept", System.Text.Encoding.UTF8.GetString(board.TextAt(0)));
        tracker.Update(board, editor, static (_, _, _) => "again"u8);
        Assert.Equal(1, board.Count);
        Assert.False(_world.Editor.Shown);
        Assert.True(_router.Captured);

        // Asking again at once is refused with the wait, and the draft is still kept.
        EditorFrame(() => Key(GlfwKey.B, true));
        EditorFrame(() => Key(GlfwKey.B, false));
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed));
        Assert.Equal(EditorReason.Quiet, editor.Notice);
        Assert.True(editor.NoticeWait > 0);
        Assert.NotNull(editor.Draft);

        // Once the hull is quiet again, the grant opens the same draft, on the edit's new token.
        hulls.Info(own).DamageTick = long.MinValue;
        OpenEditor();
        Assert.Equal(blocks + 1, editor.Draft!.Boxes.Length);
        Assert.True(editor.Draft.CanUndo);
        Assert.False(editor.DraftRestarted);
        Assert.NotEqual(token, editor.Token);
    }


    // The New ship dialog as ScreenHost wires it: the production keys (NewShipDialog.HandleKeys, after a tip's
    // Escape), the production panel content inside the one window ScreenHost opens, and its surface rule: the
    // pointer is shown and the world reads no input while it is open.
    private readonly NewShipDialog _newShip = new();
    private readonly ImInputString _newShipName = new(NewShipDialog.NameBytes);
    private Action? _drawOver;

    private void DrawNewShipDialog()
    {
        _newShip.Update(_snapshot, _world.Editor, _snapshot.Hulls[_snapshot.OwnHull].Id);
        if (!_newShip.Open)
            return;
        Kit.BeginFrame(_tipKit!);
        var panel = NewShipDialog.Panel(Screen, _tipScale);
        ImGui.SetNextWindowPos(float2.Zero);
        ImGui.SetNextWindowSize(Screen);
        ImGui.Begin("##newship"u8, ScreenHost.RootFlags);
        var pad = new float2(Kit.Px(Theme.Space6));
        ImGui.SetCursorScreenPos(new float2(panel.Left, panel.Top) + pad);
        ImGui.BeginChild("##newshippanel"u8, new float2(panel.Width, panel.Height) - pad * 2f, ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground);
        NewShipPanel.DrawBody(_newShip, _newShipName, _snapshot, Bridge, _tipKit!);
        ImGui.EndChild();
        ImGui.End();
    }

    /// <summary>One frame as <c>App.Run</c> orders it with the dialog: a tip's Escape first, then the dialog's and the editor's keys.</summary>
    private void DroneFrame(Action? poll = null)
    {
        _jobs.Pump();
        _surfaceOpen = _newShip.Open;
        Frame(poll, () =>
        {
            var tipBack = _tipBoard is { Active: true } tips && tips.Escape(true, _actions.Pressed(_devices, InputAction.Pause, true));
            var used = tipBack || _newShip.HandleKeys(_actions, _devices, _snapshot, _world.Editor, Bridge, _tipBoard!, _newShipName, ImGui.GetIO().WantTextInput, _router.PointerOverInterface);
            _surfaceOpen = _newShip.Open;
            return used;
        });
    }

    /// <summary>Simulates and draws with the dialog until a condition holds; the renderer reports every design installed.</summary>
    private bool PlayDroneUntil(Func<bool> condition, int steps = 3000)
    {
        for (var i = 0; i < steps && !condition(); i++)
        {
            Tick(1, sleep: true);
            Bridge.ReportInstalledDesigns(_snapshot.Content.Designs.Length);
            DroneFrame();
        }

        return condition();
    }

    /// <summary>Leaves the pod in the drone, with tips and the dialog's drawing set up, and settles a few frames.</summary>
    private uint UseDrone()
    {
        UseTips();
        _drawOver = DrawNewShipDialog;
        Bridge.RequestControl(0);
        Assert.True(PlayUntil(() => _snapshot.OwnIsDrone), "the player should be in the drone");
        DroneFrame();
        DroneFrame();
        return _snapshot.Hulls[_snapshot.OwnHull].Id;
    }

    private void PressKey(GlfwKey key)
    {
        DroneFrame(() => Key(key, true));
        DroneFrame(() => Key(key, false));
    }

    private void Type(string text)
    {
        DroneFrame(() =>
        {
            foreach (var c in text)
                ImGui.GetIO().AddInputCharacter(c);
        });
    }

    private void OpenNewShipDialog()
    {
        PressKey(GlfwKey.B);
        DroneFrame();
        DroneFrame();
        Assert.Equal(NewShipStage.Naming, _newShip.Stage);
        Assert.True(ImGui.GetIO().WantTextInput, "the caret should be in the name field");
    }

    private int HullIndex(uint id)
    {
        for (var i = 0; i < _snapshot.HullCount; i++)
            if (_snapshot.Hulls[i].Id == id)
                return i;
        return -1;
    }

    [Fact]
    public void TheEditorKeyInTheDroneOpensTheNewShipDialogWithTheTipBesideItAndNotTheEditor()
    {
        var drone = UseDrone();
        var board = _tipBoard!;
        Assert.True(_router.Captured);
        PressKey(GlfwKey.B);
        DroneFrame();
        DroneFrame();
        Assert.Equal(NewShipStage.Naming, _newShip.Stage);
        Assert.Equal(EditorStage.Closed, _world.Editor.Stage);
        Assert.Equal(EditorPhase.Closed, _snapshot.Editor.Phase);
        Assert.False(_router.Captured);
        Assert.True(ImGui.GetIO().WantTextInput, "the caret should be in the name field");
        Assert.Equal("drone-edit", board.Current.Id);
        Assert.False(_tipRect.Overlaps(NewShipDialog.Panel(Screen, 1f)), $"tip {_tipRect} over the dialog");
        Assert.Equal(drone, _snapshot.Hulls[_snapshot.OwnHull].Id);

        // Escape closes the tip first and the dialog next; the pointer goes back to flight.
        PressKey(GlfwKey.Escape);
        Assert.False(board.Active);
        Assert.True(_newShip.Open);
        PressKey(GlfwKey.Escape);
        Assert.False(_newShip.Open);
        DroneFrame();
        Assert.True(_router.Captured);

        // Every press of the key brings the tip back, and a tick for good ends it: the dialog still opens.
        PressKey(GlfwKey.B);
        Assert.True(_newShip.Open);
        Assert.Equal("drone-edit", board.Current.Id);
        board.DontShowAgain = true;
        board.Close();
        Assert.Equal(["drone-edit"], _tipSettings!.HiddenTips);
        PressKey(GlfwKey.Escape);
        Assert.False(_newShip.Open);
        PressKey(GlfwKey.B);
        Assert.True(_newShip.Open);
        Assert.False(board.Active);
    }

    [Fact]
    public void ControlBInTheDroneEditsTheDroneItselfWithNoDialogAndNoTip()
    {
        var drone = UseDrone();
        DroneFrame(() =>
        {
            Key(GlfwKey.LeftControl, true);
            Key(GlfwKey.B, true);
        });
        DroneFrame(() =>
        {
            Key(GlfwKey.B, false);
            Key(GlfwKey.LeftControl, false);
        });
        Assert.False(_newShip.Open);
        Assert.False(_tipBoard!.Active);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown), $"{_world.Editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.Equal(drone, _world.Editor.Hull);
        Assert.Equal(drone, _snapshot.Hulls[_snapshot.OwnHull].Id);
        Assert.False(_world.EditedPosition.RelativeTo(_world.OwnDrawnPosition).Length() > 0.01f);

        // B again cancels, as it does for every edit.
        PressKey(GlfwKey.B);
        Assert.True(PlayDroneUntil(() => _world.Editor.Stage == EditorStage.Closed));
        Assert.False(_newShip.Open);

        // Not a ship just built: closing this edit never moves the player.
        Assert.Equal(0u, _world.Editor.FollowHull);
        for (var i = 0; i < 30; i++)
            DroneFrame();
        Assert.Equal(drone, _snapshot.Hulls[_snapshot.OwnHull].Id);
        Assert.False(Bridge.ConsumeControlRequest(out _));
    }

    [Fact]
    public void TheEditorKeyInAShipEditsTheShipAsBeforeWithNoDialogAndNoTip()
    {
        UseTips();
        _drawOver = DrawNewShipDialog;
        Assert.False(_snapshot.OwnIsDrone);
        var ship = _snapshot.Hulls[_snapshot.OwnHull].Id;
        PressKey(GlfwKey.B);
        Assert.False(_newShip.Open);
        Assert.False(_tipBoard!.Active);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown), $"{_world.Editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.Equal(ship, _world.Editor.Hull);
        // Ctrl does not change that in a ship.
        PressKey(GlfwKey.B);
        Assert.True(PlayDroneUntil(() => _world.Editor.Stage == EditorStage.Closed));
        DroneFrame(() =>
        {
            Key(GlfwKey.LeftControl, true);
            Key(GlfwKey.B, true);
        });
        DroneFrame(() =>
        {
            Key(GlfwKey.B, false);
            Key(GlfwKey.LeftControl, false);
        });
        Assert.False(_newShip.Open);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown));
    }

    [Fact]
    public void EnterBuildsAGoodNameWaitsForTheHullAndOpensTheEditorOnTheNewShipWhileTheDroneStaysFlown()
    {
        var drone = UseDrone();
        var hulls = _snapshot.HullCount;
        OpenNewShipDialog();

        // Nothing typed: Enter does nothing, and Build is off.
        PressKey(GlfwKey.Enter);
        Assert.Equal(NewShipStage.Naming, _newShip.Stage);
        Assert.Equal(NewShipStatus.None, _snapshot.NewShip.Status);

        Type("  Scout ");
        Assert.Equal("  Scout ", _newShipName.ToString());
        Assert.Equal(NameProblem.None, NewShipDialog.Check(_newShipName.ToString()));
        DroneFrame(() => Key(GlfwKey.Enter, true));
        DroneFrame(() => Key(GlfwKey.Enter, false));
        Assert.Equal(NewShipStage.Waiting, _newShip.Stage);
        Assert.True(_newShip.Busy);

        // While the server works neither Escape nor Cancel closes the dialog, so no grant is left unclaimed.
        PressKey(GlfwKey.Escape);
        Assert.True(_newShip.Open);

        // The creation answer comes with the grant, and the hull follows it in the snapshot: until it is there the
        // editor waits instead of opening on nothing, however many frames are drawn.
        for (var i = 0; i < 3000 && _snapshot.NewShip.Status != NewShipStatus.Created; i++)
        {
            Tick(1, sleep: true);
            Bridge.ReportInstalledDesigns(_snapshot.Content.Designs.Length);
            DroneFrame();
        }

        Assert.Equal(NewShipStatus.Created, _snapshot.NewShip.Status);
        var created = _snapshot.NewShip.Hull;
        var kept = _snapshot.HullCount;
        var gap = HullIndex(created);
        if (gap >= 0)
        {
            // The hull came with the answer: hide it, as a snapshot that came later would have it.
            Assert.Equal(kept - 1, gap);
            _snapshot.HullCount = gap;
        }

        DroneFrame();
        DroneFrame();
        DroneFrame();
        Assert.Equal(EditorStage.Requesting, _world.Editor.Stage);
        Assert.False(_world.Editor.Shown);
        Assert.Equal(NewShipStage.Building, _newShip.Stage);
        Assert.Equal(EditorPhase.Open, _snapshot.Editor.Phase);
        if (gap >= 0)
            _snapshot.HullCount = kept;
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown));
        DroneFrame();

        Assert.True(_world.Editor.Shown, $"{_world.Editor.Stage} {_snapshot.Editor.Phase}");
        Assert.False(_newShip.Open);
        Assert.Equal(created, _world.Editor.Hull);
        Assert.Equal(drone, _snapshot.Hulls[_snapshot.OwnHull].Id);
        Assert.Equal(hulls + 1, _snapshot.HullCount);
        Assert.True(HullIndex(created) >= 0);
        Assert.Equal(1, _world.Editor.Draft!.Boxes.Length);
        Assert.Equal("Scout", _world.Editor.Source!.Name);
        var apart = _world.EditedPosition.RelativeTo(_world.OwnDrawnPosition).Length();
        Assert.InRange(apart, 30f, 80f);
        Assert.True(_world.Project(_world.EditedPosition, out _));
    }

    [Fact]
    public void ABuiltShipIsEditedWhereItIsAppliedByTheServerAndThePlayerThenFliesIt()
    {
        var drone = UseDrone();
        OpenNewShipDialog();
        Type("Scout");
        PressKey(GlfwKey.Enter);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown), $"{_newShip.Stage} {_world.Editor.Stage} {_snapshot.NewShip.Status}/{_snapshot.NewShip.Reason}");
        var editor = _world.Editor;
        var created = editor.Hull;
        var designs = _snapshot.Content.Designs.Length;
        for (var i = 0; i < 30; i++)
            DroneFrame();

        // The edit opens in the select tool; choosing a part starts placing.
        Assert.False(editor.Placing);
        editor.ChoosePart(editor.Part);

        // The pointer finds the new ship where it is, not the drone, and a click places a block on it.
        Assert.True(_world.Project(_world.EditedPosition, out var middle));
        DroneFrame(() => Move(middle));
        Assert.True(editor.HasHover, "the pointer should be over the new ship");
        DroneFrame(() => Click());
        Assert.Equal(2, editor.Draft!.Boxes.Length);
        for (var i = 0; i < 600 && !(editor.Check == DraftCheck.Ready && editor.CheckedVersion == editor.Draft.Version); i++)
        {
            FinishJobs();
            DroneFrame();
        }

        Assert.True(editor.CanApply);
        // Creating a ship starts the server's commit cooldown; Apply before it ends is refused and the edit stays open.
        Tick((int)(_snapshot.Content.Editor.CommitSeconds + 1) * TickLoop.SimulationHz);
        var board = new NoticeBoard(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"), _actions));
        var tracker = new EditorNoticeTracker();
        tracker.Update(board, editor, static (_, _, _) => default);
        Assert.True(editor.Apply(Bridge));
        Assert.True(PlayDroneUntil(() =>
        {
            tracker.Update(board, editor, static (_, _, _) => default);
            return editor.Stage == EditorStage.Closed;
        }), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        // The outcome is one notice, and no waiting notice is left behind.
        var kinds = Enumerable.Range(0, board.Visible).Select(r => board.NoticeAt(r).Id).ToArray();
        Assert.Equal(1, kinds.Count(k => k == NoticeKinds.ShipFlown));
        Assert.DoesNotContain(NoticeKinds.EditAsking, kinds);
        Assert.True(editor.NoticeApplied);
        Assert.True(editor.NoticeBuilt);
        Assert.Equal(-1, HullIndex(created));
        Assert.True(PlayDroneUntil(() => _snapshot.Editor.Hull != created && HullIndex(_snapshot.Editor.Hull) >= 0));
        var built = _snapshot.Hulls[HullIndex(_snapshot.Editor.Hull)];
        Assert.Equal(designs, built.Design);
        Assert.Equal(2, BlockSet.Count(built.Blocks.Span));

        // Closing the edit put the player in control of the ship they designed; the drone they left is gone.
        Assert.True(PlayDroneUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id == built.Id), "the player should fly the built ship");
        Assert.True(HullIndex(drone) < 0, "the drone is removed when its pilot takes a ship");
        Assert.False(_snapshot.OwnIsDrone);
        Assert.Equal(0u, editor.FollowHull);
        Assert.Equal(FollowRefusal.None, editor.FollowNotice);
        DroneFrame();
        Assert.True(_router.Captured);
        Assert.False(_world.Editor.Shown);
    }

    // The part workshop on an edit as ScreenHost wires it: the production link (PartBuildLink) before anything is
    // drawn, the dialog's answer followed, the bar's build buttons (the production helper) where the bar has them,
    // and the workshop's Escape and editor key read after the panels.
    private readonly PartBuildLink _partLink = new();

    private void DrawPartBuild()
    {
        var editor = _world.Editor;
        if (_partLink.Opens(editor))
            _partLink.Begin(editor, _world.OpenWorkshop());
        _partLink.Track(editor, _world.Workshop, Bridge);
        DrawNewShipDialog();
        if (_world.Workshop is not { Shown: true, Bound: true } w)
            return;
        Kit.BeginFrame(_tipKit!);
        var bar = EditorLayout.Of(Screen, _tipScale).Bar;
        ImGui.SetNextWindowPos(new float2(bar.Left, bar.Top));
        ImGui.SetNextWindowSize(new float2(bar.Width, bar.Height));
        ImGui.Begin("##workbar"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        var pad = Kit.Px(EditorLayout.Pad);
        ImGui.SetCursorScreenPos(new float2(bar.Left + pad, bar.Top + pad));
        // The five buttons before them, which the helper follows on the same line.
        ImGui.Dummy(new float2(EditorLayout.WorkshopButtonsWidth(_tipScale), Kit.Px(EditorLayout.ButtonHeight)));
        ScreenHost.WorkshopBuildButtons(_tipKit!, _partLink, w, editor, Bridge, 1f, Kit.Px(EditorLayout.ButtonHeight), Kit.Px(EditorLayout.ButtonGap), editor.Server.DebugFill);
        ImGui.End();
        if (_actions.Pressed(_devices, InputAction.Pause, true))
            w.Escape(ImGui.GetIO().WantTextInput);
        else if (_actions.InterfaceShortcutPressed(_devices, InputAction.ToggleEditor, ImGui.GetIO().WantTextInput, false))
            w.Escape(false);
    }

    /// <summary>One frame as <c>App.Run</c> orders it: the editor's and the dialog's keys are not read while the workshop is shown.</summary>
    private void PartFrame(Action? poll = null)
    {
        _jobs.Pump();
        _surfaceOpen = _newShip.Open;
        Frame(poll, () =>
        {
            if (_world.BuildingParts)
                return false;
            var used = _newShip.HandleKeys(_actions, _devices, _snapshot, _world.Editor, Bridge, _tipBoard!, _newShipName, ImGui.GetIO().WantTextInput, _router.PointerOverInterface);
            _surfaceOpen = _newShip.Open;
            return used;
        });
    }

    private bool PlayPartUntil(Func<bool> condition, int steps = 3000)
    {
        for (var i = 0; i < steps && !condition(); i++)
        {
            Tick(1, sleep: true);
            Bridge.ReportInstalledDesigns(_snapshot.Content.Designs.Length);
            PartFrame();
        }

        return condition();
    }

    private void PartClick(HudRect button)
    {
        var point = new float2((button.Left + button.Right) * 0.5f, (button.Top + button.Bottom) * 0.5f);
        PartFrame(() => Move(point));
        PartFrame();
        PartFrame(() => Button(GlfwMouseButton.Left, true));
        PartFrame(() => Button(GlfwMouseButton.Left, false));
        PartFrame();
    }

    private void PartKey(GlfwKey key)
    {
        PartFrame(() => Key(key, true));
        PartFrame(() => Key(key, false));
    }

    [Fact]
    public void ThePartsChoiceBuildsACockpitTheWorkshopLaunchesItAndTheShipIsEditedAgainWhereItFlies()
    {
        var drone = UseDrone();
        _drawOver = DrawPartBuild;
        OpenNewShipDialog();

        // The dialog offers both kinds; blocks is what it starts on, and a click on Parts chooses the other.
        Assert.False(_newShip.Parts);
        Assert.True(_newShip.PartsButton.Width > 0 && _newShip.BlocksButton.Width > 0);
        PartClick(_newShip.PartsButton);
        Assert.True(_newShip.Parts);
        PartClick(_newShip.BlocksButton);
        Assert.False(_newShip.Parts);
        PartClick(_newShip.PartsButton);
        Assert.True(_newShip.Parts);
        Assert.Equal(NewShipStage.Naming, _newShip.Stage);

        // The name and Enter, as for a ship of blocks. The server makes a lone cockpit, and the edit of it opens
        // in the part workshop, never in the block editor: the player stays in the drone.
        PartFrame();
        Type("Kestrel");
        PartKey(GlfwKey.Enter);
        Assert.Equal(NewShipStage.Waiting, _newShip.Stage);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{_newShip.Stage} {_world.Editor.Stage} {_snapshot.NewShip.Status}/{_snapshot.NewShip.Reason}");
        var editor = _world.Editor;
        var w = _world.Workshop!;
        PartFrame();
        Assert.True(editor.Building);
        Assert.True(editor.BuildingNew);
        Assert.False(editor.Shown);
        Assert.Null(editor.Draft);
        Assert.True(w.Fresh);
        Assert.False(_newShip.Open);
        var created = editor.Hull;
        Assert.Equal(_snapshot.NewShip.Hull, created);
        Assert.Equal(drone, _snapshot.Hulls[_snapshot.OwnHull].Id);
        Assert.Equal(1, w.Draft.Count);
        Assert.Equal("cockpit", w.Draft.Tree.Parts[0].Type);
        Assert.Equal("Kestrel", w.Name.ToString());
        Assert.False(w.Dirty);
        var made = _snapshot.Content.Designs[_snapshot.Hulls[HullIndex(created)].Design];
        Assert.NotNull(made.Parts);
        Assert.Same(made.Parts, editor.Parts);

        // The draft stands where the new hull is, turned as it is turned, not at the drone.
        Assert.Equal(_world.EditedPosition, _world.WorkshopAnchor);
        Assert.Equal(_world.EditedOrientation, _world.WorkshopTurn);
        Assert.InRange(_world.WorkshopAnchor.RelativeTo(_world.OwnDrawnPosition).Length(), 30f, 80f);
        Assert.False(_router.Captured);

        // With nothing built Launch is off: a click on it sends nothing.
        Assert.True(_partLink.ApplyButton.Width > 0);
        PartClick(_partLink.ApplyButton);
        Assert.Equal(EditorStage.Editing, editor.Stage);

        // The player builds; here a whole design at once, as the workshop's Load does it.
        var catalog = made.Parts!.Catalog;
        Assert.True(PartBytes.TryJson(catalog, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "content", "parts", "skiff.json")), out var skiff, out var error), error);
        Assert.True(w.Load(skiff!, saved: false));
        Assert.True(w.Dirty);
        Assert.Null(editor.PartsProblem(w.Draft.Tree));
        var count = w.Draft.Count;
        Assert.True(count > 1);

        // Creating a ship starts the server's commit cooldown. Then Launch, by the pointer: the tree goes out through
        // the editor's own commit and the server replaces the cockpit by the ship.
        Tick((int)(_snapshot.Content.Editor.CommitSeconds + 1) * TickLoop.SimulationHz);
        var board = new NoticeBoard(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"), _actions));
        var tracker = new EditorNoticeTracker();
        tracker.Update(board, editor, static (_, _, _) => default);
        PartFrame();
        PartClick(_partLink.ApplyButton);
        Assert.True(editor.Stage is EditorStage.Applying or EditorStage.Closed, $"{editor.Stage} {w.Feedback}");
        Assert.True(PlayPartUntil(() =>
        {
            tracker.Update(board, editor, static (_, _, _) => default);
            return editor.Stage == EditorStage.Closed;
        }), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        PartFrame();
        Assert.True(editor.NoticeApplied);
        Assert.True(editor.NoticeBuilt);
        Assert.Null(editor.Parts);
        Assert.Equal(1, Enumerable.Range(0, board.Visible).Count(r => board.NoticeAt(r).Id == NoticeKinds.ShipFlown));
        Assert.False(w.Shown);
        Assert.False(w.Bound);
        Assert.False(_partLink.Active);
        Assert.Equal(-1, HullIndex(created));

        // The player is handed the ship they launched, and the drone is gone.
        Assert.True(PlayPartUntil(() => !_snapshot.OwnIsDrone && _snapshot.Hulls[_snapshot.OwnHull].Id != drone), "the player should fly the launched ship");
        var ship = _snapshot.Hulls[_snapshot.OwnHull].Id;
        var design = _snapshot.Content.Designs[_snapshot.Hulls[_snapshot.OwnHull].Design];
        Assert.Equal(count, design.Parts!.Parts.Length);
        Assert.Equal("Kestrel", design.Name);
        Assert.True(HullIndex(drone) < 0);
        PartFrame();
        Assert.True(_router.Captured);

        // The editor key in the ship opens the workshop on it again, where it flies: Apply now, not Launch.
        PartKey(GlfwKey.B);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        PartFrame();
        Assert.False(w.Fresh);
        Assert.False(editor.BuildingNew);
        Assert.Equal(ship, editor.Hull);
        Assert.Equal(count, w.Draft.Count);
        Assert.Equal(_world.OwnDrawnPosition, _world.WorkshopAnchor);

        // A change, then Escape: the workshop's own question, and the edit stays open under it.
        Assert.True(PartRules.TryCreate(catalog, skiff!.Parts[..^1], out var shorter, out _));
        Assert.True(w.Load(shorter!, saved: false));
        PartKey(GlfwKey.Escape);
        Assert.Equal(WorkshopDialog.Leave, w.Dialog);
        Assert.True(w.Shown);
        Assert.True(editor.Building);

        // Discard gives the edit back: the ship is as it was, and the player flies on in it.
        w.Discard();
        PartFrame();
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.Null(editor.Parts);
        Assert.False(w.Bound);
        Assert.False(_partLink.Active);
        Assert.True(PlayPartUntil(() => _snapshot.Editor.Phase == EditorPhase.Closed));
        Assert.Equal(ship, _snapshot.Hulls[_snapshot.OwnHull].Id);
        Assert.Equal(count, _snapshot.Content.Designs[_snapshot.Hulls[_snapshot.OwnHull].Design].Parts!.Parts.Length);
        Assert.Equal(0u, editor.FollowHull);

        // With nothing changed the editor key leaves at once, as it leaves the block editor.
        PartKey(GlfwKey.B);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        PartFrame();
        PartKey(GlfwKey.B);
        PartFrame();
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.False(w.Shown);
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.Null(editor.Parts);

        // An edit the server ends, and one the session forgets, leave no tree behind either.
        PartKey(GlfwKey.B);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.NotNull(editor.Parts);
        ServerHulls.Info((int)(ship & 0xFFFF)).DamageTick = long.MaxValue;
        Assert.True(PlayPartUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.Equal(EditorReason.Damaged, editor.Notice);
        Assert.Null(editor.Parts);
        ServerHulls.Info((int)(ship & 0xFFFF)).DamageTick = long.MinValue;
        PartKey(GlfwKey.B);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.NotNull(editor.Parts);
        editor.Reset();
        Assert.Null(editor.Parts);
    }

    [Fact]
    public void AShipOfPartsThatLostABranchIsRepairedByTheWorkshopsRepairButton()
    {
        var drone = UseDrone();
        _drawOver = DrawPartBuild;
        OpenNewShipDialog();
        PartClick(_newShip.PartsButton);
        PartFrame();
        Type("Heron");
        PartKey(GlfwKey.Enter);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{_newShip.Stage} {_world.Editor.Stage}");
        var editor = _world.Editor;
        var w = _world.Workshop!;
        PartFrame();
        var catalog = editor.Parts!.Catalog;
        Assert.True(PartBytes.TryJson(catalog, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "content", "parts", "skiff.json")), out var skiff, out var error), error);
        Assert.True(w.Load(skiff!, saved: false));
        var count = w.Draft.Count;
        Tick((int)(_snapshot.Content.Editor.CommitSeconds + 1) * TickLoop.SimulationHz);
        PartFrame();
        PartClick(_partLink.ApplyButton);
        Assert.True(PlayPartUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.True(PlayPartUntil(() => !_snapshot.OwnIsDrone && _snapshot.Hulls[_snapshot.OwnHull].Id != drone), "the player should fly the launched ship");
        var ship = _snapshot.Hulls[_snapshot.OwnHull].Id;
        var slot = (int)(ship & 0xFFFF);
        var design = _snapshot.Content.Designs[_snapshot.Hulls[_snapshot.OwnHull].Design];

        // The tank is hit away on the server, as a strike would take it. The engine hung on it: both are gone from
        // the ship, and the engine drifts beside it as a wreck.
        const int tank = 6;
        Assert.Equal(tank, design.Parts!.Parts[tank + 1].Parent);
        var hulls = ServerHulls;
        var before = hulls.Count;
        Assert.True(hulls.BlockStates.Hit(hulls.Info(slot).BlockState, tank, float.MaxValue));
        Assert.True(PlayPartUntil(() => BlockSet.Count(hulls.Blocks(slot)) == count - 2), "the branch should have left the ship");
        Assert.Equal(before + 1, hulls.Count);
        hulls.Info(slot).DamageTick = long.MinValue;
        Tick((int)(_snapshot.Content.Editor.CommitSeconds + 1) * TickLoop.SimulationHz);

        // The editor key opens the workshop on the damaged ship. Its bar offers Repair where Apply was, and says why.
        PartKey(GlfwKey.B);
        Assert.True(PlayPartUntil(() => _world.Workshop is { Shown: true, Bound: true }), $"{editor.Stage} {_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        PartFrame();
        Assert.True(editor.Damaged);
        Assert.True(editor.CanRepairParts);
        Assert.True(editor.Server.DebugFill);
        Assert.False(editor.CanFillParts);
        Assert.False(editor.FillParts(Bridge));
        Assert.Equal(count, w.Draft.Count);
        Assert.True(_partLink.ApplyButton.Width > 0);

        // A repair would discard this draft. Refuse it before any request leaves the workshop.
        Assert.True(PartRules.TryCreate(catalog, skiff!.Parts[..^1], out var shorter, out _));
        Assert.True(w.Load(shorter!, saved: false));
        Assert.False(PartBuildLink.Repair(editor, w, Bridge));
        Assert.Contains("undo your changes", w.Feedback);
        Assert.True(editor.CanRepairParts);
        Assert.True(w.Load(skiff!, saved: false));
        PartFrame();

        // A click on it, by the pointer: the server rebuilds the ship by its own design, and the player flies it whole.
        PartClick(_partLink.ApplyButton);
        Assert.True(PlayPartUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason} {w.Feedback}");
        Assert.True(PlayPartUntil(() => !_snapshot.OwnIsDrone && HullIndex(ship) < 0 && _snapshot.Hulls[_snapshot.OwnHull].Id != ship), "the player should fly the repaired ship");
        var repaired = (int)(_snapshot.Hulls[_snapshot.OwnHull].Id & 0xFFFF);
        Assert.Same(design, _snapshot.Content.Designs[_snapshot.Hulls[_snapshot.OwnHull].Design]);
        Assert.Equal(count, BlockSet.Count(hulls.Blocks(repaired)));
        Assert.False(design.NeedsRepair(hulls.Revision(repaired), hulls.State(repaired).Hull));
        Assert.False(w.Shown);
    }

    [Fact]
    public void CancellingTheEditOfABuiltShipLeavesItAsMadeAndPutsThePlayerInIt()
    {
        var drone = UseDrone();
        OpenNewShipDialog();
        Type("Scout");
        PressKey(GlfwKey.Enter);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown));
        var editor = _world.Editor;
        var created = editor.Hull;
        var design = _snapshot.Hulls[HullIndex(created)].Design;

        // The editor key cancels, as every edit; the ship stays exactly as it was made, and the player flies it.
        PressKey(GlfwKey.B);
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.True(PlayDroneUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id == created), "the player should fly the ship they cancelled");
        Assert.True(HullIndex(created) >= 0);
        Assert.Equal(design, _snapshot.Hulls[_snapshot.OwnHull].Design);
        Assert.Equal(1, BlockSet.Count(_snapshot.Hulls[_snapshot.OwnHull].Blocks.Span));
        Assert.True(HullIndex(drone) < 0);
        Assert.False(_snapshot.OwnIsDrone);
        Assert.Equal(FollowRefusal.None, editor.FollowNotice);
        Assert.Null(editor.Draft);
    }

    [Fact]
    public void ABuiltShipThatIsNotThereWhenTheEditorClosesIsGivenUpAfterAWhileWithTheReasonAndTheDroneKeepsFlying()
    {
        var drone = UseDrone();
        OpenNewShipDialog();
        Type("Scout");
        PressKey(GlfwKey.Enter);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown));
        var editor = _world.Editor;
        var created = editor.Hull;

        // The snapshot stops naming the ship, as one that was lost would: nothing is asked of the server.
        var at = HullIndex(created);
        var kept = _snapshot.HullCount;
        Assert.Equal(kept - 1, at);
        editor.Cancel(Bridge);
        _snapshot.HullCount = at;
        Bridge.ConsumeControlRequest(out _);
        for (var i = 0; i < 60 * (int)ShipEditor.FollowTimeout - 30; i++)
            DroneFrame();
        Assert.Equal(created, editor.FollowHull);
        Assert.False(Bridge.ConsumeControlRequest(out _));
        for (var i = 0; i < 60; i++)
            DroneFrame();
        Assert.Equal(0u, editor.FollowHull);
        Assert.Equal(FollowRefusal.Missing, editor.FollowNotice);
        Assert.False(Bridge.ConsumeControlRequest(out _));
        Assert.Equal(drone, _snapshot.Hulls[_snapshot.OwnHull].Id);
    }

    [Fact]
    public void ARefusalFromTheServerIsShownInTheDialogAndAnotherNameBuilds()
    {
        UseDrone();
        var other = Enumerable.Range(0, _snapshot.HullCount).Select(i => _snapshot.Hulls[i]).First(h => !h.IsOwn && h.Owner == _snapshot.PlayerId);
        var name = _snapshot.Content.Designs[other.Design].Name;
        OpenNewShipDialog();
        Type(name.ToLowerInvariant());
        PressKey(GlfwKey.Enter);
        Assert.True(PlayDroneUntil(() => _newShip.Stage == NewShipStage.Naming && _newShip.Refusal != EditorReason.None), $"{_newShip.Stage}");
        Assert.Equal(EditorReason.DuplicateName, _newShip.Refusal);
        Assert.Equal(NewShipStatus.Refused, _snapshot.NewShip.Status);
        Assert.Contains("already", Encoding.UTF8.GetString(NewShipPanel.Reason(EditorReason.DuplicateName)));
        // The dialog is still there with the name as typed; another name builds.
        Assert.True(_newShip.Open);
        Type("2");
        PressKey(GlfwKey.Enter);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown), $"{_newShip.Stage} {_snapshot.NewShip.Status}/{_snapshot.NewShip.Reason}");
        Assert.Equal(name.ToLowerInvariant() + "2", _world.Editor.Source!.Name);
    }

    [Fact]
    public void ATooLongNameIsRefusedBeforeTheServerIsAskedAndAnEditedNameBuilds()
    {
        UseDrone();
        OpenNewShipDialog();
        var serial = _snapshot.NewShip.Serial;
        Type(new string('a', 33));
        Assert.Equal(NameProblem.TooLong, NewShipDialog.Check(_newShipName.ToString()));
        PressKey(GlfwKey.Enter);
        DroneFrame();
        Assert.Equal(NewShipStage.Naming, _newShip.Stage);
        Assert.Equal(serial, _snapshot.NewShip.Serial);
        Assert.Equal(NewShipStatus.None, _snapshot.NewShip.Status);
        // One Backspace later it is a good name.
        DroneFrame(() => ImGui.GetIO().AddKeyEvent(ImGuiKey.Backspace, true));
        DroneFrame(() => ImGui.GetIO().AddKeyEvent(ImGuiKey.Backspace, false));
        Assert.Equal(NameProblem.None, NewShipDialog.Check(_newShipName.ToString()));
        PressKey(GlfwKey.Enter);
        Assert.True(PlayDroneUntil(() => _world.Editor.Shown), $"{_newShip.Stage} {_snapshot.NewShip.Status}/{_snapshot.NewShip.Reason}");
        Assert.Equal(new string('a', 32), _world.Editor.Source!.Name);
    }

    [Fact]
    public void APressOnTheDialogNeverReachesTheWorldAndFlightKeysAreNotRead()
    {
        UseDrone();
        OpenNewShipDialog();
        var panel = NewShipDialog.Panel(Screen, 1f);
        var middle = new float2((panel.Left + panel.Right) * 0.5f, (panel.Top + panel.Bottom) * 0.5f);
        DroneFrame(() => Move(middle));
        DroneFrame();
        Assert.True(_router.PointerOverInterface);
        Bridge.Consume(out _, out _);
        DroneFrame(() => Key(GlfwKey.W, true));
        DroneFrame();
        Assert.Equal(0f, Sent().Forward);
        // The same key flies the drone once the dialog is closed: Escape closes the tip, then the dialog.
        PressKey(GlfwKey.Escape);
        PressKey(GlfwKey.Escape);
        Assert.False(_newShip.Open);
        DroneFrame(() => Key(GlfwKey.W, true));
        DroneFrame();
        Assert.True(Sent().Forward > 0);
    }

    private int DraftBlocks => _world.Editor.Draft!.Boxes.Length;

    /// <summary>One frame with keys pressed together in one poll, then let go in the next.</summary>
    private void Chord(params GlfwKey[] keys)
    {
        EditorFrame(() =>
        {
            foreach (var key in keys)
                Key(key, true);
        });
        EditorFrame(() =>
        {
            foreach (var key in keys)
                Key(key, false);
        });
    }

    /// <summary>
    /// Moves the pointer over the ship, a frame per step, until the editor shows what <paramref name="found"/> wants
    /// there; false when no point near the ship does.
    /// </summary>
    private bool PointWhere(Func<ShipEditor, bool> found, out float2 at)
    {
        var middle = HullOnScreen();
        for (var ring = 0; ring <= 12; ring++)
        {
            for (var step = 0; step < Math.Max(1, ring * 8); step++)
            {
                var angle = step * MathF.Tau / Math.Max(1, ring * 8);
                at = middle + new float2(MathF.Cos(angle), MathF.Sin(angle)) * (ring * 14f);
                var point = at;
                EditorFrame(() => Move(point));
                if (found(_world.Editor))
                    return true;
            }
        }

        at = default;
        return false;
    }

    /// <summary>Opens the editor and selects two blocks with the middle button, the second with Shift; returns both.</summary>
    private (int First, int Second, float2 SecondAt) SelectTwoWithTheMiddleButton()
    {
        var editor = _world.Editor;
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasHover);
        var first = editor.Hover.Block;
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        Assert.Equal([first], editor.Selection.ToArray());
        Assert.True(PointWhere(e => e.HasHover && e.Hover.Block != first, out var at));
        var second = editor.Hover.Block;
        EditorFrame(() =>
        {
            Key(GlfwKey.LeftShift, true);
            Click(GlfwMouseButton.Middle);
        });
        EditorFrame(() => Key(GlfwKey.LeftShift, false));
        Assert.Equal([first, second], editor.Selection.ToArray());
        return (first, second, at);
    }

    [Fact]
    public void APartDraggedFromItsCardIsPlacedOnTheShipAndNothingElseOnAPanelReachesTheShip()
    {
        OpenEditor();
        var editor = _world.Editor;
        var types = _snapshot.Content.Blocks.Types;
        _palettePart = types.ToList().FindIndex(t => t.Id == "nitrogenTank");
        Assert.NotEqual(editor.Part, _palettePart);
        _paletteShown = true;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        var hull = HullOnScreen();

        // Held on the card and dragged out over the ship: the card's part follows the pointer, nothing is placed yet.
        EditorFrame(() => Move(OverCard));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(OverCard + new float2(20, 0)));
        Assert.Equal(EditorCarry.Part, editor.Carry);
        Assert.Equal(_palettePart, editor.Part);
        EditorFrame(() => Move(hull));
        EditorFrame();
        Assert.True(_router.PointerOverInterface, "the part list still holds the press");
        Assert.True(editor.HasGhost);
        Assert.Equal(DraftEdit.Done, editor.GhostCheck);
        Assert.Equal(blocks, DraftBlocks);

        // Let go over the ship: placed without selecting it, and nothing is carried any more.
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Same(types[_palettePart], editor.Draft!.Boxes[blocks].Type);
        Assert.Empty(editor.Selection.ToArray());
        Assert.Equal(EditorCarry.None, editor.Carry);

        // Dragged out and back onto a panel: let go there, nothing is placed and the panel is not clicked.
        EditorFrame(() => Move(OverCard));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(OverCard + new float2(20, 0)));
        EditorFrame(() => Move(hull));
        Assert.True(editor.HasGhost);
        EditorFrame(() => Move(OverButton));
        EditorFrame();
        Assert.False(editor.HasGhost);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.Equal(0, _buttonClicks);

        // A press that begins on any other panel never reaches the ship, wherever it is let go.
        EditorFrame(() => Move(OverButton));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(hull));
        EditorFrame();
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.False(editor.HasGhost);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);

        // And a drag let go with Escape first leaves the edit open with nothing changed.
        EditorFrame(() => Move(OverCard));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(OverCard + new float2(20, 0)));
        EditorFrame(() => Move(hull));
        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.True(editor.Shown);
        EditorFrame(() => Key(GlfwKey.Escape, false));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(blocks + 1, DraftBlocks);
    }

    [Fact]
    public void ClosingDuringAPartDragAllowsTheFirstDragAfterReopening()
    {
        OpenEditor();
        var editor = _world.Editor;
        _paletteShown = true;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        EditorFrame(() => Move(OverCard));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(OverCard + new float2(20, 0)));
        Assert.Equal(EditorCarry.Part, editor.Carry);

        EditorFrame(() => Key(GlfwKey.B, true));
        Assert.Equal(EditorStage.Closed, editor.Stage);
        // The card is gone when the mouse is released, so its deactivation cannot reset the press.
        _paletteShown = false;
        EditorFrame(() => Key(GlfwKey.B, false));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Tick(3);
        OpenEditor();
        _paletteShown = true;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        EditorFrame(() => Move(OverCard));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(OverCard + new float2(20, 0)));
        Assert.Equal(EditorCarry.Part, editor.Carry);
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame();
        Assert.True(editor.HasGhost);
        Assert.Equal(DraftEdit.Done, editor.GhostCheck);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(blocks + 1, DraftBlocks);
    }

    [Fact]
    public void AClickedCardSearchOrShapeGivesTheWorldBackSoTheGhostFollowsAndTheFirstClickPlacesOnce()
    {
        // As the game sets the interface up: keyboard navigation claims the keyboard for a focused window.
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard | ImGuiConfigFlags.NavEnableGamepad;
        ImGui.GetIO().ConfigNavCursorVisibleAuto = true;
        OpenEditor();
        var editor = _world.Editor;
        var types = _snapshot.Content.Blocks.Types;
        _palettePart = types.ToList().FindIndex(t => t.Id == "nitrogenTank");
        Assert.NotEqual(editor.Part, _palettePart);
        _paletteShown = true;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;

        // Click a card and let go: the part is chosen, nothing is carried or placed, and the keyboard is the world's.
        EditorFrame(() => Move(OverCard));
        EditorFrame();
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(_palettePart, editor.Part);
        Assert.True(editor.Placing);
        Assert.Equal(EditorCarry.None, editor.Carry);
        // Dear ImGui decides who has the keyboard before it reads navigation, so the frame after the release still
        // reports it claimed; the one after that, it is the world's.
        EditorFrame();
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.Equal(blocks, DraftBlocks);

        // Straight on to the ship, with no click between: the ghost follows the pointer, and the first click places
        // the part there, once.
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done, out _));
        var drawn = (editor.GhostAt, editor.PartSize, editor.PartShape);
        EditorFrame(() => Click());
        EditorFrame();
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Same(types[_palettePart], editor.Draft!.Boxes[^1].Type);
        Assert.Equal(drawn, (editor.Draft.Boxes[^1].At, editor.Draft.Boxes[^1].Size, editor.Draft.Boxes[^1].Shape));
        blocks++;

        // The search keeps the keyboard while it is typed in: the world takes nothing, not even the pointer's hover.
        EditorFrame(() => Move(OverSearch));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.True(ImGui.GetIO().WantTextInput);
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame();
        Assert.False(editor.HasGhost);
        Assert.True(ImGui.GetIO().WantTextInput);

        // Choosing a card from there ends the typing and gives the world back, as above.
        EditorFrame(() => Move(OverCard));
        EditorFrame();
        EditorFrame(() => Click());
        EditorFrame();
        EditorFrame();
        Assert.False(ImGui.GetIO().WantTextInput);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done, out _));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        blocks++;

        // A shape button of the list does the same.
        EditorFrame(() => Move(OverShapeBox));
        EditorFrame();
        editor.SetPartShape(BlockShape.WedgeXPlusPlus);
        EditorFrame(() => Click());
        EditorFrame();
        EditorFrame();
        Assert.Equal(BlockShape.Box, editor.PartShape);
        Assert.False(ImGui.GetIO().WantCaptureKeyboard);
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done, out _));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        blocks++;

        // A press on the card held and let go over the card, then over the ship: no drag, nothing placed by it.
        EditorFrame(() => Move(OverCard));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(OverCard + new float2(2, 0)));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame();
        EditorFrame();
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.Equal(blocks, DraftBlocks);
    }

    [Fact]
    public void AMiddleClickSelectsWhilePlacingShiftAddsOrRemovesAndAMiddleDragPansWithoutSelecting()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        Assert.True(editor.Placing);

        var (first, second, secondAt) = SelectTwoWithTheMiddleButton();
        Assert.True(editor.Placing, "selecting never stops placing");
        Assert.Equal(blocks, DraftBlocks);
        Assert.Equal(second, editor.Selected);

        // Shift and the middle button again on a selected block takes it out.
        EditorFrame(() => Move(secondAt));
        EditorFrame(() =>
        {
            Key(GlfwKey.LeftShift, true);
            Click(GlfwMouseButton.Middle);
        });
        EditorFrame(() => Key(GlfwKey.LeftShift, false));
        Assert.Equal([first], editor.Selection.ToArray());

        // A middle drag pans the camera and selects nothing.
        var focus = _world.EditorFocus;
        var start = HullOnScreen();
        EditorFrame(() => Move(start));
        EditorFrame(() => Button(GlfwMouseButton.Middle, true));
        EditorFrame(() => Move(start + new float2(60, 0)));
        EditorFrame(() => Move(start + new float2(140, 30)));
        EditorFrame(() => Button(GlfwMouseButton.Middle, false));
        Assert.True((_world.EditorFocus - focus).Length() > 0.1f, $"panned {(_world.EditorFocus - focus).Length()}");
        Assert.Equal([first], editor.Selection.ToArray());

        // A middle click on empty space clears the selection; with Shift it changes nothing.
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() =>
        {
            Key(GlfwKey.LeftShift, true);
            Click(GlfwMouseButton.Middle);
        });
        EditorFrame(() => Key(GlfwKey.LeftShift, false));
        Assert.Equal([first], editor.Selection.ToArray());
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        Assert.Empty(editor.Selection.ToArray());
        Assert.Equal(blocks, DraftBlocks);
    }

    /// <summary>Every draft block's centre on screen, by block index; a block behind the camera is missing.</summary>
    private Dictionary<int, float2> BlockCentresOnScreen()
    {
        var found = new Dictionary<int, float2>();
        var boxes = _world.Editor.Draft!.Boxes;
        for (var i = 0; i < boxes.Length; i++)
            if (_world.Project(_world.EditorPoint(EditorGeometry.Middle(boxes[i])), out var at))
                found[i] = at;
        return found;
    }

    /// <summary>A rectangle about the hull's middle that holds some of the blocks' centres but not all, and the indices inside it.</summary>
    private (float2 Min, float2 Max, int[] Inside) BoxAboutTheMiddle()
    {
        var centres = BlockCentresOnScreen();
        var middle = HullOnScreen();
        for (var half = 6f; half < 600f; half += 6f)
        {
            var min = middle - new float2(half, half);
            var max = middle + new float2(half, half);
            var inside = centres.Where(c => BoxSelect.Contains(min, max, c.Value)).Select(c => c.Key).Order().ToArray();
            if (inside.Length >= 2 && inside.Length < centres.Count)
                return (min, max, inside);
        }

        Assert.Fail("no rectangle holds some blocks and not all");
        return default;
    }

    private void DragBox(float2 from, float2 to, Action? whileDragging = null)
    {
        EditorFrame(() => Move(from));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move((from + to) * 0.5f));
        EditorFrame(() => Move(to));
        whileDragging?.Invoke();
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame();
    }

    [Fact]
    public void ABoxDragSelectsEveryBlockWhoseCentreIsInsideShiftAddsAltRemovesAndPlainDragsWhilePlacingDoNothing()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        var (min, max, inside) = BoxAboutTheMiddle();
        var outside = Enumerable.Range(0, blocks).First(i => !inside.Contains(i) && BlockCentresOnScreen().ContainsKey(i));

        // While placing, a plain drag does nothing at all, and with Ctrl held it draws the box and selects.
        Assert.True(editor.Placing);
        DragBox(min, max);
        Assert.Empty(editor.Selection.ToArray());
        Assert.Equal(blocks, DraftBlocks);
        DragBox(min, max, () =>
        {
            Assert.False(_world.EditorBoxSelecting);
        });
        EditorFrame(() => Key(GlfwKey.LeftControl, true));
        DragBox(min, max, () => Assert.True(_world.EditorBoxSelecting));
        EditorFrame(() => Key(GlfwKey.LeftControl, false));
        Assert.Equal(inside, editor.Selection.ToArray().Order().ToArray());
        Assert.True(editor.Placing, "a box select never stops placing");
        Assert.Equal(blocks, DraftBlocks);
        Assert.False(_world.EditorBoxSelecting);

        // In the select tool a plain drag replaces the selection, whatever it was.
        editor.StopPlacing();
        editor.Select(outside, false);
        DragBox(min, max);
        Assert.Equal(inside, editor.Selection.ToArray().Order().ToArray());

        // Shift adds to it; Alt takes the blocks inside out of it.
        editor.Select(outside, false);
        EditorFrame(() => Key(GlfwKey.LeftShift, true));
        DragBox(min, max);
        EditorFrame(() => Key(GlfwKey.LeftShift, false));
        Assert.Equal(inside.Append(outside).Order().ToArray(), editor.Selection.ToArray().Order().ToArray());
        EditorFrame(() => Key(GlfwKey.LeftAlt, true));
        DragBox(min, max);
        EditorFrame(() => Key(GlfwKey.LeftAlt, false));
        Assert.Equal([outside], editor.Selection.ToArray());

        // A box with nothing in it clears the selection, as a click on empty space does.
        DragBox(EmptySpace, EmptySpace + new float2(30, 30));
        Assert.Empty(editor.Selection.ToArray());
        Assert.Equal(blocks, DraftBlocks);
    }

    [Fact]
    public void ABoxSelectSelectsBlocksOnlyAndAPressBegunOnAPanelNeverStartsOne()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var boxes = editor.Draft!.Boxes;
        var (min, max, inside) = BoxAboutTheMiddle();
        editor.StopPlacing();

        // A mounted part that was selected is not kept by a box: only blocks are box selected.
        var thruster = _snapshot.Content.Blocks.Types.ToList().FindIndex(t => t.Mount is not null);
        if (thruster >= 0 && editor.Draft.Mounts.Length > 0)
            editor.SelectMount(0, false);
        DragBox(min, max);
        Assert.Equal(inside, editor.Selection.ToArray().Order().ToArray());
        Assert.Empty(editor.MountSelection.ToArray());

        // A press on a panel, held and dragged over the ship, selects nothing and draws no box.
        editor.SelectMount(0, false);
        editor.ClearSelection();
        _paletteShown = true;
        for (var i = 0; i < 3; i++)
            EditorFrame();
        DragBox(OverSearch, HullOnScreen(), () => Assert.False(_world.EditorBoxSelecting));
        Assert.Empty(editor.Selection.ToArray());
        Assert.Equal(boxes.Length, DraftBlocks);
    }

    [Fact]
    public void CtrlASelectsEveryBlockAndWithShiftEveryBlockOfTheSelectedOnesTypeAsDoesADoubleClick()
    {
        OpenEditor();
        var editor = _world.Editor;
        var hull = _snapshot.Content.Blocks.Get("hull");
        Assert.Equal(DraftEdit.Done, editor.Draft!.Add(new GridSize(0, 2, 0), new GridSize(1, 1, 1), hull));
        Assert.Equal(DraftEdit.Done, editor.Draft.Add(new GridSize(0, 3, 0), new GridSize(1, 1, 1), hull));
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var boxes = editor.Draft.Boxes.ToArray();
        editor.StopPlacing();

        EditorFrame(() =>
        {
            Key(GlfwKey.LeftControl, true);
            Key(GlfwKey.A, true);
        });
        EditorFrame(() =>
        {
            Key(GlfwKey.A, false);
            Key(GlfwKey.LeftControl, false);
        });
        Assert.Equal(Enumerable.Range(0, boxes.Length).ToArray(), editor.Selection.ToArray().Order().ToArray());

        var same = Enumerable.Range(0, boxes.Length).Where(i => boxes[i].Type == hull).ToArray();
        Assert.InRange(same.Length, 2, boxes.Length - 1);
        var one = same[0];
        editor.Select(one, false);
        EditorFrame(() =>
        {
            Key(GlfwKey.LeftControl, true);
            Key(GlfwKey.LeftShift, true);
            Key(GlfwKey.A, true);
        });
        EditorFrame(() =>
        {
            Key(GlfwKey.A, false);
            Key(GlfwKey.LeftShift, false);
            Key(GlfwKey.LeftControl, false);
        });
        Assert.Equal(same, editor.Selection.ToArray().Order().ToArray());
        Assert.Equal(one, editor.Selected);
        Assert.Equal(boxes, editor.Draft.Boxes.ToArray());

        // A double click on a block selects its type, where a single click selects just the block.
        editor.ClearSelection();
        Assert.True(PointWhere(e => e.HasHover && (uint)e.Hover.Block < (uint)boxes.Length && boxes[e.Hover.Block].Type == hull && (uint)e.Hover.Mount >= (uint)e.Draft!.Mounts.Length, out _));
        var type = boxes[editor.Hover.Block].Type;
        var block = editor.Hover.Block;
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal([block], editor.Selection.ToArray());
        for (var i = 0; i < 40; i++)
            EditorFrame();
        EditorFrame(() => Click());
        EditorFrame(() => Click());
        var expected = Enumerable.Range(0, boxes.Length).Where(i => boxes[i].Type == type).ToArray();
        Assert.True(expected.Length > 1, "the hovered block's type has more than one block");
        Assert.Equal(expected, editor.Selection.ToArray().Order().ToArray());
        Assert.Equal(block, editor.Selected);
    }

    [Fact]
    public void AThrusterIsMountedOnTheFaceUnderThePointerAndIsSelectedDeletedUndoneAndGoesWithItsBlock()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var draft = editor.Draft!;
        var blocks = DraftBlocks;
        var mounts = draft.Mounts.Length;
        var types = _snapshot.Content.Blocks.Types;
        editor.ChoosePart(types.ToList().FindIndex(t => t.Id == "coldGasThruster"));
        Assert.True(editor.PartIsMount);

        // Over the ship: no block's ghost, only the thruster on the face under the pointer, on that face's grid.
        Assert.True(PointWhere(e => e.HasMountGhost && e.GhostCheck == DraftEdit.Done, out _));
        Assert.False(editor.HasGhost);
        var ghost = editor.GhostMount;
        Assert.Equal((editor.Hover.Block, (BlockFacing)editor.Hover.Side), (ghost.Parent, ghost.Face));
        Assert.InRange(ghost.U, 0, 6);
        Assert.InRange(ghost.V, 0, 6);
        Assert.Same(types[editor.Part], ghost.Type);

        // It has one size and points out of its face: neither S nor R takes hold of it.
        Assert.False(editor.BeginPartSizing());
        Assert.False(editor.BeginPartRotation());

        // A click mounts it and adds no block. The pointer has not moved, so the place is now taken.
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal((blocks, mounts + 1), (DraftBlocks, draft.Mounts.Length));
        Assert.Equal(ghost, draft.Mounts[^1]);
        EditorFrame();
        Assert.True(editor.HasMountGhost);
        Assert.Equal(mounts, editor.Hover.Mount);
        Assert.Equal(DraftEdit.Overlaps, editor.GhostCheck);
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(mounts + 1, draft.Mounts.Length);

        // A middle click on it selects the thruster and not its block; Delete takes it alone, and undo brings it back.
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        EditorFrame();
        Assert.Equal([mounts], editor.MountSelection.ToArray());
        Assert.Empty(editor.Selection.ToArray());
        Chord(GlfwKey.Delete);
        Assert.Equal((blocks, mounts), (DraftBlocks, draft.Mounts.Length));
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal((blocks, mounts + 1), (DraftBlocks, draft.Mounts.Length));
        Assert.Equal(ghost, draft.Mounts[^1]);
        Assert.Empty(editor.MountSelection.ToArray());

        // Copying a thruster picks it as the part to place: it has no place of its own to be pasted to.
        editor.StopPlacing();
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        EditorFrame();
        Assert.Equal([mounts], editor.MountSelection.ToArray());
        Chord(GlfwKey.LeftControl, GlfwKey.C);
        Assert.True(editor.Placing && editor.PartIsMount);
        Assert.Empty(editor.Clipboard.ToArray());

        // The block it sits on, deleted, takes everything mounted on it along; one undo brings all of it back.
        var carried = draft.Mounts.ToArray().Count(mount => mount.Parent == ghost.Parent);
        Assert.True(carried >= 1);
        editor.Select(ghost.Parent, false);
        Chord(GlfwKey.Delete);
        Assert.Equal((blocks - 1, mounts + 1 - carried), (DraftBlocks, draft.Mounts.Length));
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal((blocks, mounts + 1), (DraftBlocks, draft.Mounts.Length));
        Assert.Equal(ghost, draft.Mounts[^1]);

        // Copied with its block, it is pasted with it.
        editor.Select(ghost.Parent, false);
        Chord(GlfwKey.LeftControl, GlfwKey.C);
        Assert.Equal(1, editor.Clipboard.Length);
        Assert.Equal(carried, editor.ClipboardMounts.Length);
        Assert.All(editor.ClipboardMounts.ToArray(), mount => Assert.Equal(0, mount.Parent));
    }

    [Fact]
    public void TheSnapKeyStepsTheStepAndAHalfOrQuarterStepPlacesThePartBetweenCellsUnderThePointer()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var draft = editor.Draft!;
        var blocks = DraftBlocks;

        // The step of a cell: over the whole ship, which is built on whole cells, no ghost sits between two.
        Assert.Equal(GridPoint.PerCell, editor.SnapStep);
        Assert.False(PointWhere(e => e.HasGhost && !e.GhostAt.IsWhole, out _));

        // The key steps it on, a cell, a half, a quarter and round again; with Ctrl held it is not the snap key.
        Chord(GlfwKey.H);
        Assert.Equal(2, editor.SnapStep);
        Chord(GlfwKey.H);
        Assert.Equal(1, editor.SnapStep);
        Chord(GlfwKey.H);
        Assert.Equal(GridPoint.PerCell, editor.SnapStep);
        Chord(GlfwKey.LeftControl, GlfwKey.H);
        Assert.Equal(GridPoint.PerCell, editor.SnapStep);
        Chord(GlfwKey.H);
        Assert.Equal(2, editor.SnapStep);

        // At a half the ghost follows the pointer in half cells: somewhere over the ship it sits between cells and
        // fits. A click places it exactly there, a cell in size, and one undo takes it back.
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done && !e.GhostAt.IsWhole, out _), "a ghost half a cell over should show");
        var half = editor.GhostAt;
        Assert.Equal(0, (half.X4 | half.Y4 | half.Z4) & 1);
        Assert.Equal(DraftEdit.Done, draft.CanAdd(half, editor.PartSize, _snapshot.Content.Blocks.Types[editor.Part], editor.PartShape));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Equal(half, draft.Boxes[blocks].At);
        Assert.Equal(editor.PartSize, draft.Boxes[blocks].Size);

        // The draft with a block between cells passes the check a server makes of a received design.
        AwaitCheck();
        Assert.Equal(DraftCheck.Ready, editor.Check);
        Assert.True(editor.Latest.Ok, editor.Latest.Problem);
        Assert.Equal(half, editor.Latest.Design!.Boxes[blocks].At);
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal(blocks, DraftBlocks);

        // At a quarter a ghost can sit on an odd quarter of a cell.
        editor.SetSnapStep(1);
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done && ((e.GhostAt.X4 | e.GhostAt.Y4 | e.GhostAt.Z4) & 1) != 0, out _), "a ghost a quarter cell over should show");
        var quarter = editor.GhostAt;
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Equal(quarter, draft.Boxes[blocks].At);

        // Back at a cell, a part laid on the block that sits between cells lines up with that block, not the grid.
        editor.SetSnapStep(GridPoint.PerCell);
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done && e.Hover.Block == blocks, out _), "the new block should take a part on a face");
        var on = draft.Boxes[blocks];
        var side = editor.Hover.Side;
        for (var axis = 0; axis < 3; axis++)
            if (axis != side >> 1)
                Assert.Equal(0, (editor.GhostAt.Of(axis) - on.Low4(axis)) % GridPoint.PerCell);
        Assert.Equal((side & 1) == 0 ? on.High4(side >> 1) : on.Low4(side >> 1) - GridPoint.PerCell * EditorGeometry.Of(editor.PartSize, side >> 1), editor.GhostAt.Of(side >> 1));

        // Anything but a step there is leaves the step as it was.
        editor.SetSnapStep(3);
        Assert.Equal(GridPoint.PerCell, editor.SnapStep);
    }

    [Fact]
    public void MirrorShowsEveryCopyOfTheGhostPlacesAllOfThemAsOneUndoStepAndDeletesTheirMirrorsToo()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var draft = editor.Draft!;
        var blocks = DraftBlocks;

        // With no plane on, the ghost is alone.
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done, out _));
        Assert.Empty(editor.GhostCopies.ToArray());

        // Across x and z the ghost has up to three copies, each with its own answer, and no memory is taken.
        editor.SetMirror(MirrorAxes.X | MirrorAxes.Z);
        Assert.True(draft.TryMirrorFrame(out _, out _, out _));
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done && e.GhostCopies.Length > 1, out var at), "a copy of the ghost should show");
        Assert.Equal(editor.GhostAt, editor.GhostCopies[0].At);
        Assert.Equal(editor.GhostCopies.Length, editor.GhostCopyChecks.Length);
        var fits = editor.GhostCopyChecks.ToArray().Count(check => check == DraftEdit.Done);
        var skipped = editor.GhostCopies.Length - fits;

        // One click places the ghost and every copy that fits, and one undo takes them all back.
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(blocks + fits, DraftBlocks);
        Assert.Equal(skipped, editor.MirrorSkipped);
        Assert.Equal(skipped > 0, editor.MirrorSkippedAt > float.NegativeInfinity);
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal(blocks, DraftBlocks);
        Chord(GlfwKey.LeftControl, GlfwKey.Y);
        Assert.Equal(blocks + fits, DraftBlocks);

        // Deleting one of them takes the ones that mirror it, and one undo brings them back. The block is the ghost's own.
        editor.Select(blocks, false);
        Assert.True(editor.CanDelete);
        Chord(GlfwKey.Delete);
        Assert.Equal(blocks, DraftBlocks);
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal(blocks + fits, DraftBlocks);

        // A copy with another block in its place is left out, and the notice says how many in one post.
        editor.SetMirror(MirrorAxes.X);
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done && e.GhostCopies.Length > 1 && e.GhostCopyChecks[1] == DraftEdit.Done, out _));
        var taken = editor.GhostCopies[1];
        Assert.Equal(DraftEdit.Done, draft.Add(taken.At, taken.Size, taken.Type));
        var board = new NoticeBoard(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"), _actions));
        var tracker = new EditorNoticeTracker();
        tracker.Update(board, editor, static (_, _, _) => default);
        var before = DraftBlocks;
        EditorFrame(() => Click());
        EditorFrame();
        Assert.Equal(before + 1, DraftBlocks);
        Assert.Equal(1, editor.MirrorSkipped);
        tracker.Update(board, editor, static (_, _, _) => default);
        tracker.Update(board, editor, static (_, _, _) => default);
        var kinds = Enumerable.Range(0, board.Visible).Select(r => board.NoticeAt(r).Id).ToArray();
        Assert.Equal(1, kinds.Count(k => k == NoticeKinds.MirrorSkipped));

        // Turned off, a block is placed alone again.
        editor.SetMirror(MirrorAxes.None);
        Assert.Empty(editor.GhostCopies.ToArray());
    }

    [Fact]
    public void AGroupIsDeletedPastedAndMovedEachAsOneUndoAndADropOnAPanelChangesNothing()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var before = editor.Draft!.Boxes.ToArray();
        SelectTwoWithTheMiddleButton();

        // Copy, then delete both at once; one undo brings both back, and the selection does not name moved blocks.
        Chord(GlfwKey.LeftControl, GlfwKey.C);
        Assert.Equal(2, editor.Clipboard.Length);
        Chord(GlfwKey.Delete);
        Assert.Equal(before.Length - 2, DraftBlocks);
        Assert.Empty(editor.Selection.ToArray());
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal(before, editor.Draft!.Boxes.ToArray());
        Assert.Empty(editor.Selection.ToArray());

        // Paste: the copies follow the pointer, snapped to the face under it, and a click where they fit places both.
        Chord(GlfwKey.LeftControl, GlfwKey.V);
        Assert.Equal(EditorCarry.Paste, editor.Carry);
        Assert.Equal(before.Length, DraftBlocks);
        Assert.True(PointWhere(e => e.HasCarryGhost && e.CarryCheck == DraftEdit.Done, out _));
        Assert.Equal(before.Length, DraftBlocks);
        EditorFrame(() => Click());
        Assert.Equal(before.Length + 2, DraftBlocks);
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.Empty(editor.Selection.ToArray());
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal(before, editor.Draft!.Boxes.ToArray());

        // Move: a left drag from a selected block carries it; let go over a panel, nothing changes.
        EditorFrame(() => Move(HullOnScreen()));
        var held = editor.Hover.Block;
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        var version = editor.Draft!.Version;
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(HullOnScreen() + new float2(12, 0)));
        Assert.Equal(EditorCarry.Move, editor.Carry);
        EditorFrame(() => Move(OverButton));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.Equal(version, editor.Draft!.Version);
        Assert.Equal(0, _buttonClicks);

        // Let go where it fits, it moves there; its index and the selection stay, and one undo puts it back.
        EditorFrame(() => Move(HullOnScreen()));
        Assert.Equal(held, editor.Hover.Block);
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Move(HullOnScreen() + new float2(12, 0)));
        Assert.True(PointWhere(e => e.HasCarryGhost && e.CarryCheck == DraftEdit.Done, out _));
        var by = editor.CarryBy;
        Assert.Equal(before, editor.Draft!.Boxes.ToArray());
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        var moved = editor.Draft!.Boxes.ToArray();
        Assert.Equal(before.Length, moved.Length);
        Assert.Equal(before[held] with { At = before[held].At + by }, moved[held]);
        Assert.Equal([held], editor.Selection.ToArray());
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        Assert.Equal(before, editor.Draft!.Boxes.ToArray());
    }

    [Fact]
    public void AWedgeIsChosenTurnedPlacedCopiedPastedAndAppliedInItsShapeThroughTheServer()
    {
        OpenEditor();
        var editor = _world.Editor;
        var old = _snapshot.Hulls[_snapshot.OwnHull].Id;
        var designs = _snapshot.Content.Designs.Length;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;

        // Choose a wedge, two cells long on x, and turn it a quarter about z: its slope turns and its size swaps.
        editor.SetPartSize(0, 2);
        editor.SetPartShape(BlockShape.WedgeXPlusPlus);
        editor.RotatePart(2);
        var shape = BlockShapes.Rotate(BlockShape.WedgeXPlusPlus, 2);
        Assert.Equal(shape, editor.PartShape);
        Assert.Equal(new GridSize(1, 2, 1), editor.PartSize);

        // Placed with a click where its ghost fits: the draft has it in that shape and size, unselected.
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done, out _));
        EditorFrame(() => Click());
        Assert.Equal(blocks + 1, DraftBlocks);
        var placed = editor.Draft!.Boxes[^1];
        Assert.Equal((shape, new GridSize(1, 2, 1)), (placed.Shape, placed.Size));
        Assert.Empty(editor.Selection.ToArray());

        // Explicitly select the placed block before turning it; placement itself leaves it unselected.
        editor.Select(blocks, false);
        // A turn of the placed block, where it fits, is one undo; the wedge's slope turns with it.
        var rotated = false;
        for (var axis = 0; axis < 3; axis++)
        {
            if (editor.CanRotateSelected(axis) != DraftEdit.Done)
                continue;
            editor.RotateSelected(axis);
            Assert.Equal(BlockShapes.Rotate(shape, axis), editor.Draft!.Boxes[blocks].Shape);
            editor.Undo();
            Assert.Equal(placed, editor.Draft!.Boxes[blocks]);
            editor.Select(blocks, false);
            rotated = true;
            break;
        }
        Assert.True(rotated, "the placed wedge must have room for at least one tested rotation");

        // Copied and pasted, the copy keeps the shape.
        Chord(GlfwKey.LeftControl, GlfwKey.C);
        Assert.Equal(shape, editor.Clipboard[0].Shape);
        Chord(GlfwKey.LeftControl, GlfwKey.V);
        Assert.Equal(EditorCarry.Paste, editor.Carry);
        Assert.True(PointWhere(e => e.HasCarryGhost && e.CarryCheck == DraftEdit.Done, out _));
        EditorFrame(() => Click());
        Assert.Equal(blocks + 2, DraftBlocks);
        Assert.Equal((shape, placed.Size), (editor.Draft!.Boxes[^1].Shape, editor.Draft!.Boxes[^1].Size));

        // Checked as the server checks it and applied: the new ship has both wedges.
        AwaitCheck();

        Assert.Equal(DraftCheck.Ready, editor.Check);
        Assert.True(editor.Apply(Bridge));
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.True(editor.NoticeApplied, $"{editor.Notice}");
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id != old));
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        Assert.Equal(designs, own.Design);
        var design = _snapshot.Content.Designs[own.Design];
        var wedges = 0;
        foreach (var box in design.Boxes)
            wedges += box.Shape == shape ? 1 : 0;
        Assert.Equal(2, wedges);
        Assert.Equal(design.BlockCount, BlockSet.Count(own.Blocks.Span));
    }

    [Fact]
    public void ALoadedDesignReplacesTheDraftAsOneUndoStepAndOnlyOneOfTheShipsBlockSizeLoads()
    {
        OpenEditor();
        var editor = _world.Editor;
        var draft = editor.Draft!;
        var content = editor.Content!;
        var board = new NoticeBoard(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"), _actions));
        var folder = Path.Combine(Path.GetTempPath(), "prospect-load-" + Guid.NewGuid().ToString("N"));
        try
        {
            var shelf = new Prospect.Client.Designs.DesignShelf(new Prospect.Client.Designs.DesignStore(folder, content));
            var dialog = new DesignDialog();
            var original = draft.Boxes.ToArray();
            var originalMounts = draft.Mounts.ToArray();

            void Pump(Func<bool> until)
            {
                for (var i = 0; i < 2000 && !until(); i++)
                {
                    dialog.Update(shelf, editor, board);
                    Thread.Sleep(2);
                }

                Assert.True(until(), $"{dialog.Stage}");
            }

            // Save a ship with one block more, through the dialog, then take that block off the draft again.
            Assert.Equal(DraftEdit.Done, draft.Add(draft.Snap(0, 0, new GridSize(1, 1, 1)), new GridSize(1, 1, 1), content.Blocks.Get("hull")));
            var larger = draft.Boxes.ToArray();
            Assert.True(dialog.BeginSave(shelf, editor));
            Assert.True(dialog.Submit("Scout", shelf, editor, false));
            Assert.Equal(DesignStage.Saving, dialog.Stage);
            Pump(() => dialog.Stage == DesignStage.Closed);
            Assert.True(draft.Undo());

            // A second one on blocks of another size is saved by hand: listed, but it does not fit.
            Assert.Equal(Prospect.Client.Designs.DesignSaveStatus.Saved, shelf.Store!.Save("Odd blocks", draft.BlockSize * 2f, draft.Class, draft.Color, original, originalMounts, false).Status);
            File.WriteAllText(Path.Combine(folder, "broken.json"), "{ not json");

            Assert.True(dialog.BeginLoad(shelf, editor));
            Pump(() => shelf.Listed);
            Assert.Equal(3, shelf.Entries.Length);
            var scout = shelf.Entries.Single(e => e.File == "Scout.json");
            var odd = shelf.Entries.Single(e => e.File == "Odd blocks.json");
            var broken = shelf.Entries.Single(e => e.File == "broken.json");
            Assert.True(DesignDialog.Fits(scout, editor));
            Assert.False(DesignDialog.Fits(odd, editor));
            Assert.False(DesignDialog.Fits(broken, editor));
            Assert.False(dialog.Pick(odd, shelf, editor));
            Assert.False(dialog.Pick(broken, shelf, editor));
            Assert.Equal(DesignStage.Listing, dialog.Stage);

            // The pick is read on a worker, then asks before replacing; Escape asks nothing more and changes nothing.
            Assert.True(dialog.Pick(scout, shelf, editor));
            Pump(() => dialog.Stage == DesignStage.ConfirmReplace);
            Assert.Equal(original, draft.Boxes.ToArray());
            Assert.True(dialog.Back(shelf));
            Assert.Equal(DesignStage.Listing, dialog.Stage);
            Assert.Equal(original, draft.Boxes.ToArray());
            Assert.True(dialog.Pick(scout, shelf, editor));
            Pump(() => dialog.Stage == DesignStage.ConfirmReplace);

            // Replace is one step: the draft is the saved one, nothing is selected, the dialog is closed, and the ship is not touched.
            editor.Select(0, false);
            var hullBefore = _snapshot.Hulls[_snapshot.OwnHull].Id;
            Assert.True(dialog.Replace(shelf, editor, board));
            Assert.Equal(DesignStage.Closed, dialog.Stage);
            Assert.Equal(larger, draft.Boxes.ToArray());
            Assert.Empty(editor.Selection.ToArray());
            Assert.True(editor.Dirty);
            Assert.Equal(hullBefore, _snapshot.Hulls[_snapshot.OwnHull].Id);

            // Ctrl+Z, once, brings back the whole previous draft, and redo the loaded one.
            editor.Undo();
            Assert.Equal(original, draft.Boxes.ToArray());
            Assert.Equal(originalMounts, draft.Mounts.ToArray());
            Assert.False(editor.Dirty);
            editor.Redo();
            Assert.Equal(larger, draft.Boxes.ToArray());

            // The server still decides: the loaded draft goes through the usual check before Apply.
            Assert.True(draft.Export().Ok);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void MergingTwoBlocksIsOneUndoAndTheSelectionNeverNamesAShiftedBlock()
    {
        OpenEditor();
        var editor = _world.Editor;
        var draft = editor.Draft!;
        Assert.Equal(DraftEdit.Done, draft.Add(new GridSize(0, 2, 0), new GridSize(1, 1, 1), _snapshot.Content.Blocks.Get("hull")));
        Assert.Equal(DraftEdit.Done, draft.Add(new GridSize(0, 3, 0), new GridSize(1, 1, 1), _snapshot.Content.Blocks.Get("hull")));
        var boxes = draft.Boxes.ToArray();
        int first = -1, second = -1, other = -1;
        for (var i = 0; i < boxes.Length && first < 0; i++)
            for (var j = i + 1; j < boxes.Length && first < 0; j++)
                if (draft.CanMerge([i, j], out _) == DraftEdit.Done)
                    (first, second) = (i, j);
        Assert.True(first >= 0, "the pod has two blocks that make one box");
        for (var k = 0; k < boxes.Length && other < 0; k++)
            if (boxes[k].Type != boxes[first].Type)
                other = k;

        // Two types never merge, and the panel says so.
        editor.Select(first, false);
        editor.Select(other, true);
        editor.RefreshMerge();
        Assert.Equal(DraftEdit.MixedTypes, editor.MergeCheck);

        editor.Select(first, false);
        editor.Select(second, true);
        editor.RefreshMerge();
        Assert.Equal(DraftEdit.Done, editor.MergeCheck);
        var merged = editor.Merged;
        Assert.Equal(editor.MergeBefore.Hull, editor.MergeAfter.Hull, 1);
        editor.MergeSelected();
        Assert.Equal(boxes.Length - 1, DraftBlocks);
        Assert.Equal([first], editor.Selection.ToArray());
        Assert.Equal(merged, editor.Draft!.Boxes[first]);

        // Undo and redo each take the whole merge, and leave nothing selected rather than a block that moved.
        editor.Undo();
        Assert.Equal(boxes, editor.Draft!.Boxes.ToArray());
        Assert.Empty(editor.Selection.ToArray());
        editor.Redo();
        Assert.Equal(boxes.Length - 1, DraftBlocks);
        Assert.Empty(editor.Selection.ToArray());

        // A selection past the end after a delete of the last block is never kept.
        editor.Select(DraftBlocks - 1, false);
        editor.DeleteSelected();
        Assert.Empty(editor.Selection.ToArray());
    }

    [Fact]
    public void FocusFitsTheSelectionOrTheWholeDraftKeepsTheAngleAndIsLeftToATextField()
    {
        OpenEditor();
        var editor = _world.Editor;
        _paletteShown = true;
        for (var i = 0; i < 40; i++)
            EditorFrame();
        var source = editor.Source!;
        Vector3 Direction() => Vector3.Normalize(Vector3.Transform(
            _world.CameraPosition.RelativeTo(_world.OwnDrawnPosition), Quaternion.Conjugate(_world.OwnOrientation)) - _world.EditorFocus);

        // One block selected: the camera glides to its middle and close enough to fill the view with it.
        EditorFrame(() => Move(HullOnScreen()));
        var block = editor.Hover.Block;
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        var angle = Direction();
        var whole = _world.EditorDistance;
        Chord(GlfwKey.F);
        for (var i = 0; i < 90; i++)
            EditorFrame();
        var box = editor.Draft!.Boxes[block];
        Assert.True((_world.EditorFocus - EditorGeometry.ToHull(EditorGeometry.Middle(box), source.Pivot, source.BlockSize)).Length() < 0.05f);
        Assert.True(Vector3.Distance(angle, Direction()) < 1e-3f, "the orbit's angle is kept");
        var near = _world.EditorDistance;
        Assert.True(near < whole, $"{near} against {whole}");

        // Nothing selected: the whole draft, from further away.
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        Assert.Empty(editor.Selection.ToArray());
        Chord(GlfwKey.F);
        for (var i = 0; i < 90; i++)
            EditorFrame();
        Assert.True(EditorGeometry.Bounds(editor.Draft!.Boxes, default, out var low, out var high));
        Assert.True((_world.EditorFocus - EditorGeometry.ToHull((low + high) * 0.5f, source.Pivot, source.BlockSize)).Length() < 0.05f);
        Assert.True(_world.EditorDistance > near);

        // Typing in the part search: F is a letter there, not a focus.
        var focus = _world.EditorFocus;
        EditorFrame(() => Move(OverSearch));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.True(ImGui.GetIO().WantTextInput);
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        Chord(GlfwKey.F);
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.Equal(focus, _world.EditorFocus);
        Assert.True(editor.Shown);
    }

    /// <summary>The server's hull store, to wear a hull down as damage would without the stamp of a hit.</summary>
    private HullStore ServerHulls => (HullStore)typeof(ServerHost).GetField("_hulls", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(_server)!;

    [Fact]
    public void DentOnlyShipRequiresRepairBeforeApplyingADraft()
    {
        var own = _snapshot.Hulls[_snapshot.OwnHull];
        var design = _snapshot.Content.Designs[own.Design];
        var index = (int)(own.Id & 0xFFFF);
        ServerHulls.Info(index).Visual.Hit(design, 0, design.BlockHitPoints(0) * 0.2f,
            design.BlockOffsets[0], Vector3.UnitX, _tick);
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Visual.Count > 0));
        OpenEditor();
        for (var i = 0; i < 30; i++) EditorFrame();
        var editor = _world.Editor;
        Assert.Equal(0, editor.MissingCount);
        Assert.True(editor.Damaged);
        Assert.True(editor.RepairOnly);
        Assert.False(editor.CanEdit);
        Assert.False(editor.Apply(Bridge));
        Assert.Equal(RepairBlock.None, editor.RepairState);
        Assert.True(editor.Repair(Bridge));
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id != own.Id));
        Assert.Equal(0, _snapshot.Hulls[_snapshot.OwnHull].Visual.Count);
        OpenEditor();
        for (var i = 0; i < 30; i++) EditorFrame();
        Assert.False(editor.Damaged);
        Assert.True(editor.CanEdit);
    }

    [Fact]
    public void ADamagedShipOpensRepairOnlyAndRepairThroughTheServerRebuildsItThenItCanBeEdited()
    {
        var hulls = ServerHulls;
        ref var own = ref _snapshot.Hulls[_snapshot.OwnHull];
        var old = own.Id;
        var designIndex = own.Design;
        var design = _snapshot.Content.Designs[designIndex];
        var index = (int)(old & 0xFFFF);
        var lost = 0;
        while (design.Boxes[lost].Type.Core)
            lost++;
        var state = hulls.Info(index).BlockState;
        Assert.True(hulls.BlockStates.Lose(state, lost));
        hulls.State(index).Hull = (float)hulls.BlockStates.HitTotal(state);
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Revision > 0));

        // The draft is the whole blueprint; the lost block is in it and marked, and the hull reads against the blueprint.
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.Equal(design.BlockCount, DraftBlocks);
        Assert.Equal((int)hulls.Revision(index), editor.MissingCount);
        Assert.True(editor.IsMissing(lost));
        Assert.True(editor.Damaged);
        Assert.True(editor.OwnHullPoints < design.Flight.HullPoints);
        Assert.Equal(RepairBlock.None, editor.RepairState);
        Assert.True(editor.RepairOnly);
        Assert.False(editor.CanEdit);
        Assert.False(editor.CanApply);

        // Repair only: the pointer finds blocks and a click selects one, with no ghost and nothing placed.
        var version = editor.Draft!.Version;
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasHover);
        Assert.False(editor.HasGhost);
        EditorFrame(() => Click());
        Assert.Equal(design.BlockCount, DraftBlocks);
        Assert.NotEmpty(editor.Selection.ToArray());

        // No key, gesture or call changes the draft: delete, paste, undo, a sizing key, R, a drag, every edit.
        Chord(GlfwKey.LeftControl, GlfwKey.C);
        Chord(GlfwKey.LeftControl, GlfwKey.V);
        Chord(GlfwKey.Delete);
        Chord(GlfwKey.LeftControl, GlfwKey.Z);
        var size = editor.PartSize;
        EditorFrame(() => Key(GlfwKey.S, true));
        EditorFrame(() => Move(HullOnScreen() + new float2(200, 0)));
        Assert.False(editor.SizingPart);
        Assert.Equal(-1, _world.PartSizingFace);
        EditorFrame(() => Key(GlfwKey.S, false));
        Assert.Equal(size, editor.PartSize);
        Chord(GlfwKey.R);
        Assert.False(editor.RotatingPart);
        EditorFrame(() => Move(HullOnScreen()));
        var selected = editor.Selected;
        editor.DeleteSelected();
        editor.MergeSelected();
        editor.ResizeSelected(editor.SelectedLength + 1);
        editor.RotateSelected(0);
        editor.Undo();
        editor.Click();
        Assert.False(editor.BeginMove(selected));
        Assert.False(editor.BeginPaste());
        editor.BeginPartDrag(0);
        Assert.Equal(EditorCarry.None, editor.Carry);
        Assert.False(editor.BeginPartRotation());
        Assert.Equal(version, editor.Draft!.Version);
        Assert.False(editor.Dirty);

        // Repair: the server rebuilds the ship as built under the same design, and the editor closes as for an apply.
        Assert.True(editor.Repair(Bridge));
        Assert.Equal(EditorStage.Applying, editor.Stage);
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.True(editor.NoticeApplied, $"{editor.Notice}");
        Assert.True(PlayUntil(() => _snapshot.Hulls[_snapshot.OwnHull].Id != old));
        own = ref _snapshot.Hulls[_snapshot.OwnHull];
        Assert.Equal(designIndex, own.Design);
        Assert.True(BlockSet.IsFull(own.Blocks.Span, design.BlockCount));
        Assert.Equal(design.Flight.HullPoints, own.Hull);
        Assert.False(design.NeedsRepair(own.Revision, own.Hull));

        // Whole again, the ship is edited as usual.
        Tick(3);
        OpenEditor();
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.True(editor.CanEdit);
        Assert.False(editor.RepairOnly);
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasGhost);
        EditorFrame(() => Click());
        Assert.Equal(design.BlockCount + 1, DraftBlocks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangesKeptFromBeforeTheDamageHoldRepairBackUntilTheyAreDiscarded(bool loseBlock)
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Click());
        Assert.Equal(blocks + 1, DraftBlocks);

        // Both worn and missing blocks end the edit without discarding the player's draft.
        var hulls = ServerHulls;
        var own = (int)(_snapshot.Hulls[_snapshot.OwnHull].Id & 0xFFFF);
        if (loseBlock)
        {
            var design = _snapshot.Content.Designs[_snapshot.Hulls[_snapshot.OwnHull].Design];
            var lost = 0;
            while (design.Boxes[lost].Type.Core) lost++;
            var state = hulls.Info(own).BlockState;
            Assert.True(hulls.BlockStates.Lose(state, lost));
            hulls.State(own).Hull = (float)hulls.BlockStates.HitTotal(state);
        }
        else
            hulls.State(own).Hull -= 5f;
        hulls.Info(own).DamageTick = _tick;
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed));
        Assert.True(editor.DraftKept);
        hulls.Info(own).DamageTick = long.MinValue;

        // Opened again on the damaged ship: the kept draft is there, Repair waits and nothing can be applied.
        OpenEditor();
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.True(editor.Dirty);
        Assert.True(editor.RepairOnly);
        Assert.Equal((int)hulls.Revision(own), editor.MissingCount);
        Assert.Equal(RepairBlock.Unsaved, editor.RepairState);
        Assert.False(editor.Repair(Bridge));
        Assert.False(editor.CanApply);
        Assert.False(editor.Apply(Bridge));
        Assert.Equal(EditorStage.Editing, editor.Stage);

        // Only the player's word throws the changes away; then Repair goes through.
        Assert.True(editor.DiscardChanges());
        Assert.False(editor.Dirty);
        Assert.Equal(blocks, DraftBlocks);
        Assert.False(editor.Draft!.CanUndo);
        Assert.Equal(RepairBlock.None, editor.RepairState);
        Assert.True(editor.Repair(Bridge));
        Assert.True(PlayUntil(() => editor.Stage == EditorStage.Closed), $"{_snapshot.Editor.Phase}/{_snapshot.Editor.Reason}");
        Assert.True(editor.NoticeApplied, $"{editor.Notice}");
    }

    /// <summary>
    /// Where the middle of side <paramref name="side"/> of the ghost shows on screen, and how far one cell out of
    /// that side moves on screen; false when either is behind the camera.
    /// </summary>
    private bool GhostFaceOnScreen(int side, out float2 at, out float2 cell)
    {
        var editor = _world.Editor;
        var size = editor.PartSize;
        var normal = EditorGeometry.Normal(side);
        var face = GhostMotion.Middle(editor.GhostAt, size) + normal * (EditorGeometry.Of(size, side >> 1) * 0.5f);
        cell = default;
        if (!_world.Project(_world.EditorPoint(face), out at) || !_world.Project(_world.EditorPoint(face + normal), out var next))
            return false;
        cell = next - at;
        return true;
    }

    /// <summary>
    /// A side of the ghost, plus or minus as asked and not the one against the hull, whose middle the pointer
    /// highlights, its axis well across the view; the pointer is left on it. While none shows, the camera is orbited
    /// with the right button, as a player would, a little at a time.
    /// </summary>
    private int SizableFace(bool plus, out float2 at, out float2 cell)
    {
        var editor = _world.Editor;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            for (var side = plus ? 0 : 1; side < 6; side += 2)
            {
                if (side == (editor.Hover.Side ^ 1) || !GhostFaceOnScreen(side, out at, out cell) || cell.Length() < 12f)
                    continue;
                var point = at;
                EditorFrame(() => Move(point));
                if (_world.PartSizingFace == side && !_world.PartSizingEdgeOn)
                    return side;
            }

            var from = new float2(640, 360);
            EditorFrame(() => Move(from));
            EditorFrame(() => Button(GlfwMouseButton.Right, true));
            EditorFrame(() => Move(from + new float2(40, attempt % 3 == 2 ? 30 : 0)));
            EditorFrame(() => Move(from + new float2(80, attempt % 3 == 2 ? 60 : 0)));
            EditorFrame(() => Button(GlfwMouseButton.Right, false));
            Assert.True(editor.SizingPart);
        }

        at = cell = default;
        Assert.Fail($"no {(plus ? "plus" : "minus")} face of the ghost to size on screen");
        return -1;
    }

    /// <summary>Presses on a face of the ghost and moves the pointer <paramref name="cells"/> cells out of it in four steps.</summary>
    private void DragFace(float2 at, float2 cell, float cells, bool release = true)
    {
        EditorFrame(() => Move(at));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        for (var i = 1; i <= 4; i++)
        {
            var point = at + cell * (cells * i / 4f);
            EditorFrame(() => Move(point));
        }

        if (release)
            EditorFrame(() => Button(GlfwMouseButton.Left, false));
    }

    [Fact]
    public void HoldingSAndDraggingAGhostFaceSizesItWithTheOppositeFaceFixedThenANewClickPlacesIt()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        var limit = editor.Content!.Blocks.Limits.MaxBoxSide;
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasGhost);
        var face = (editor.Hover.Block, editor.Hover.Side);
        Vector3 Camera() => _world.CameraPosition.RelativeTo(_world.OwnDrawnPosition);

        // S holds the ghost still wherever the pointer goes; nothing is highlighted off the ghost.
        var held = (editor.GhostAt, editor.PartSize);
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.True(editor.SizingPart);
        EditorFrame(() => Move(EmptySpace));
        Assert.Equal(held, (editor.GhostAt, editor.PartSize));
        Assert.Equal(-1, _world.PartSizingFace);

        // A plus face moves out two cells and back one; the low corner stays.
        void Plus(int grow)
        {
            var side = SizableFace(true, out var at, out var cell);
            var axis = side >> 1;
            var (ghostAt, size) = (editor.GhostAt, editor.PartSize);
            DragFace(at, cell, grow + 0.2f * Math.Sign(grow));
            Assert.Equal(EditorGeometry.With(size, axis, EditorGeometry.Of(size, axis) + grow), editor.PartSize);
            Assert.Equal(ghostAt, editor.GhostAt);
        }

        // A minus face moves out too, and the ghost's high face stays where it was in the grid.
        void Minus(int grow)
        {
            var side = SizableFace(false, out var at, out var cell);
            var axis = side >> 1;
            var (ghostAt, size) = (editor.GhostAt, editor.PartSize);
            var high = ghostAt.Of(axis) + EditorGeometry.Of(size, axis) * GridPoint.PerCell;
            DragFace(at, cell, grow + 0.2f * Math.Sign(grow));
            Assert.Equal(EditorGeometry.Of(size, axis) + grow, EditorGeometry.Of(editor.PartSize, axis));
            Assert.Equal(high, editor.GhostAt.Of(axis) + EditorGeometry.Of(editor.PartSize, axis) * GridPoint.PerCell);
            for (var other = 0; other < 3; other++)
                if (other != axis)
                    Assert.Equal(ghostAt.Of(other), editor.GhostAt.Of(other));
        }

        Plus(2);
        Plus(-1);
        Minus(2);
        Minus(-1);
        Assert.Equal(blocks, DraftBlocks);
        Assert.Equal(face, (editor.Hover.Block, editor.Hover.Side));

        // A right drag orbits the camera through the gesture: the ghost, its size and placing all stay, and a
        // right click alone changes nothing either.
        var camera = Camera();
        var sized = (editor.GhostAt, editor.PartSize);
        EditorFrame(() => Move(EmptySpace + new float2(400, -300)));
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(EmptySpace + new float2(520, -330)));
        EditorFrame(() => Move(EmptySpace + new float2(640, -360)));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        EditorFrame(() => Click(GlfwMouseButton.Right));
        Assert.True((Camera() - camera).Length() > 0.5f, "the camera should have orbited");
        Assert.True(editor.SizingPart);
        Assert.True(editor.Placing);
        Assert.Equal(sized, (editor.GhostAt, editor.PartSize));

        // From the turned camera the faces still move along their own axes, and stop at the limits: pushed past
        // one, turning back answers at once.
        Plus(1);
        Minus(1);
        var side = SizableFace(true, out var at, out var cell);
        var axis = side >> 1;
        DragFace(at, cell, limit + 5, release: false);
        Assert.Equal(limit, EditorGeometry.Of(editor.PartSize, axis));
        var far = at + cell * (limit + 5);
        EditorFrame(() => Move(far - cell * 1.2f));
        Assert.Equal(limit - 1, EditorGeometry.Of(editor.PartSize, axis));
        EditorFrame(() => Move(far - cell * (limit * 3)));
        Assert.Equal(1, EditorGeometry.Of(editor.PartSize, axis));
        EditorFrame(() => Move(far - cell * (limit * 3 - 1.2f)));
        Assert.Equal(2, EditorGeometry.Of(editor.PartSize, axis));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));

        // A right drag in the middle of a face drag holds the face still, and the drag then goes on from wherever
        // the pointer is let go, along the axis as the new view shows it.
        side = SizableFace(true, out at, out cell);
        axis = side >> 1;
        var length = EditorGeometry.Of(editor.PartSize, axis);
        DragFace(at, cell, 1.2f, release: false);
        Assert.Equal(length + 1, EditorGeometry.Of(editor.PartSize, axis));
        var pointer = at + cell * 1.2f;
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(pointer + new float2(-90, 60)));
        EditorFrame(() => Move(pointer + new float2(-180, 120)));
        Assert.Equal(length + 1, EditorGeometry.Of(editor.PartSize, axis));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        EditorFrame();
        Assert.Equal(length + 1, EditorGeometry.Of(editor.PartSize, axis));
        Assert.Equal(side, _world.PartSizingFace);
        Assert.True(GhostFaceOnScreen(side, out _, out var turned));

        // From where the camera stopped the face may point at it, and such a face is dragged up to grow.
        if (_world.PartSizingEdgeOn)
            turned = new float2(0f, -EditorTuning.Load().SizePixelsPerCell);
        pointer += new float2(-180, 120);
        EditorFrame(() => Move(pointer + turned * 1.2f));
        Assert.Equal(length + 2, EditorGeometry.Of(editor.PartSize, axis));

        // Letting go of S with the button still held ends sizing; letting go of the button then places nothing.
        EditorFrame(() => Key(GlfwKey.S, false));
        Assert.False(editor.SizingPart);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(blocks, DraftBlocks);

        // The size and place stay while the pointer is still, and a new click places exactly that.
        var ghost = editor.GhostAt;
        var final = editor.PartSize;
        EditorFrame();
        Assert.True(editor.HasGhost);
        Assert.Equal((ghost, final), (editor.GhostAt, editor.PartSize));
        if (editor.GhostCheck == DraftEdit.Done)
        {
            EditorFrame(() => Click());
            Assert.Equal(blocks + 1, DraftBlocks);
            Assert.Equal(new DesignBox(ghost, final, editor.Content.Blocks.Types[editor.Part], BlockShape.Box), editor.Draft!.Boxes[^1]);
        }
        else
        {
            // Where it does not fit nothing is placed, and the reason shows as it would for any ghost.
            EditorFrame(() => Click());
            Assert.Equal(blocks, DraftBlocks);
        }
    }

    [Fact]
    public void ATankOrSensorIsPlacedAsABoxWhateverShapeWasChosenAndTurnsAsABox()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var types = editor.Content!.Blocks.Types;
        int Index(string id)
        {
            for (var i = 0; i < types.Count; i++)
                if (types[i].Id == id)
                    return i;
            throw new InvalidOperationException(id);
        }

        editor.ChoosePart(Index("hull"));
        editor.SetPartShape(BlockShape.WedgeXPlusPlus);
        Assert.False(editor.PartBoxOnly);
        Assert.Equal(BlockShape.WedgeXPlusPlus, editor.PartShape);

        foreach (var id in new[] { "nitrogenTank", "sensor", "charting" })
        {
            // The wedge chosen for plating does not carry over, the wedge button is refused, and a turn keeps a box.
            editor.ChoosePart(Index(id));
            Assert.True(editor.PartBoxOnly, id);
            Assert.Equal(BlockShape.Box, editor.PartShape);
            editor.SetPartShape(BlockShape.WedgeYMinusPlus);
            Assert.Equal(BlockShape.Box, editor.PartShape);
            for (var axis = 0; axis < 3; axis++)
            {
                editor.RotatePart(axis);
                Assert.Equal(BlockShape.Box, editor.PartShape);
            }
            EditorFrame(() => Move(HullOnScreen()));
            EditorFrame();
            Assert.True(editor.HasGhost);
            Assert.NotEqual(DraftEdit.BoxOnly, editor.GhostCheck);
        }

        // Back on plating, the wedge chosen before is there again.
        editor.ChoosePart(Index("hull"));
        Assert.Equal(BlockShape.WedgeXPlusPlus, editor.PartShape);
    }

    [Fact]
    public void AGhostSizedOnItsFaceStaysForTheClickWhileThePointerIsOnItAndAWedgeStaysAWedge()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var blocks = DraftBlocks;
        editor.SetPartShape(BlockShape.WedgeXPlusPlus);
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasGhost);

        // A wedge's faces size it as a box's do, the slant as the box side it stands for; it stays the same wedge.
        EditorFrame(() => Key(GlfwKey.S, true));
        var middle = GhostMotion.Middle(editor.GhostAt, editor.PartSize);
        Assert.True(_world.Project(_world.EditorPoint(middle), out var inside));
        EditorFrame(() => Move(inside));
        var read = _world.PartSizingFace;
        var ghost = new DesignBox(editor.GhostAt, editor.PartSize, null!, editor.PartShape);
        Assert.True(read >= 0, "the middle of the ghost should be on one of its faces");
        Assert.True(BlockShapes.Face(editor.PartShape, read, stackalloc int[4]) > 0 || read == EditorGeometry.SlantEntry(ghost),
            "a side with no face of its own is read only through the slant");
        var side = SizableFace(true, out var at, out var cell);
        var size = editor.PartSize;
        DragFace(at, cell, 2.2f);
        Assert.Equal(EditorGeometry.Of(size, side >> 1) + 2, EditorGeometry.Of(editor.PartSize, side >> 1));
        Assert.Equal(BlockShape.WedgeXPlusPlus, editor.PartShape);

        // The pointer is still on the sized face when S is let go: moving it over the ghost keeps the ghost where
        // it is, and a click places it there, as sized.
        var held = (editor.GhostAt, editor.PartSize);
        Assert.True(GhostFaceOnScreen(side, out var on, out _));
        EditorFrame(() => Move(on));
        EditorFrame(() => Key(GlfwKey.S, false));
        Assert.False(editor.SizingPart);
        EditorFrame(() => Move(on + new float2(1, 1)));
        Assert.True(editor.GhostPinned);
        Assert.Equal(held, (editor.GhostAt, editor.PartSize));
        Assert.Equal(DraftEdit.Done, editor.GhostCheck);
        EditorFrame(() => Click());
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Equal(new DesignBox(held.GhostAt, held.PartSize, editor.Content!.Blocks.Types[editor.Part], BlockShape.WedgeXPlusPlus), editor.Draft!.Boxes[^1]);
        blocks++;

        // Off the ghost and back on the ship, placing follows the pointer again, at the size it was given.
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Move(HullOnScreen()));
        Assert.False(editor.GhostPinned);
        Assert.Equal(held.PartSize, editor.PartSize);
        Assert.Equal(blocks, DraftBlocks);
    }

    [Fact]
    public void SIsLeftToTextFieldsPanelsAndCtrlAndEscapeOrClosingPutsTheGestureBackWithNothingLeftForFlight()
    {
        OpenEditor();
        var editor = _world.Editor;
        _paletteShown = true;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var size = editor.PartSize;

        // Over a panel S starts nothing.
        EditorFrame(() => Move(OverButton));
        EditorFrame();
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.False(editor.SizingPart);
        EditorFrame(() => Key(GlfwKey.S, false));

        // With Ctrl held, nor does it.
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasGhost);
        EditorFrame(() => Key(GlfwKey.LeftControl, true));
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.False(editor.SizingPart);
        EditorFrame(() => Key(GlfwKey.S, false));
        EditorFrame(() => Key(GlfwKey.LeftControl, false));

        // A text field with the keyboard keeps its letters.
        EditorFrame(() => Move(OverSearch));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.True(ImGui.GetIO().WantTextInput);
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.False(editor.SizingPart);
        Assert.Equal(size, editor.PartSize);
        EditorFrame(() => Key(GlfwKey.S, false));
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.False(ImGui.GetIO().WantTextInput);
        _paletteShown = false;

        // Escape in the middle of a face drag puts back the size and place from before S and leaves the edit open.
        EditorFrame(() => Move(HullOnScreen()));
        var before = (editor.GhostAt, editor.PartSize);
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.True(editor.SizingPart);
        var side = SizableFace(false, out var at, out var cell);
        DragFace(at, cell, 2.2f, release: false);
        Assert.NotEqual(before, (editor.GhostAt, editor.PartSize));
        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.False(editor.SizingPart);
        Assert.Equal(EditorStage.Editing, editor.Stage);
        Assert.Equal(before, (editor.GhostAt, editor.PartSize));
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.Equal(-1, _world.PartSizingFace);
        // Neither the button let go nor S still held does anything more.
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame(() => Move(at + cell * 3f));
        Assert.False(editor.SizingPart);
        Assert.Equal(before.PartSize, editor.PartSize);

        // Escape again, with S still held, ends the edit: S does not fly until it is let go.
        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.Equal(EditorStage.Closed, editor.Stage);
        EditorFrame(() => Key(GlfwKey.Escape, false));
        Assert.True(_world.FlightHeld);
        EditorFrame(() => Move(EmptySpace + new float2(0, -100)));
        Assert.Equal(0f, Sent().Forward);
        EditorFrame(() => Key(GlfwKey.S, false));
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.True(Sent().Forward < 0);
        EditorFrame(() => Key(GlfwKey.S, false));

        // The editor key closes the edit mid-gesture; the next edit starts with nothing held.
        Tick(3);
        OpenEditor();
        for (var i = 0; i < 30; i++)
            EditorFrame();
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.True(editor.SizingPart);
        Chord(GlfwKey.B);
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.False(editor.SizingPart);
        Assert.False(editor.GhostPinned);
        EditorFrame(() => Key(GlfwKey.S, false));
        Tick(3);
        OpenEditor();
        Assert.False(editor.SizingPart);
        Assert.Equal(-1, _world.PartSizingFace);
        _ = side;
    }

    /// <summary>
    /// A point on screen on the rotation ring about <paramref name="axis"/>, as far from the other ring as any:
    /// where a press takes that ring and no other.
    /// </summary>
    private float2 RingAt(int axis)
    {
        Assert.True(_world.PartRings(out var middle, out var radius));
        var best = default(float2);
        var room = -1f;
        for (var i = 0; i < WorldView.RingSegments; i++)
        {
            if (!_world.Project(_world.EditorPoint(WorldView.RingPoint(middle, radius, axis, i)), out var point))
                continue;
            var nearest = float.MaxValue;
            for (var j = 0; j < WorldView.RingSegments; j++)
                if (_world.Project(_world.EditorPoint(WorldView.RingPoint(middle, radius, 1 - axis, j)), out var other))
                    nearest = Math.Min(nearest, (other - point).Length());
            if (nearest > room && point.X > 0 && point.Y > 0 && point.X < Screen.X && point.Y < Screen.Y)
            {
                room = nearest;
                best = point;
            }
        }

        Assert.True(room > 24f, $"the rings should be apart on screen, {room}");
        return best;
    }

    /// <summary>Opens the editor with a wedge's ghost on a face of the ship, ready to be turned.</summary>
    private ShipEditor WedgeOnAFace()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        editor.SetPartShape(BlockShape.WedgeXPlusPlus);
        editor.SetPartSize(0, 2);
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasGhost);
        return editor;
    }

    [Fact]
    public void RTurnsTheGhostWithTwoRingsThroughEveryWedgeOrientationAndAClickOnTheGhostPlacesItUnconfirmed()
    {
        var editor = WedgeOnAFace();
        var blocks = DraftBlocks;
        var face = (editor.Hover.Block, editor.Hover.Side);
        var before = (editor.PartSize, editor.PartShape);

        Chord(GlfwKey.R);
        Assert.True(editor.RotatingPart);

        // Each ring by the wheel and by a click turns a quarter about its own axis, never placing, and the ghost
        // keeps its face. A walk over both rings reaches all twelve wedges.
        var seen = new HashSet<BlockShape> { editor.PartShape };
        void Turn(int axis, bool wheel)
        {
            var expected = BlockShapes.Rotate(editor.PartShape, axis);
            var size = editor.PartSize;
            var swapped = axis == 0 ? new GridSize(size.X, size.Z, size.Y) : new GridSize(size.Z, size.Y, size.X);
            var at = RingAt(axis);
            EditorFrame(() => Move(at));
            Assert.Equal(axis, _world.RotationRingHovered);
            EditorFrame(() =>
            {
                if (wheel)
                    Wheel(1);
                else
                    Click();
            });
            Assert.Equal((swapped, expected), (editor.PartSize, editor.PartShape));
            Assert.Equal(face, (editor.Hover.Block, editor.Hover.Side));
            Assert.True(editor.RotatingPart);
            seen.Add(expected);
        }

        // The walk goes to the nearest wedge not yet seen, a quarter turn of either ring at a time, until it has seen
        // all twelve; each turn is made on screen, the wheel and a click by turns.
        var turns = 0;
        while (seen.Count < 12 && turns < 60)
        {
            var from = new Dictionary<BlockShape, (BlockShape Shape, int Axis)>();
            var queue = new Queue<BlockShape>([editor.PartShape]);
            var target = editor.PartShape;
            while (queue.Count > 0 && seen.Contains(target))
            {
                var node = queue.Dequeue();
                for (var axis = 0; axis < 2; axis++)
                {
                    var next = BlockShapes.Rotate(node, axis);
                    if (next == editor.PartShape || from.ContainsKey(next))
                        continue;
                    from[next] = (node, axis);
                    queue.Enqueue(next);
                    if (!seen.Contains(next) && seen.Contains(target))
                        target = next;
                }
            }

            Assert.False(seen.Contains(target), "every wedge should be reachable with the two rings");
            var path = new Stack<int>();
            for (var node = target; node != editor.PartShape; node = from[node].Shape)
                path.Push(from[node].Axis);
            foreach (var axis in path)
                Turn(axis, turns++ % 2 == 0);
        }

        Assert.Equal(12, seen.Count);
        Assert.Equal(blocks, DraftBlocks);

        // The wheel the other way and Shift with a click turn back.
        var shape = editor.PartShape;
        var at = RingAt(0);
        EditorFrame(() => Move(at));
        EditorFrame(() => Wheel(1));
        EditorFrame(() => Wheel(-1));
        Assert.Equal(shape, editor.PartShape);
        at = RingAt(1);
        EditorFrame(() => Move(at));
        EditorFrame(() => Click());
        EditorFrame(() =>
        {
            Key(GlfwKey.LeftShift, true);
            Click();
        });
        EditorFrame(() => Key(GlfwKey.LeftShift, false));
        Assert.Equal(shape, editor.PartShape);
        EditorFrame(() => Click());
        var turned = (editor.PartSize, editor.PartShape);
        Assert.NotEqual(before, turned);

        // Nothing confirms the turn: one click on the ghost places it as drawn, where it is drawn, once.
        Assert.True(editor.RotatingPart);
        Assert.Equal(blocks, DraftBlocks);
        PlaceTheTurnedGhost(blocks);
    }

    /// <summary>
    /// A point on screen inside the ghost of the part being turned, clear of both rings: the pointer is left there.
    /// </summary>
    private float2 OnTheGhost()
    {
        var editor = _world.Editor;
        var middle = GhostMotion.Middle(editor.GhostAt, editor.PartSize);
        var size = new Vector3(editor.PartSize.X, editor.PartSize.Y, editor.PartSize.Z);
        // The middle first, then toward each corner: a wedge's solid half holds some of them.
        for (var i = 0; i < 27; i++)
        {
            var k = (i + 13) % 27;
            var offset = new Vector3(k % 3 - 1, k / 3 % 3 - 1, k / 9 - 1) * 0.3f * size;
            if (!_world.Project(_world.EditorPoint(middle + offset), out var at))
                continue;
            EditorFrame(() => Move(at));
            if (_world.RotationRingHovered < 0)
                return at;
        }

        Assert.Fail("some point inside the ghost should be clear of the rings");
        return default;
    }

    /// <summary>
    /// With a part being turned and its ghost fitting: a press on the ghost ends the turn and places nothing yet,
    /// and its release places exactly the ghost that was drawn, once.
    /// </summary>
    private void PlaceTheTurnedGhost(int blocks)
    {
        var editor = _world.Editor;
        Assert.True(editor.RotatingPart);
        Assert.Equal(DraftEdit.Done, editor.GhostCheck);
        var drawn = new DesignBox(editor.GhostAt, editor.PartSize, editor.Content!.Blocks.Types[editor.Part], editor.PartShape, editor.PartFacing);
        OnTheGhost();
        Assert.Equal(drawn.At, editor.GhostAt);
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        Assert.False(editor.RotatingPart);
        Assert.Equal(blocks, DraftBlocks);
        Assert.Equal((drawn.At, drawn.Size, drawn.Shape), (editor.GhostAt, editor.PartSize, editor.PartShape));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Equal(drawn, editor.Draft!.Boxes[^1]);
        EditorFrame();
        EditorFrame();
        Assert.Equal(blocks + 1, DraftBlocks);
    }

    [Fact]
    public void ATurnIsKeptByRAClickElsewhereOrAPanelAndPutBackByEscapeAnotherShapeAndClosing()
    {
        // As the game sets the interface up: keyboard navigation claims the keyboard for a focused window.
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard | ImGuiConfigFlags.NavEnableGamepad;
        ImGui.GetIO().ConfigNavCursorVisibleAuto = true;
        var editor = WedgeOnAFace();
        _paletteShown = true;
        _palettePart = 1;
        EditorFrame();
        var blocks = DraftBlocks;
        var version = editor.Draft!.Version;
        var before = (editor.PartSize, editor.PartShape, editor.Part);
        Vector3 Camera() => _world.CameraPosition.RelativeTo(_world.OwnDrawnPosition);
        var hull = HullOnScreen();
        (GridSize, BlockShape, int) turned = default;
        void Turned()
        {
            EditorFrame(() => Move(hull));
            Assert.True(editor.HasGhost);
            Chord(GlfwKey.R);
            Assert.True(editor.RotatingPart);
            var at = RingAt(0);
            EditorFrame(() => Move(at));
            EditorFrame(() => Wheel(1));
            turned = (editor.PartSize, editor.PartShape, editor.Part);
            Assert.NotEqual(before, turned);
        }

        void Unchanged()
        {
            Assert.Equal(version, editor.Draft!.Version);
            Assert.Equal(blocks, DraftBlocks);
        }

        void Kept()
        {
            Assert.False(editor.RotatingPart);
            Assert.Equal(turned, (editor.PartSize, editor.PartShape, editor.Part));
            Unchanged();
        }

        void PutBack()
        {
            Assert.False(editor.RotatingPart);
            Assert.Equal(before, (editor.PartSize, editor.PartShape, editor.Part));
            Unchanged();
        }

        // R again keeps the turn, and the ghost stays where it was turned for the next click.
        Turned();
        var held = editor.GhostAt;
        Chord(GlfwKey.R);
        Kept();
        Assert.True(editor.GhostPinned);
        Assert.Equal(held, editor.GhostAt);
        editor.SetPartShape(before.PartShape);

        // Escape puts the turn back and leaves the edit open.
        Turned();
        Chord(GlfwKey.Escape);
        PutBack();
        Assert.Equal(EditorStage.Editing, editor.Stage);

        // A click elsewhere in the world keeps the turn, and the press reaches neither placing, selecting nor the
        // camera. The ghost then follows the pointer, and the next click places the turned part there.
        Turned();
        var camera = Camera();
        var selection = editor.Selection.Length;
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        Kept();
        EditorFrame(() => Move(hull));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame();
        Kept();
        Assert.Equal(selection, editor.Selection.Length);
        Assert.True((Camera() - camera).Length() < 0.01f);
        Assert.True(editor.HasGhost);
        Assert.False(editor.GhostPinned);
        if (editor.GhostCheck != DraftEdit.Done)
            Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done, out _));
        var drawn = (editor.GhostAt, editor.PartSize, editor.PartShape);
        EditorFrame(() => Click());
        Assert.Equal(blocks + 1, DraftBlocks);
        Assert.Equal(drawn, (editor.Draft!.Boxes[^1].At, editor.Draft.Boxes[^1].Size, editor.Draft.Boxes[^1].Shape));
        editor.Undo();
        Assert.Equal(blocks, DraftBlocks);
        version = editor.Draft!.Version;
        editor.SetPartShape(before.PartShape);

        // A middle click elsewhere keeps it too, and still places; a right press only orbits (see the orbit test).
        Turned();
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Click(GlfwMouseButton.Middle));
        Kept();
        Assert.True(editor.Placing);
        editor.SetPartShape(before.PartShape);

        // A press on the sidebar keeps it; releasing over the hull must not place or select.
        Turned();
        selection = editor.Selection.Length;
        EditorFrame(() => Move(PaletteMin + new float2(110, 75)));
        EditorFrame();
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        Kept();
        EditorFrame(() => Move(hull));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame();
        Kept();
        Assert.Equal(selection, editor.Selection.Length);
        // That press left the panel focused; a click on the empty world gives the keyboard back.
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Click());
        EditorFrame();
        editor.SetPartShape(before.PartShape);

        // Another shape chosen in code, as nothing but the panel's buttons does: put back first, then the shape.
        Turned();
        editor.SetPartShape(BlockShape.Box);
        Assert.False(editor.RotatingPart);
        Assert.Equal((before.PartSize, BlockShape.Box), (editor.PartSize, editor.PartShape));
        editor.SetPartShape(before.PartShape);

        // The part list's shape button and another part's card: the press on the panel keeps the turn first, then
        // the choice is made on it, and never the choice put back.
        Turned();
        EditorFrame(() => Move(OverShapeBox));
        EditorFrame();
        EditorFrame(() => Click());
        EditorFrame();
        Assert.False(editor.RotatingPart);
        Assert.Equal((turned.Item1, BlockShape.Box), (editor.PartSize, editor.PartShape));
        editor.SetPartShape(before.PartShape);
        Turned();
        EditorFrame(() => Move(OverCard));
        EditorFrame();
        EditorFrame(() => Click());
        EditorFrame();
        Assert.False(editor.RotatingPart);
        Assert.Equal((turned.Item1, turned.Item2, 1), (editor.PartSize, editor.PartShape, editor.Part));
        Unchanged();
        editor.ChoosePart(before.Part);
        editor.SetPartShape(before.PartShape);
        _paletteShown = false;

        // The editor key closes the edit mid-turn; the next edit has no turn and no ring left over.
        Turned();
        Chord(GlfwKey.B);
        Assert.Equal(EditorStage.Closed, editor.Stage);
        Assert.False(editor.RotatingPart);
        Assert.Equal(-1, _world.RotationRingHovered);
        Tick(3);
        OpenEditor();
        Assert.False(editor.RotatingPart);
        Assert.Equal(before, (editor.PartSize, editor.PartShape, editor.Part));
    }

    /// <summary>
    /// The angle along the ring about <paramref name="axis"/> (as <see cref="WorldView.RingPointAt"/> takes it) of the
    /// point <see cref="RingAt"/> would press.
    /// </summary>
    private float RingAngleAt(int axis)
    {
        var at = RingAt(axis);
        Assert.True(_world.PartRings(out var middle, out var radius));
        var best = 0f;
        var nearest = float.MaxValue;
        for (var i = 0; i < WorldView.RingSegments; i++)
        {
            var angle = i * MathF.Tau / WorldView.RingSegments;
            if (_world.Project(_world.EditorPoint(WorldView.RingPointAt(middle, radius, axis, angle)), out var point) && (point - at).Length() < nearest)
            {
                nearest = (point - at).Length();
                best = angle;
            }
        }

        return best;
    }

    /// <summary>The ring about <paramref name="axis"/> at <paramref name="angle"/>, on screen as the camera is now.</summary>
    private float2 RingOnScreen(int axis, float angle)
    {
        Assert.True(_world.PartRings(out var middle, out var radius));
        Assert.True(_world.Project(_world.EditorPoint(WorldView.RingPointAt(middle, radius, axis, angle)), out var at));
        return at;
    }

    /// <summary>Moves the pointer along the ring about <paramref name="axis"/> from one angle to another, ten degrees a frame.</summary>
    private void AlongRing(int axis, float from, float to)
    {
        var steps = (int)MathF.Ceiling(MathF.Abs(to - from) / (MathF.PI / 18f));
        for (var i = 1; i <= steps; i++)
        {
            var point = RingOnScreen(axis, from + (to - from) * i / steps);
            EditorFrame(() => Move(point));
        }
    }

    private static float Degrees(float degrees) => degrees * MathF.PI / 180f;

    private static float TurnAngle(Quaternion turn) => 2f * MathF.Acos(Math.Clamp(MathF.Abs(turn.W), 0f, 1f));

    [Fact]
    public void DraggingARingTurnsThePartAQuarterAtATimeAcrossTheWrapTheGhostGlidesAndLettingGoAddsNothing()
    {
        var editor = WedgeOnAFace();
        var blocks = DraftBlocks;
        var version = editor.Draft!.Version;
        Chord(GlfwKey.R);
        Assert.True(editor.RotatingPart);
        var start = (editor.PartSize, editor.PartShape);
        var once = (new GridSize(start.PartSize.X, start.PartSize.Z, start.PartSize.Y), BlockShapes.Rotate(start.PartShape, 0));

        // Press on the ring about x and go round it: short of half a quarter the part stays, the ghost follows.
        var a0 = RingAngleAt(0);
        EditorFrame(() => Move(RingOnScreen(0, a0)));
        Assert.Equal(0, _world.RotationRingHovered);
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        AlongRing(0, a0, a0 + Degrees(30));
        Assert.True(_world.RotationRingDragged);
        Assert.Equal(start, (editor.PartSize, editor.PartShape));
        _world.GhostPose(out var turn, out _);
        Assert.InRange(TurnAngle(turn), Degrees(5), Degrees(31));

        // Past half a quarter it is a whole quarter turn, sizes swapped; the ghost is drawn short of it, following.
        AlongRing(0, a0 + Degrees(30), a0 + Degrees(60));
        Assert.Equal(once, (editor.PartSize, editor.PartShape));
        _world.GhostPose(out turn, out var shift);
        Assert.True(float.IsFinite(turn.W) && float.IsFinite(shift.X) && float.IsFinite(shift.Y) && float.IsFinite(shift.Z));
        Assert.InRange(TurnAngle(turn), Degrees(1), Degrees(89));

        // All the way round, through the angle where it wraps, it is four quarter turns: as it was.
        AlongRing(0, a0 + Degrees(60), a0 + Degrees(370));
        Assert.Equal(start, (editor.PartSize, editor.PartShape));
        AlongRing(0, a0 + Degrees(370), a0 + Degrees(420));
        Assert.Equal(once, (editor.PartSize, editor.PartShape));

        // Back the other way past where it started: a quarter turn back.
        AlongRing(0, a0 + Degrees(420), a0 - Degrees(60));
        var back = (new GridSize(start.PartSize.X, start.PartSize.Z, start.PartSize.Y), BlockShapes.Rotate(BlockShapes.Rotate(BlockShapes.Rotate(start.PartShape, 0), 0), 0));
        Assert.Equal(back, (editor.PartSize, editor.PartShape));

        // Let go: no click's turn, nothing placed or selected, still turning; the ghost glides onto the quarter turn
        // and ends exactly on it.
        var selection = editor.Selection.Length;
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(back, (editor.PartSize, editor.PartShape));
        Assert.True(editor.RotatingPart);
        Assert.False(_world.RotationRingDragged);
        for (var i = 0; i < 30; i++)
            EditorFrame();
        _world.GhostPose(out turn, out shift);
        Assert.Equal(Quaternion.Identity, turn);
        Assert.Equal(Vector3.Zero, shift);
        Assert.Equal(blocks, DraftBlocks);
        Assert.Equal(version, editor.Draft!.Version);
        Assert.Equal(selection, editor.Selection.Length);

        // A click on a ring, then at once a click on the ghost while it still glides: the ring's click turns and
        // places nothing; the ghost's places the part at its quarter turn, where its ghost is.
        var at = RingAt(1);
        EditorFrame(() => Move(at));
        EditorFrame(() => Click());
        var turned = (editor.PartSize, editor.PartShape);
        Assert.NotEqual(back, turned);
        Assert.True(editor.RotatingPart);
        Assert.Equal(blocks, DraftBlocks);
        _world.GhostPose(out turn, out _);
        Assert.NotEqual(Quaternion.Identity, turn);
        PlaceTheTurnedGhost(blocks);
        Assert.Equal(turned, (editor.Draft!.Boxes[^1].Size, editor.Draft.Boxes[^1].Shape));
    }

    [Fact]
    public void RThenARingDragAndOneClickOnTheGhostPlacesTheTurnedPartWithNothingToConfirm()
    {
        var editor = WedgeOnAFace();
        var blocks = DraftBlocks;
        Chord(GlfwKey.R);
        var start = editor.PartShape;

        // Drag the ring a quarter round and let go: turned, still turning, nothing placed.
        var a0 = RingAngleAt(0);
        EditorFrame(() => Move(RingOnScreen(0, a0)));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        AlongRing(0, a0, a0 + Degrees(90));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(BlockShapes.Rotate(start, 0), editor.PartShape);
        Assert.True(editor.RotatingPart);
        Assert.Equal(blocks, DraftBlocks);

        // The very next ordinary click, on the ghost, places it: no confirming click and no click used up.
        PlaceTheTurnedGhost(blocks);
        Assert.Equal(BlockShapes.Rotate(start, 0), editor.Draft!.Boxes[^1].Shape);

        // The part keeps its turn for the next placement, and the next click on the ship places it again.
        Assert.Equal(BlockShapes.Rotate(start, 0), editor.PartShape);
        Assert.True(PointWhere(e => e.HasGhost && e.GhostCheck == DraftEdit.Done && !e.GhostPinned, out _));
        var drawn = (editor.GhostAt, editor.PartSize, editor.PartShape);
        EditorFrame(() => Click());
        Assert.Equal(blocks + 2, DraftBlocks);
        Assert.Equal(drawn, (editor.Draft!.Boxes[^1].At, editor.Draft.Boxes[^1].Size, editor.Draft.Boxes[^1].Shape));
    }

    [Fact]
    public void TheRightButtonOrbitsThroughATurnAndARingDragWithoutPuttingItBackOrTurningThePart()
    {
        var editor = WedgeOnAFace();
        _paletteShown = true;
        EditorFrame();
        var blocks = DraftBlocks;
        Vector3 Camera() => _world.CameraPosition.RelativeTo(_world.OwnDrawnPosition);
        Chord(GlfwKey.R);
        var before = (editor.PartSize, editor.PartShape);

        // A right drag over space orbits and the turn stays, as it is; so does a right click alone.
        var camera = Camera();
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(EmptySpace + new float2(80, -10)));
        EditorFrame(() => Move(EmptySpace + new float2(160, -20)));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.True((Camera() - camera).Length() > 0.5f, "the camera should have orbited");
        Assert.True(editor.RotatingPart);
        Assert.True(editor.Placing);
        Assert.Equal(before, (editor.PartSize, editor.PartShape));
        EditorFrame(() => Click(GlfwMouseButton.Right));
        EditorFrame();
        Assert.True(editor.RotatingPart);
        Assert.True(editor.Placing);

        // With the right button held the wheel over a ring turns nothing.
        var at = RingAt(0);
        EditorFrame(() => Move(at));
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Wheel(1));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.Equal(before, (editor.PartSize, editor.PartShape));
        Assert.True(editor.RotatingPart);

        // The rings were reprojected with the camera: a click on one still turns it.
        at = RingAt(0);
        EditorFrame(() => Move(at));
        EditorFrame(() => Click());
        var once = (editor.PartSize, editor.PartShape);
        Assert.Equal(BlockShapes.Rotate(before.PartShape, 0), once.PartShape);

        // A ring drag held while the camera orbits: the orbit turns nothing, and the drag goes on from where the
        // pointer is when the right button is let go.
        var a0 = RingAngleAt(0);
        EditorFrame(() => Move(RingOnScreen(0, a0)));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        AlongRing(0, a0, a0 + Degrees(20));
        Assert.Equal(once, (editor.PartSize, editor.PartShape));
        var pointer = RingOnScreen(0, a0 + Degrees(20));
        camera = Camera();
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(pointer + new float2(30, 10)));
        EditorFrame(() => Move(pointer + new float2(60, 20)));
        Assert.True((Camera() - camera).Length() > 0.1f, "the camera should have orbited");
        Assert.Equal(once, (editor.PartSize, editor.PartShape));
        // The pointer comes back to the ring further round than it left it: had the drag not started again from
        // there, the thirty degrees between would count.
        var a1 = a0 + Degrees(50);
        var resume = RingOnScreen(0, a1);
        EditorFrame(() =>
        {
            Move(resume);
            Button(GlfwMouseButton.Right, false);
        });
        Assert.Equal(once, (editor.PartSize, editor.PartShape));
        Assert.True(editor.RotatingPart);
        AlongRing(0, a1, a1 + Degrees(60));
        Assert.Equal(BlockShapes.Rotate(once.PartShape, 0), editor.PartShape);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(BlockShapes.Rotate(once.PartShape, 0), editor.PartShape);
        Assert.True(editor.RotatingPart);
        Assert.Equal(blocks, DraftBlocks);

        // A ring drag passes over a panel and is let go there: the turn is neither put back nor clicked.
        a0 = RingAngleAt(0);
        var shape = editor.PartShape;
        EditorFrame(() => Move(RingOnScreen(0, a0)));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        AlongRing(0, a0, a0 + Degrees(20));
        EditorFrame(() => Move(PaletteMin + new float2(110, 75)));
        EditorFrame(() => Move(RingOnScreen(0, a0 + Degrees(20))));
        Assert.True(editor.RotatingPart);
        Assert.Equal(shape, editor.PartShape);
        EditorFrame(() => Move(PaletteMin + new float2(110, 75)));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame();
        Assert.True(editor.RotatingPart);
        Assert.Equal(blocks, DraftBlocks);

        // Escape puts back the size and shape from before R, and the ghost is drawn as it is at once.
        Chord(GlfwKey.Escape);
        Assert.False(editor.RotatingPart);
        Assert.Equal(EditorStage.Editing, editor.Stage);
        Assert.Equal(before, (editor.PartSize, editor.PartShape));
        _world.GhostPose(out var turn, out var shift);
        Assert.Equal(Quaternion.Identity, turn);
        Assert.Equal(Vector3.Zero, shift);
    }

    [Fact]
    public void InterruptedRingDragsSettleAndOrbitingAPendingClickDoesNotTurnTheBlock()
    {
        var editor = WedgeOnAFace();
        Chord(GlfwKey.R);
        var before = (editor.PartSize, editor.PartShape);
        var blocks = DraftBlocks;
        var angle = RingAngleAt(0);
        EditorFrame(() => Move(RingOnScreen(0, angle)));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        AlongRing(0, angle, angle + Degrees(20));
        for (var i = 0; i < 20; i++) EditorFrame();
        _world.GhostPose(out var partial, out _);
        Assert.NotEqual(Quaternion.Identity, partial);

        // Losing world input interrupts the drag; the eventual release cannot leave a residual visual angle.
        _surfaceOpen = true;
        EditorFrame();
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        _surfaceOpen = false;
        for (var i = 0; i < 30; i++) EditorFrame();
        _world.GhostPose(out var settled, out var shift);
        Assert.Equal(Quaternion.Identity, settled);
        Assert.Equal(Vector3.Zero, shift);
        Assert.True(editor.RotatingPart);
        Assert.Equal(before, (editor.PartSize, editor.PartShape));

        // Orbit before the left press has become a ring drag, then release left while still orbiting.
        var at = RingAt(0);
        EditorFrame(() => Move(at));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(at + new float2(80, 20)));
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        for (var i = 0; i < 30; i++) EditorFrame();
        Assert.True(editor.RotatingPart);
        Assert.Equal(before, (editor.PartSize, editor.PartShape));
        Assert.Equal(blocks, DraftBlocks);
        _world.GhostPose(out settled, out shift);
        Assert.Equal(Quaternion.Identity, settled);
        Assert.Equal(Vector3.Zero, shift);
    }

    [Fact]
    public void REndingAPartialRingDragSettlesTheKeptGhostWithoutPlacing()
    {
        var editor = WedgeOnAFace();
        Chord(GlfwKey.R);
        var before = (editor.PartSize, editor.PartShape);
        var blocks = DraftBlocks;
        var angle = RingAngleAt(0);
        EditorFrame(() => Move(RingOnScreen(0, angle)));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        AlongRing(0, angle, angle + Degrees(20));
        for (var i = 0; i < 20; i++) EditorFrame();
        _world.GhostPose(out var partial, out _);
        Assert.NotEqual(Quaternion.Identity, partial);
        Chord(GlfwKey.R);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        for (var i = 0; i < 30; i++) EditorFrame();
        Assert.False(editor.RotatingPart);
        Assert.True(editor.HasGhost);
        Assert.True(editor.GhostPinned);
        Assert.Equal(before, (editor.PartSize, editor.PartShape));
        Assert.Equal(blocks, DraftBlocks);
        _world.GhostPose(out var settled, out var shift);
        Assert.Equal(Quaternion.Identity, settled);
        Assert.Equal(Vector3.Zero, shift);
    }

    [Fact]
    public void RStartsATurnOnlyWithAGhostOnAFaceAndTheKeyboardFree()
    {
        var editor = WedgeOnAFace();
        _paletteShown = true;

        // Over empty space there is no ghost to turn.
        EditorFrame(() => Move(EmptySpace));
        Assert.False(editor.HasGhost);
        Chord(GlfwKey.R);
        Assert.False(editor.RotatingPart);

        // While selecting, not placing, there is none either.
        editor.StopPlacing();
        EditorFrame(() => Move(HullOnScreen()));
        Chord(GlfwKey.R);
        Assert.False(editor.RotatingPart);
        editor.ChoosePart(editor.Part);

        // A text field with the keyboard keeps its R.
        EditorFrame(() => Move(OverSearch));
        EditorFrame(() => Click());
        EditorFrame();
        Assert.True(ImGui.GetIO().WantTextInput);
        EditorFrame(() => Move(HullOnScreen()));
        Chord(GlfwKey.R);
        Assert.False(editor.RotatingPart);
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Click());
        EditorFrame();

        // With the ghost on a face and the keyboard free, it starts.
        EditorFrame(() => Move(HullOnScreen()));
        Assert.True(editor.HasGhost);
        Chord(GlfwKey.R);
        Assert.True(editor.RotatingPart);
    }

    [Fact]
    public void ADesignThatCannotPowerItselfIsWarnedAboutAndCanStillBeApplied()
    {
        OpenEditor();
        var editor = _world.Editor;
        var boxes = editor.Draft!.Boxes;
        for (var i = 0; i < boxes.Length; i++)
            if (boxes[i].Type.PowerOutput > 0f)
                editor.Select(i, editor.Selection.Length > 0);
        Assert.NotEmpty(editor.Selection.ToArray());
        editor.DeleteSelected();
        AwaitCheck();

        Assert.Equal(DraftCheck.Ready, editor.Check);
        var tuning = EditorTuning.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "editor.json"));
        Span<DesignWarning> warnings = stackalloc DesignWarning[DesignWarnings.Count];
        var count = DesignWarnings.Of(editor.Checked.Design!.Flight, tuning, warnings);
        Assert.Contains(DesignWarning.NoPower, warnings[..count].ToArray());
        Assert.True(editor.CanApply);
        Assert.NotNull(editor.Latest.Surface);
        Assert.True(editor.Latest.Surface!.Value.Fits);
    }

    [Theory]
    [InlineData(960f, 540f, 1f)]
    [InlineData(1280f, 720f, 1f)]
    [InlineData(1280f, 720f, 2f)]
    [InlineData(1655f, 688f, 2f)]
    [InlineData(1920f, 1080f, 2f)]
    [InlineData(960f, 540f, 2f)]
    public void TheEditorsPanelsLeaveTheMiddleClearAndHoldTheirWordsWithTheShippedFonts(float width, float height, float scale)
    {
        var shipped = ShippedFonts();
        ImGui.GetStyle().FontScaleMain = scale;
        _ui.NewFrame();
        try
        {
            float Px(float design) => MathF.Round(design * scale);
            var display = new float2(width, height);
            var layout = EditorLayout.Of(display, scale);
            HudRect[] panels = [layout.Parts, layout.Details, layout.Bar];
            foreach (var panel in panels)
            {
                Assert.True(panel.Left >= 0 && panel.Right <= width && panel.Top >= HudLayout.TopBarBottom(scale) && panel.Bottom <= height, $"{panel}");
                Assert.True(panel.Width > 0 && panel.Height > 0, $"{panel}");
            }

            Assert.False(layout.Parts.Overlaps(layout.Details));
            Assert.False(layout.Parts.Overlaps(layout.Bar));
            Assert.False(layout.Details.Overlaps(layout.Bar));
            // At least a third of the width between the side panels is the ship's.
            Assert.True(layout.Details.Left - layout.Parts.Right >= width / 3f, $"{layout.Details.Left - layout.Parts.Right}");

            // The bar holds its buttons; their labels fit them.
            Assert.True(EditorLayout.ButtonsWidth(scale) + Px(EditorLayout.Pad) <= layout.Bar.Width);
            ReadOnlySpan<string> labels = ["Undo", "Redo", "Cancel", "Applying", "Dump & apply?"];
            for (var i = 0; i < labels.Length; i++)
            {
                var label = Kit.Measure(shipped.SansMedium, Theme.FontSmall, Encoding.UTF8.GetBytes(labels[i])).X;
                Assert.InRange(label, 1f, Px(EditorLayout.ButtonWidths[Math.Min(i, 3)]) - Px(4));
            }

            // Every part's name fits its card beside the swatch, with the list's scroll bar showing, down to 640
            // design pixels across (1280 at a scale of 2); narrower than that a long name is cut with dots rather
            // than spill out of the panel. The drone tag sits on the line below, with the role.
            var tuning = EditorTuning.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "editor.json"));
            // The category rail takes the left of the panel; the list and the controls share what is right of it.
            var rail = Px(EditorLayout.RailWidth + EditorLayout.RailGap);
            var inner = layout.Parts.Width - Px(EditorLayout.Pad) * 2 - rail;
            var card = inner - ImGui.GetStyle().ScrollbarSize - Px(26) - Px(6);
            if (width / scale >= 640f)
                foreach (var type in FleetContent.Value.Blocks.Types)
                    Assert.InRange(Kit.Measure(shipped.SansMedium, Theme.FontSmall, Encoding.UTF8.GetBytes(type.Name)).X, 1f, card);

            // The rail's buttons all fit its height, one for each category at most, and are never taller than their size.
            var railHeight = layout.Parts.Height - Px(EditorLayout.Pad) * 2;
            var button = EditorLayout.RailButtonHeight(railHeight, tuning.Categories.Length, scale);
            Assert.InRange(button, Px(EditorLayout.RailMinButton), Px(EditorLayout.RailButton));
            if (width / scale >= 640f && height / scale >= 480f)
                Assert.True(tuning.Categories.Length * button + (tuning.Categories.Length - 1) * Px(EditorLayout.RailButtonGap) <= railHeight, $"{button} a button in {railHeight}");

            // The two hints for sizing and turning the part are a line each from 800 design pixels across; narrower
            // they wrap.
            if (width / scale >= 800f)
            {
                Assert.InRange(Kit.Measure(shipped.Sans, Theme.FontSmall, ScreenHost.SizeHint).X, 1f, inner);
                Assert.InRange(Kit.Measure(shipped.Sans, Theme.FontSmall, ScreenHost.TurnHint).X, 1f, inner);
            }

            // The face buttons, in two rows of three, each hold their label.
            var details = layout.Details.Width - Px(EditorLayout.Pad) * 2;
            var chip = MathF.Floor((details - Px(Theme.Space1) * 2) / 3f);
            Assert.InRange(Kit.Measure(shipped.SansMedium, Theme.FontSmall, "+X"u8).X, 1f, chip - Px(4));

            // The part workshop shares the same layout: its bottom bar buttons and palette labels fit too.
            Assert.True(EditorLayout.WorkshopButtonsWidth(scale) <= layout.Bar.Width - Px(EditorLayout.Pad) * 2);
            ReadOnlySpan<string> workBar = ["Save...", "Load...", "Undo", "Redo", "Leave"];
            for (var i = 0; i < workBar.Length; i++)
            {
                var label = Kit.Measure(shipped.SansMedium, Theme.FontSmall, Encoding.UTF8.GetBytes(workBar[i])).X;
                Assert.InRange(label, 1f, Px(EditorLayout.WorkshopButtonWidths[i]) - Px(4));
            }

            if (width / scale >= 800f)
            {
                var workGap = Px(Theme.Space1);
                var triple = MathF.Floor((inner - workGap * 2) / 3f);
                var pair = MathF.Floor((inner - workGap) / 2f);
                foreach (var tool in new[] { "1 Move", "2 Slide", "3 Rotate" })
                    Assert.InRange(Kit.Measure(shipped.SansMedium, Theme.FontSmall, Encoding.UTF8.GetBytes(tool)).X, 1f, triple - Px(4));
                foreach (var ctl in new[] { "4 Length", "5 Select", "R Mirror", "R Radial", "X ×8", "C Snap", "F Frame" })
                    Assert.InRange(Kit.Measure(shipped.SansMedium, Theme.FontSmall, Encoding.UTF8.GetBytes(ctl)).X, 1f, pair - Px(4));
            }
        }
        finally
        {
            ImGui.Render();
        }
    }

    // Interface mode as ScreenHost runs it with the production latch and key: the key flips it after the interface
    // frame started, and while it is on the frame counts as an open surface.
    private readonly InterfaceMode _mode = new();

    private bool InterfaceKey()
    {
        var handled = _mode.HandleKey(_actions, _devices, ImGui.GetIO().WantTextInput, _router.PointerOverInterface);
        _surfaceOpen = _mode.Active;
        _interfaceMode = _mode.Active;
        _floatingFull = _mode.Active;
        return handled;
    }

    [Fact]
    public void TabLatchesThePointerFreeAndTabAgainTakesFlightBack()
    {
        Frame(shortcut: InterfaceKey);
        Assert.True(_router.Captured);

        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Assert.True(_mode.Active);
        Assert.False(_router.Captured);
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);

        // Latched: nothing is held, and the pointer stays free frame after frame, which Shift alone does not do.
        for (var i = 0; i < 5; i++)
        {
            Frame(shortcut: InterfaceKey);
            Assert.False(_router.Captured);
        }

        // Flight input is off while it is on, as it is with the social windows open: W reaches no hull.
        Bridge.Consume(out _, out _);
        Frame(() => Key(GlfwKey.W, true), InterfaceKey);
        Assert.Equal(0f, Sent().Forward);
        Frame(() => Key(GlfwKey.W, false), InterfaceKey);

        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Assert.False(_mode.Active);
        Assert.True(_router.Captured);
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);
        Assert.True(_router.Captured);
    }

    private void InterfaceModeOn()
    {
        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);
        Frame(() => Move(EmptySpace), InterfaceKey);
        Assert.True(_mode.Active);
        Assert.False(_router.Captured);
        Bridge.Consume(out _, out _);
    }

    [Fact]
    public void ARightDragOverSpaceInInterfaceModeTurnsTheCameraAndSendsNoFlight()
    {
        InterfaceModeOn();
        var before = _world.CameraForward;
        Frame(() => Button(GlfwMouseButton.Right, true), InterfaceKey);
        Frame(() => Move(EmptySpace + new float2(200, 40)), InterfaceKey);
        Assert.True(_world.FreeLook);
        Assert.True(Vector3.Distance(_world.CameraForward, before) > 0.05f);
        var sent = Sent();
        Assert.Equal(0f, sent.Forward);
        Assert.Equal(0f, sent.Strafe);
        Assert.False(sent.Align);
        Assert.True(_mode.Active);
        Assert.Equal(0, _buttonClicks);

        // Let go: free look's own rule, the view stays where the drag left it; the hull never turned.
        Frame(() => Button(GlfwMouseButton.Right, false), InterfaceKey);
        Assert.False(_world.FreeLook);
        for (var i = 0; i < 240; i++)
            Frame(shortcut: InterfaceKey);
        Assert.True(Vector3.Distance(_world.CameraForward, before) > 0.05f);
    }

    [Fact]
    public void ARightDragThatLeavesOntoAWindowInInterfaceModeKeepsTurning()
    {
        InterfaceModeOn();
        Frame(() => Button(GlfwMouseButton.Right, true), InterfaceKey);
        Frame(() => Move(EmptySpace + new float2(100, 0)), InterfaceKey);
        var mid = _world.CameraForward;
        Frame(() => Move(OverButton), InterfaceKey);
        Frame(() => Move(OverButton + new float2(60, 0)), InterfaceKey);
        Assert.True(_world.FreeLook);
        Assert.True(Vector3.Distance(_world.CameraForward, mid) > 0.01f);
        Frame(() => Button(GlfwMouseButton.Right, false), InterfaceKey);
        Assert.Equal(0, _buttonClicks);
    }

    [Fact]
    public void ARightPressOnAWindowInInterfaceModeNeverTurnsTheCamera()
    {
        InterfaceModeOn();
        Frame(() => Move(OverButton), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Right, true), InterfaceKey);
        Frame(() => Move(EmptySpace), InterfaceKey);
        Frame(() => Move(EmptySpace + new float2(300, 0)), InterfaceKey);
        Assert.False(_world.FreeLook);
        var sent = Sent();
        Assert.Equal(0f, sent.Forward);
        Frame(() => Button(GlfwMouseButton.Right, false), InterfaceKey);
        Assert.False(_world.FreeLook);
    }

    [Fact]
    public void AClickInInterfaceModeNeverReachesTheWorldAndTheWindowsPinAndCloseAsInTheWorkspace()
    {
        _world.SetMode(ViewMode.Command);
        Frame();
        // A ship is selected in the command view; a click on empty space would clear it.
        _world.Select(_snapshot.Hulls[_snapshot.OwnHull].Id, false);
        var window = new FloatingWindow { Open = true };
        _floating = window;
        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);
        Assert.True(_mode.Active);

        // Space is the world's in the command view with the mode off; with it on the click is not.
        Frame(() => Move(EmptySpace), InterfaceKey);
        Frame(() => Click(), InterfaceKey);
        Frame(shortcut: InterfaceKey);
        Assert.Equal(1, _world.Selection.Length);

        // The pin takes its click as the workspace's windows do.
        Frame(() => Move(PinOf(window)), InterfaceKey);
        Frame(() => Click(), InterfaceKey);
        Frame(shortcut: InterfaceKey);
        Assert.True(window.Pinned);
        Assert.Equal(1, _world.Selection.Length);
        Assert.Equal(0, _buttonClicks);
    }

    [Fact]
    public void APinnedWindowStaysWhenInterfaceModeEndsAndAnUnpinnedOneGoes()
    {
        var pinned = new FloatingWindow { Open = true, Pinned = true };
        var plain = new FloatingWindow { Open = true };
        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);
        Assert.True(_mode.Shows(pinned.Open, pinned.Pinned) && _mode.Shows(plain.Open, plain.Pinned));
        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Assert.False(_mode.Active);
        Assert.True(_mode.Shows(pinned.Open, pinned.Pinned));
        Assert.False(_mode.Shows(plain.Open, plain.Pinned));

        // The pinned one is shown but, with the pointer captured again, takes nothing: flight keeps W and Space.
        _floating = pinned;
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);
        Frame(shortcut: InterfaceKey);
        Assert.True(_router.Captured);
        Bridge.Consume(out _, out _);
        Frame(() => Key(GlfwKey.W, true), InterfaceKey);
        Assert.True(Sent().Forward > 0);
        Assert.False(ImGui.GetIO().WantCaptureMouse);
    }

    [Fact]
    public void TheChartsWindowsJumpPlotsForTheShipFlownWithNothingSelectedThroughTheOnePlan()
    {
        var galaxy = _snapshot.Galaxy!;
        var target = galaxy.CenterOf(_world.Sector.Coord.Offset(1, 0, 0));
        Assert.Equal(0, _world.Selection.Length);

        // The plan is the flown ship's alone, and says it plots: the pilot aims and boosts.
        var plan = ChartActions.Plan(_snapshot, _world, target);
        Assert.Equal(1, plan.Ships);
        Assert.Equal(1, plan.Ready);
        Assert.True(plan.PlotsOnly);

        Bridge.Consume(out _, out _);
        ChartActions.Jump(_world, Bridge, target);
        Assert.Equal(target, _world.NavTarget);
        Assert.Equal(1, _world.Selection.Length);

        // With another selection the plan is for that selection, as the menus' plan is.
        _world.ClearSelection();
        _world.Select(_snapshot.Hulls[_snapshot.OwnHull].Id, false);
        Assert.Equal(_world.PlanJump(target).Ready, ChartActions.Plan(_snapshot, _world, target).Ready);

        // Too close is refused by the plan, so no order is sent for it.
        var near = galaxy.CenterOf(_world.Sector.Coord);
        Assert.Equal(0, ChartActions.Plan(_snapshot, _world, near).Ready);
    }

    [Fact]
    public void ARightClickOnABlockOpensTheEditorMenuADragOrbitsInsteadAndEscapeThenAPressElsewhereCloseIt()
    {
        OpenEditor();
        var editor = _world.Editor;
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Vector3 Camera() => _world.CameraPosition.RelativeTo(_world.OwnDrawnPosition);

        // A right drag over the ship orbits and opens nothing.
        var before = Camera();
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Move(HullOnScreen() + new float2(40, 0)));
        EditorFrame(() => Move(HullOnScreen() + new float2(80, 0)));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.False(editor.Menu.IsOpen);
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.True((Camera() - before).Length() > 0.5f);

        // A click without moving, on the ship while placing, leaves placing as it always did and opens the menu on
        // the block, which becomes the selection.
        Assert.True(editor.Placing);
        EditorFrame(() => Move(HullOnScreen()));
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.True(editor.Menu.IsOpen);
        Assert.False(editor.Placing);
        Assert.Equal([editor.Menu.Block], editor.Selection.ToArray());
        Assert.Equal(-1, editor.Menu.Mount);
        var menuAt = editor.Menu.At;
        Assert.Equal(_devices.MousePosition, menuAt);

        // Escape closes the menu first and the editor stays open.
        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.False(editor.Menu.IsOpen);
        Assert.True(editor.Shown);
        EditorFrame(() => Key(GlfwKey.Escape, false));

        // Open again: a left press elsewhere closes it and goes no further, so the selection is not cleared by it.
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.True(editor.Menu.IsOpen);
        var selected = editor.Selection.ToArray();
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        Assert.False(editor.Menu.IsOpen);
        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Assert.Equal(selected, editor.Selection.ToArray());

        // A click on empty space opens nothing.
        EditorFrame(() => Button(GlfwMouseButton.Right, true));
        EditorFrame(() => Button(GlfwMouseButton.Right, false));
        Assert.False(editor.Menu.IsOpen);
    }

    [Fact]
    public void SWithOneBlockSelectedSizesItAsOneUndoStepEscapePutsItBackAndSeveralBlocksTakeNoGesture()
    {
        OpenEditor();
        var editor = _world.Editor;
        var hull = _snapshot.Content.Blocks.Get("hull");
        Assert.Equal(DraftEdit.Done, editor.Draft!.Add(new GridSize(0, 2, 0), new GridSize(1, 1, 1), hull));
        var grown = editor.Draft.Boxes.Length - 1;
        // Something at y = 5 stops the block's top face there: it can reach y = 4 and no further.
        Assert.Equal(DraftEdit.Done, editor.Draft.Add(new GridSize(0, 5, 0), new GridSize(1, 1, 1), hull));
        for (var i = 0; i < 30; i++)
            EditorFrame();
        editor.StopPlacing();
        editor.Select(grown, false);
        var before = editor.Draft.Boxes.ToArray();

        // S with the pointer over empty space starts it on the one selected block; letting go keeps what it has.
        EditorFrame(() => Move(EmptySpace));
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.True(editor.ResizingBlock);
        Assert.Equal(grown, editor.ResizingIndex);
        Assert.Equal(3, editor.SizeBlockFace(2, 10));
        Assert.Equal(new GridSize(1, 3, 1), editor.Draft.Boxes[grown].Size);
        Assert.Equal(new GridSize(0, 2, 0), editor.Draft.Boxes[grown].At);
        // Going back shrinks it, still the same gesture.
        Assert.Equal(2, editor.SizeBlockFace(2, 2));
        Assert.Equal(3, editor.SizeBlockFace(2, 3));
        EditorFrame(() => Key(GlfwKey.S, false));
        Assert.False(editor.ResizingBlock);
        Assert.Equal(3, editor.Draft.Boxes[grown].Size.Y);

        // The whole gesture is one step: one undo gives the block back, the second takes the added blocks.
        Assert.True(editor.Dirty);
        editor.Undo();
        Assert.Equal(before, editor.Draft.Boxes.ToArray());

        // Escape while it is held puts the block back and leaves nothing to redo.
        editor.Select(grown, false);
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.True(editor.ResizingBlock);
        editor.SizeBlockFace(2, 3);
        EditorFrame(() => Key(GlfwKey.Escape, true));
        Assert.False(editor.ResizingBlock);
        Assert.True(editor.Shown);
        EditorFrame(() => Key(GlfwKey.Escape, false));
        EditorFrame(() => Key(GlfwKey.S, false));
        Assert.Equal(before, editor.Draft.Boxes.ToArray());
        Assert.False(editor.Draft.CanRedo);

        // With two blocks selected, S does nothing; neither does it on a mounted part.
        editor.Select(grown, false);
        editor.Select(0, true);
        EditorFrame(() => Key(GlfwKey.S, true));
        Assert.False(editor.ResizingBlock);
        Assert.Equal(ResizeOffer.Several, editor.ResizeState);
        EditorFrame(() => Key(GlfwKey.S, false));
    }

    // ---- The editor's context menu through the real pointer path ----

    /// <summary>The flat sequence a hand makes: <paramref name="steps"/> moves from where the pointer is to <paramref name="to"/>, a frame each.</summary>
    private void Glide(float2 to, int steps = 8)
    {
        var from = _devices.MousePosition;
        for (var i = 1; i <= steps; i++)
        {
            var at = from + (to - from) * (i / (float)steps);
            EditorFrame(() => Move(at));
        }
    }

    /// <summary>A left click as a hand makes it: down, held for a few frames, up.</summary>
    private void HoldClick(int held = 6)
    {
        var log = new StringBuilder();
        void Note(string what) => log.Append($"{what}: open={_world.Editor.Menu.IsOpen} sub={_world.Editor.Menu.Sub} overUi={_router.PointerOverInterface} kbd={ImGui.GetIO().WantCaptureKeyboard} mouse={ImGui.GetIO().WantCaptureMouse}\n");
        EditorFrame(() => Button(GlfwMouseButton.Left, true));
        Note("down");
        for (var i = 0; i < held; i++)
        {
            EditorFrame();
            Note("held");
        }

        EditorFrame(() => Button(GlfwMouseButton.Left, false));
        Note("up");
        _holdLog = log.ToString();
    }

    private string _holdLog = "";

    /// <summary>Opens the editor, puts the production menu panel in the frame and right-clicks a tank: the menu is open on it after.</summary>
    private int OpenMenuOnATank(bool longer = false)
    {
        UseTips();
        _editorMenu = new EditorMenuPanel(_tipKit!);
        OpenEditor();
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var editor = _world.Editor;
        var boxes = editor.Draft!.Boxes;
        _world.Editor.StopPlacing();
        var only = -1;
        // A tank made one cell longer, so Split has a cut to offer.
        for (var block = 0; longer && only < 0 && block < boxes.Length; block++)
            for (var side = 0; side < 6 && boxes[block].Type.Tank != FuelKind.None && only < 0; side++)
                if (editor.Draft.CanResize(block, side, EditorGeometry.Of(boxes[block].Size, side >> 1) + 1) == DraftEdit.Done)
                {
                    Assert.Equal(DraftEdit.Done, editor.Draft.Resize(block, side, EditorGeometry.Of(boxes[block].Size, side >> 1) + 1));
                    only = block;
                }

        Assert.True(!longer || only >= 0, "a tank can grow a cell");
        for (var i = 0; i < 30; i++)
            EditorFrame();
        boxes = editor.Draft.Boxes;
        for (var block = 0; block < boxes.Length; block++)
        {
            if ((only >= 0 && block != only) || boxes[block].Type.Tank == FuelKind.None || !_world.Project(_world.EditorPoint(EditorGeometry.Middle(boxes[block])), out var at))
                continue;
            EditorFrame(() => Move(at));
            EditorFrame(() => Button(GlfwMouseButton.Right, true));
            EditorFrame(() => Button(GlfwMouseButton.Right, false));
            if (editor.Menu.IsOpen && editor.Menu.Block >= 0 && editor.Draft.Boxes[editor.Menu.Block].Type.Tank != FuelKind.None)
            {
                for (var i = 0; i < 30; i++)
                    EditorFrame();
                return editor.Menu.Block;
            }

            EditorFrame(() => Key(GlfwKey.Escape, true));
            EditorFrame(() => Key(GlfwKey.Escape, false));
        }

        Assert.Fail("no tank could be right-clicked");
        return -1;
    }

    private float2 MenuRow(EditorMenuPanel.EditorMenuRow row)
    {
        Assert.True(_editorMenu!.TryRowCentre(row, out var at), $"the menu has no {row} row");
        return at;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClickOnAFuelInTheMenusFlyoutChangesTheTankAndClosesTheMenu(bool diagonal)
    {
        var block = OpenMenuOnATank();
        var editor = _world.Editor;
        var was = editor.Draft!.Boxes[block].Type.Tank;
        Span<FuelKind> choices = stackalloc FuelKind[4];
        var count = editor.FuelChoices(choices);
        var pick = -1;
        for (var i = 0; i < count; i++)
            if (choices[i] != was && editor.CanChangeFuel(choices[i]) == DraftEdit.Done)
                pick = i;
        Assert.True(pick >= 0, "the pod has another fuel to change a tank to");
        var target = choices[pick];

        // The pointer goes to Fuel, rests, then to the last fuel of the flyout along a straight line.
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Fuel));
        for (var i = 0; i < 6; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.Fuel, editor.Menu.Sub);
        Assert.True(_editorMenu!.TrySubRowCentre(pick, out var row));
        Assert.True(_editorMenu.TrySubRowCentre(0, out var first));
        // Straight at the row, or across to the flyout's first row and then down it.
        if (!diagonal)
            Glide(first);
        Glide(row);
        Assert.True(editor.Menu.IsOpen, "the menu stays while the pointer goes to the flyout");
        Assert.Equal(EditorMenuSub.Fuel, editor.Menu.Sub);
        HoldClick();
        Assert.True(target == editor.Draft.Boxes[block].Type.Tank, _holdLog);
        Assert.False(editor.Menu.IsOpen);
    }

    [Fact]
    public void AClickOnGroupThreeInTheMenusFlyoutPutsTheLaserInThatGroupAndKeepsItSelected()
    {
        UseTips();
        _editorMenu = new EditorMenuPanel(_tipKit!);
        OpenEditor();
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var editor = _world.Editor;
        editor.StopPlacing();
        var draft = editor.Draft!;
        var laser = editor.Content!.Blocks.Get("miningLaser");
        var placed = false;
        for (var block = 0; !placed && block < draft.Boxes.Length; block++)
            placed = draft.AddMount(block, BlockFacing.Up, 2, 2, laser) == DraftEdit.Done;
        Assert.True(placed, "a block has room for a laser");
        var mount = draft.Mounts.Length - 1;
        Assert.Equal(1, draft.Mounts[mount].Group);
        for (var i = 0; i < 30; i++)
            EditorFrame();
        editor.SelectMount(mount, false);
        Assert.True(editor.OpenMenu(new float2(300f, 300f), -1, mount));
        for (var i = 0; i < 30; i++)
            EditorFrame();

        // The pointer goes to Group, rests, then down its flyout to "Group 3", the third row.
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Group));
        for (var i = 0; i < 6; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.Group, editor.Menu.Sub);
        Assert.True(_editorMenu!.TrySubRowCentre(2, out var row));
        Assert.True(_editorMenu.TrySubRowCentre(0, out var first));
        Glide(first);
        Glide(row);
        HoldClick();
        Assert.True(editor.Draft!.Mounts[mount].Group == 3, _holdLog);
        Assert.False(editor.Menu.IsOpen);
        Assert.Equal(mount, editor.SelectedMount);
        Assert.Equal(3, editor.SelectionGroup);

        // One undo takes the choice back.
        editor.Undo();
        Assert.Equal(1, editor.Draft.Mounts[mount].Group);
    }

    [Fact]
    public void AnArraysSizeIsChosenWhilePlacingAndAClickOnThreeByThreeInTheMenusFlyoutResizesAPlacedOne()
    {
        UseTips();
        _editorMenu = new EditorMenuPanel(_tipKit!);
        OpenEditor();
        for (var i = 0; i < 30; i++)
            EditorFrame();
        var editor = _world.Editor;
        var types = editor.Content!.Blocks.Types;
        var cold = editor.Content.Blocks.Get("coldGasThruster");

        // Chosen as the part to place, an array offers its sizes and starts at its default; the sizing key's step
        // goes on to the next and round again, and a size it is not made in is refused.
        for (var i = 0; i < types.Count; i++)
            if (types[i] == cold)
                editor.ChoosePart(i);
        Assert.True(editor.PartIsMount);
        Assert.Equal([1, 2, 3], editor.PartSizes);
        Assert.Equal(2, editor.MountSize);
        Assert.True(editor.CycleMountSize());
        Assert.Equal(3, editor.MountSize);
        Assert.True(editor.CycleMountSize());
        Assert.Equal(1, editor.MountSize);
        Assert.False(editor.SetMountSize(4));
        Assert.True(editor.SetMountSize(2));
        Assert.Equal(2, editor.MountSizeOf(cold));

        // A part with one size has none to choose, and the array's choice is kept for when it is chosen again.
        editor.SetMountSize(3);
        for (var i = 0; i < types.Count; i++)
            if (types[i].Id == "hotThruster")
                editor.ChoosePart(i);
        Assert.Empty(editor.PartSizes);
        Assert.Equal(1, editor.MountSize);
        Assert.False(editor.CycleMountSize());
        Assert.Equal(3, editor.MountSizeOf(cold));

        // A two by two array on a top face with room to grow, selected, with the menu open on it.
        editor.StopPlacing();
        var draft = editor.Draft!;
        var mount = -1;
        for (var block = 0; mount < 0 && block < draft.Boxes.Length; block++)
        {
            if (draft.AddMount(block, BlockFacing.Up, 3, 3, cold, 2) != DraftEdit.Done)
                continue;
            if (draft.CanSetMountSizes([draft.Mounts.Length - 1], 3) == DraftEdit.Done)
                mount = draft.Mounts.Length - 1;
            else
                draft.Undo();
        }

        Assert.True(mount >= 0, "a top face has room for a three by three array");
        for (var i = 0; i < 30; i++)
            EditorFrame();
        editor.SelectMount(mount, false);
        Assert.Equal([1, 2, 3], editor.SelectionSizes);
        Assert.Equal(2, editor.SelectionSize);
        Assert.Equal(DraftEdit.Unchanged, editor.CanSetSize(2));
        Assert.Equal(DraftEdit.Done, editor.CanSetSize(3));
        Assert.True(editor.OpenMenu(new float2(300f, 300f), -1, mount));
        for (var i = 0; i < 30; i++)
            EditorFrame();

        // The pointer goes to Size, rests, then down its flyout to "3 x 3", the third row.
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Size));
        for (var i = 0; i < 6; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.Size, editor.Menu.Sub);
        Assert.True(_editorMenu!.TrySubRowCentre(2, out var row));
        Assert.True(_editorMenu.TrySubRowCentre(0, out var first));
        Glide(first);
        Glide(row);
        HoldClick();
        Assert.True(editor.Draft!.Mounts[mount].Size == 3, _holdLog);
        Assert.False(editor.Menu.IsOpen);
        Assert.Equal(mount, editor.SelectedMount);
        Assert.Equal(3, editor.SelectionSize);
        // It grew about its middle: two by two at 3 covers 3 to 7, three by three 2 to 8.
        Assert.Equal((2, 2), (editor.Draft.Mounts[mount].U, editor.Draft.Mounts[mount].V));

        // One undo takes the choice back; copying the array picks it to place in the size it has.
        editor.Undo();
        Assert.Equal(2, editor.Draft.Mounts[mount].Size);
        editor.SelectMount(mount, false);
        editor.SetSelectedSize(1);
        Assert.Equal(1, editor.Draft.Mounts[mount].Size);
        Assert.True(editor.CopySelection());
        Assert.True(editor.PartIsMount);
        Assert.Equal(1, editor.MountSize);
    }

    [Fact]
    public void AClickOnSplitInTheMenusFlyoutCutsTheTankAndClosesTheMenu()
    {
        var block = OpenMenuOnATank(longer: true);
        var editor = _world.Editor;
        var before = DraftBlocks;
        // On the way to Split the pointer crosses Fuel, whose flyout is out until it has rested on Split a moment.
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Split));
        for (var i = 0; i < 20; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.Split, editor.Menu.Sub);
        Assert.True(_editorMenu!.TrySubRowCentre(0, out var first));
        Glide(first);
        Assert.Equal(EditorMenuSub.Split, editor.Menu.Sub);
        HoldClick();
        Assert.True(DraftBlocks > before, _holdLog);
        Assert.False(editor.Menu.IsOpen);
        Assert.True(block >= 0);
    }

    [Fact]
    public void AClickOnARowOfTheMenuActsOnReleaseAndClosesTheMenu()
    {
        OpenMenuOnATank();
        var editor = _world.Editor;
        var before = DraftBlocks;
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Delete));
        for (var i = 0; i < 3; i++)
            EditorFrame();
        HoldClick();
        Assert.True(DraftBlocks == before - 1, _holdLog);
        Assert.False(editor.Menu.IsOpen);
    }

    [Fact]
    public void TheFlyoutStaysWhileThePointerCrossesOtherRowsAndGivesWayOnlyWhenItRestsOnOne()
    {
        OpenMenuOnATank(longer: true);
        var editor = _world.Editor;
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Fuel));
        EditorFrame();
        Assert.Equal(EditorMenuSub.Fuel, editor.Menu.Sub);

        // Passing over Split and Delete on the way, a quick sweep leaves the flyout where it is.
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Delete), 6);
        Assert.Equal(EditorMenuSub.Fuel, editor.Menu.Sub);

        // Resting on Delete takes it away; resting on Split brings the other one out; Fuel again, at once from none.
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.None, editor.Menu.Sub);
        // With none out, a row that has a flyout opens it at once (the way up crosses Split first); resting on Fuel then takes it over.
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Fuel), 4);
        for (var i = 0; i < 20; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.Fuel, editor.Menu.Sub);
        Glide(MenuRow(EditorMenuPanel.EditorMenuRow.Split), 2);
        Assert.Equal(EditorMenuSub.Fuel, editor.Menu.Sub);
        for (var i = 0; i < 30; i++)
            EditorFrame();
        Assert.Equal(EditorMenuSub.Split, editor.Menu.Sub);
    }

    [Fact]
    public void TheCargoWindowSelectsATileAndJettisonsThroughTheRealPointerPath()
    {
        var hull = _snapshot.Hulls[_snapshot.OwnHull];
        _snapshot.OwnCargo[0] = new HoldContainer(3, 1, 0, 500, 100, default);
        _snapshot.OwnCargo[1] = new HoldContainer(3, 2, 1, 1200, 200, default);
        _snapshot.OwnCargoTick = 42;
        _snapshot.Hulls[_snapshot.OwnHull].Stats.CargoHold = 16;
        _snapshot.Hulls[_snapshot.OwnHull].Cargo = _snapshot.OwnCargo.AsMemory(0, 2);

        _cargoPane = new CargoHoldView();
        _floating = new FloatingWindow { Open = true };
        Frame(() => Key(GlfwKey.Tab, true), InterfaceKey);
        Frame(() => Key(GlfwKey.Tab, false), InterfaceKey);
        Assert.True(_mode.Active);

        // Click tile 1 through the real pointer path.
        Frame(() => Move(_cargoTileClickAt), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, true), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, false), InterfaceKey);
        Assert.Equal(1, _cargoPane.SelectedIndex);

        // Click Jettison, keep claim through the real pointer path.
        Bridge.ConsumeJettisonCargo(out _);
        Frame(() => Move(_cargoJettisonAt), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, true), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, false), InterfaceKey);
        Assert.True(Bridge.ConsumeJettisonCargo(out var request));
        Assert.Equal(hull.Id, request.Hull);
        Assert.Equal(3, request.Rack);
        Assert.Equal(1, request.Index);
        Assert.Equal(42, request.Tick);
        Assert.Equal(JettisonMode.KeepClaim, request.Mode);

        // The ORE tab through the real pointer path: it shows no tiles, so the selection is let go of, and a click on
        // CONTAINERS brings the tiles back.
        Frame(() => Move(_cargoTabAt[(int)CargoTab.Ore]), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, true), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, false), InterfaceKey);
        Frame(shortcut: InterfaceKey);
        Assert.Equal((int)CargoTab.Ore, _floating.Tab);
        Assert.Equal(-1, _cargoPane.SelectedIndex);
        Frame(() => Move(_cargoTabAt[(int)CargoTab.Containers]), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, true), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, false), InterfaceKey);
        Assert.Equal((int)CargoTab.Containers, _floating.Tab);
        Frame(() => Move(_cargoTileClickAt), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, true), InterfaceKey);
        Frame(() => Button(GlfwMouseButton.Left, false), InterfaceKey);
        Assert.Equal(1, _cargoPane.SelectedIndex);

        // When the hold updates, selection clears.
        _snapshot.OwnCargoTick = 43;
        _snapshot.Hulls[_snapshot.OwnHull].Cargo = _snapshot.OwnCargo.AsMemory(0, 1);
        Frame(shortcut: InterfaceKey);
        Assert.Equal(-1, _cargoPane.SelectedIndex);
    }
}
