using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed partial class PartWorkshop
{
    private string? _sample;
    private int _bay;
    private Vector3 _benchTarget;

    /// <summary>Part id whose card is held hovered by a scripted capture (<c>--open part-edit-hover</c>); null otherwise.</summary>
    internal string? ScriptedHoverPart;
    private int Find(string id, string? on = null)
    {
        for (int i = 0; i < Draft.Count; i++) if (Draft.Tree.Parts[i].Type == id && (on == null || Draft.Tree.Parts[i].Join.On == on)) return i;
        throw new InvalidDataException(id);
    }

    internal void Setup(string view)
    {
        _sample = view;
        _bay = Find("serviceBay");
        switch (view)
        {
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
            case "part-edit-search": Search = "thr"; break;
            case "part-edit-load": Dialog = WorkshopDialog.Load; break;
            case "part-edit-hover": ScriptedHoverPart = "engine"; break;
        }
    }

    private void Sample(float tangent, float height)
    {
        if (!Draft.Holding) return;
        if (_sample == "part-edit-full")
        {
            var ray = Vector3.Normalize(_benchTarget - Camera.Position);
            Aim(Camera.Position, ray, 2 * tangent * Look.SnapPixels / height);
        }
        else Snap = _sample == "part-edit-bay" ? Draft.Check(_bay, new("M1")) : Draft.Check(_bay, new("starboard", "base", U: _sample == "part-edit-refused" ? 1500 : 0));
        Result = Snap.Result;
    }
}
