using System.Numerics;
using Brutal.Numerics;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed partial class PartWorkshop
{
    private string? _sample;
    private int _bay;
    private int _menuPart;
    private Vector3 _benchTarget;
    private bool _menuSampled;

    /// <summary>Part id whose card is held hovered by a scripted capture (<c>--open part-edit-hover</c>); null otherwise.</summary>
    internal string? ScriptedHoverPart;
    private int Find(string id, string? on = null)
    {
        for (int i = 0; i < Draft.Count; i++) if (Draft.Tree.Parts[i].Type == id && (on == null || Draft.Tree.Parts[i].Join.On == on)) return i;
        throw new InvalidDataException(id);
    }

    /// <summary>
    /// Scripted captures only (<c>--part-covers</c>): closes the cover of every part that has one, through the
    /// draft's own edit, as the options panel does a part at a time. Returns how many it closed.
    /// </summary>
    internal int CloseCovers()
    {
        int closed = 0;
        for (int i = 0; i < Draft.Count; i++)
            if (Draft.Option(i, PartOption.Cover) == PartOption.Open && Draft.SetOption(i, PartOption.Cover, PartOption.Closed) == PartEdit.Done) closed++;
        return closed;
    }

    /// <summary>
    /// Scripted captures only (<c>--part-groups</c>): puts the draft's parts that have an action group, in the
    /// tree's order, in these groups (1 to 10, 0 for none), each through the draft's own edit, as the options panel
    /// does a part at a time. Returns how many it changed.
    /// </summary>
    internal int SetGroups(ReadOnlySpan<int> groups)
    {
        int next = 0, changed = 0;
        for (int i = 0; i < Draft.Count && next < groups.Length; i++)
            if (Draft.Option(i, PartOption.Group) is not null && Draft.SetOption(i, PartOption.Group, PartOption.GroupChoice(groups[next++])) == PartEdit.Done) changed++;
        return changed;
    }

    internal void AddFaceLasers()
    {
        if (Draft.Attach(Find("fuselage"), new("face:0:0", "base", new(Y: 15), U: -500),
            "miningLaser", "S", 0, PartSymmetry.Mirror()) != PartEdit.Done || Draft.Skipped != 0)
            throw new InvalidDataException("No room for the sample lasers.");
    }

    internal void Setup(string view, bool covers = false)
    {
        _sample = view;
        if (covers) CloseCovers();
        _bay = Find("serviceBay");
        _menuPart = _bay;
        switch (view)
        {
            case "part-edit-face":
            case "part-edit-pad":
            case "part-edit-tank":
                int host = Find(view == "part-edit-tank" ? "tank" : "fuselage");
                var box = Draft.Tree.Resolved[host].Box(0);
                _benchTarget = Draft.Tree.Poses[host].Point(new(box.Max.X * .001, .1, box.Max.Z * .0005 + .35)).RelativeTo(default);
                SnapAngles = view != "part-edit-face";
                Select(host);
                Camera.Frame = true;
                Draft.Hold("miningLaser", "S");
                break;
            case "part-edit-full":
                List<PartInstance> parts = [new("cockpit", "S")];
                int parent = 0;
                while (parts.Count < Catalog.Limits.MaxParts)
                {
                    parts.Add(new("fuselage", "S", 3, parent, new("tail", "nose")));
                    parent = parts.Count - 1;
                    foreach (string pad in new[] { "portFore", "portAft", "starboardFore", "starboardAft" })
                        if (parts.Count < Catalog.Limits.MaxParts) parts.Add(new("thruster", "S", 0, parent, new(pad, "base")));
                }
                if (!PartRules.TryCreate(Catalog, parts.ToArray(), out var tree, out var error)) throw new InvalidDataException(error);
                Load(tree!);
                Draft.Hold("thruster", "S");
                Symmetry(false);
                int count = Draft.FreeNodes(_nodes);
                foreach (var node in _nodes.AsSpan(0, count))
                    if (node.Node.Id == "starboardAft") _benchTarget = node.Frame.Origin.RelativeTo(default);
                if (_benchTarget == default) throw new InvalidDataException("No free benchmark pad.");
                break;
            case "part-edit-fit":
            case "part-edit-mirror":
            case "part-edit-radial":
                Draft.Delete(Find("thruster", "starboard"));
                Draft.Delete(Find("thruster", "port"));
                Draft.Hold("thruster", "M");
                if (view != "part-edit-fit") Symmetry(view == "part-edit-radial");
                if (view == "part-edit-radial") { Symmetry(false); Symmetry(false); Symmetry(false); }
                break;
            case "part-edit-refused": Draft.Hold("thruster", "M"); break;
            case "part-edit-bay": Select(_bay); Draft.Hold("reactor", "M"); break;
            case "part-edit-loose":
                Draft.Hold("tank", "M", 3);
                Draft.Snap(default, default, 0, new(0, 5, 6));
                Draft.Park();
                break;
            case "part-edit-slide": Select(Find("thruster", "starboard")); Tool = WorkshopTool.Slide; break;
            case "part-edit-rotate": Select(Find("thruster", "starboard")); Tool = WorkshopTool.Rotate; break;
            case "part-edit-length": Select(Find("tank")); Tool = WorkshopTool.Length; break;
            case "part-edit-cargo": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("cargoRack")); ScriptedHoverPart = "cargoRack"; break;
            case "part-edit-laser": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("miningLaser")); ScriptedHoverPart = "miningLaser"; break;
            case "part-edit-hopper": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("oreHopper")); ScriptedHoverPart = "oreHopper"; break;
            case "part-edit-bin": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("oreBin")); ScriptedHoverPart = "oreBin"; break;
            case "part-edit-drone-bay": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("droneBay")); ScriptedHoverPart = "droneBay"; break;
            case "part-edit-scanner": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("asteroidScanner")); ScriptedHoverPart = "asteroidScanner"; break;
            case "part-edit-locator": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("advancedLocator")); ScriptedHoverPart = "advancedLocator"; break;
            case "part-edit-mast": Group = Array.FindIndex(Look.Groups, group => group.Roles.Contains("sensorMast")); ScriptedHoverPart = "sensorMast"; break;
            case "part-edit-search": Search = "plate"; break;
            case "part-edit-load": Dialog = WorkshopDialog.Load; break;
            case "part-edit-hover": ScriptedHoverPart = "engine"; break;
            case "part-edit-options": Select(_bay); break;
            case "part-edit-skin":
                // The Starter, every part sleek: the panel opens on its cockpit, with Skin and Whole ship.
                if (!PartBytes.TryJson(Catalog, File.ReadAllBytes(AppPaths.Content("parts", "starter.json")), out var starter, out var why))
                    throw new InvalidDataException(why);
                Load(starter!);
                _menuPart = 0;
                Select(0);
                break;
            case "part-edit-groups":
                // A mirrored pair of mining lasers on the fuselage's aft pads, put in group 3 by one choice: the
                // draft's own edits, as a player placing them with mirror on and choosing in the panel makes them.
                if (Draft.Attach(Find("fuselage"), new("starboardAft", "base"), "miningLaser", "S", 0, PartSymmetry.Mirror()) != PartEdit.Done)
                    throw new InvalidDataException("No free pad for the sample's lasers.");
                _menuPart = Find("miningLaser", "starboardAft");
                Draft.SetOption(_menuPart, PartOption.Group, PartOption.GroupChoice(3));
                Select(_menuPart);
                break;
        }
    }

    private void Sample(float tangent, float2 screen)
    {
        float height = screen.Y;
        if (_sample is "part-edit-options" or "part-edit-groups" or "part-edit-skin")
        {
            // The right click a capture cannot make: the panel is opened where the part is on screen, once the camera
            // has come to rest on the ship, through the call the click makes.
            if (_menuSampled || Clock < 1.5f) return;
            _menuSampled = true;
            var to = Centre(_menuPart) - Camera.Position;
            float depth = Vector3.Dot(to, Camera.Forward), pixels = height / (2 * tangent);
            if (depth <= 0) return;
            OpenMenu(_menuPart, new float2(screen.X / 2 + Vector3.Dot(to, Camera.Right) / depth * pixels, screen.Y / 2 - Vector3.Dot(to, Camera.Up) / depth * pixels));
            return;
        }

        if (!Draft.Holding) return;
        if (_sample is "part-edit-full" or "part-edit-face" or "part-edit-pad" or "part-edit-tank")
        {
            var ray = Vector3.Normalize(_benchTarget - Camera.Position);
            Aim(Camera.Position, ray, 2 * tangent * Look.SnapPixels / height);
        }
        else Snap = _sample == "part-edit-bay" ? Draft.Check(_bay, new("M1")) : Draft.Check(_bay, new("starboard", "base", U: _sample == "part-edit-refused" ? 1500 : 0));
        Result = Snap.Result;
    }
}
