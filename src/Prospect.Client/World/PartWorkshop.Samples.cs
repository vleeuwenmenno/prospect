using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed partial class PartWorkshop
{
    private string? _sample;

    internal void Setup(string view)
    {
        _sample=view;
        switch(view)
        {
            case "part-edit-full":
                List<PartInstance> parts=[new("cockpit","S")];
                int parent=0;
                while(parts.Count<Catalog.Limits.MaxParts)
                {
                    parts.Add(new("fuselage","S",3,parent,new("tail","nose")));
                    parent=parts.Count-1;
                    foreach(string pad in new[]{"portFore","portAft","starboardFore","starboardAft"})
                        if(parts.Count<Catalog.Limits.MaxParts)parts.Add(new("thruster","S",0,parent,new(pad,"base")));
                }
                if(!PartRules.TryCreate(Catalog,parts.ToArray(),out var tree,out var error))throw new InvalidDataException(error);
                Load(tree!);
                Draft.Hold("thruster","S");
                Symmetry(false);
                break;
            case "part-edit-fit":case "part-edit-mirror":case "part-edit-radial":
                Draft.Hold("thruster","S");
                if(view!="part-edit-fit")Symmetry(view=="part-edit-radial");
                break;
            case "part-edit-refused": Draft.Hold("thruster","M");break;
            case "part-edit-bay":Draft.Hold("reactor","M");break;
            case "part-edit-loose":
                Draft.Hold("tank","M",3);
                Draft.Snap(default,default,0,new(0,5,6));
                Draft.Park();
                break;
            case "part-edit-rotate":Select(7);Tool=WorkshopTool.Rotate;break;
            case "part-edit-length":Select(8);Tool=WorkshopTool.Length;break;
            case "part-edit-search":Search="thr";break;
            case "part-edit-load":Dialog=WorkshopDialog.Load;break;
        }
    }

    private void Sample(float tangent,float height)
    {
        if(!Draft.Holding)return;
        if(_sample=="part-edit-full")
        {
            var ray=Vector3.Normalize(Centre(Draft.Count/2)-Camera.Position);
            Aim(Camera.Position,ray,2*tangent*Look.SnapPixels/height);
        }
        else Snap=_sample=="part-edit-bay" ? Draft.Check(5,new("M1")):Draft.Check(1,new("starboardAft","base"));
        Result=Snap.Result;
    }
}
