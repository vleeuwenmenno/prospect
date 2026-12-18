using System.Numerics;
using Brutal.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed partial class PartWorkshop
{
    internal bool Dragging;
    private PartInstance _start;
    private int _axis;
    private Vector2 _direction, _from;
    private float _mm;
    private int _last;
    internal const int Segments = 64;
    internal readonly Vector2[] Lines = new Vector2[3 * (Segments + 1)];
    internal Vector2 Hub;
    internal int Handles;
    internal int Hot = -1;

    private Vector3 Centre(int i)
    {
        var pose = Draft.Tree.Poses[i];
        var box = Draft.Tree.Resolved[i].Box(0);
        return pose.Point(new((box.Min.X + box.Max.X) * .0005, (box.Min.Y + box.Max.Y) * .0005, (box.Min.Z + box.Max.Z) * .0005)).RelativeTo(default);
    }

    // The same polyline feeds the draw list and hit testing. Freeze its tangent for the whole drag.
    internal void HandlesAt(float2 size, float pixels, float2 mouse)
    {
        Hot = -1;
        Handles = 0;
        int i = Selected;
        if (i <= 0 || Draft.Holding || Tool is WorkshopTool.Move or WorkshopTool.Select) return;
        var joint = Draft.JointOf(i);
        var f = joint.Frame;
        bool length = Tool == WorkshopTool.Length, rotate = Tool == WorkshopTool.Rotate;
        if (length && Draft.Tree.Resolved[i].Definition.Length == null) return;
        if (!length && (joint.Node.Kind == PartJoin.Slot || !rotate && joint.Node.Kind != PartJoin.Surface)) return;
        var delta = (length ? Centre(i) : f.Origin.RelativeTo(default)) - Camera.Position;
        float depth = Vector3.Dot(delta, Camera.Forward);
        if (depth <= 0) return;
        Vector2 Project(Vector3 v) => new(Vector3.Dot(v, Camera.Right), -Vector3.Dot(v, Camera.Up));
        Hub = new Vector2(size.X, size.Y) / 2 + Project(delta) * (pixels / depth);
        Vector2 cursor = new(mouse.X, mouse.Y);
        float best = Look.HandlePixels * Scale;
        if (!Dragging) _mm = 1000 * depth / pixels;
        Span<Vector2> axes = [Project(f.X.RelativeTo(default)), Project(f.Y.RelativeTo(default)), Project(f.Z.RelativeTo(default))];
        for (int a = 0; a < 3; a++)
        {
            if (length ? a != 2 : rotate ? joint.Node.Kind == PartJoin.Stack && a != 2 : a == 2) continue;
            Handles |= 1 << a;
            int first = a * (Segments + 1);
            Vector2 direction = length ? Project(Draft.Tree.Poses[i].Z.RelativeTo(default)) : axes[a];
            if (direction.LengthSquared() < .01f)
            {
                if (!length && !rotate && axes[1 - a].LengthSquared() >= .01f)
                    direction = new(-axes[1 - a].Y, axes[1 - a].X);
                else
                    direction = a == 1 ? Vector2.UnitY : Vector2.UnitX;
            }
            bool slide = !length && !rotate;
            for (int j = 0; j <= (rotate ? Segments : 1); j++)
            {
                var (sin, cos) = MathF.SinCos(j * MathF.Tau / Segments);
                var v = rotate ? axes[(a + 1) % 3] * cos + axes[(a + 2) % 3] * sin : Vector2.Normalize(direction) * (slide ? 2 * j - 1 : j);
                var point = Lines[first + j] = Hub + v * (Look.RingPixels * Scale);
                if (j == 0 || Dragging) continue;
                var diff = point - Lines[first + j - 1];
                if (diff.LengthSquared() < .001f) continue;
                var closest = point + diff * Math.Clamp(Vector2.Dot(cursor - point, diff) / diff.LengthSquared(), -1, 0);
                float d = Vector2.Distance(cursor, closest);
                if (d >= best) continue;
                best = d;
                Hot = a;
                _direction = Vector2.Normalize(diff);
            }
        }
    }

    internal bool BeginHandle(float2 at)
    {
        if (Hot < 0 || Draft.BeginAdjust(Selected) != PartEdit.Done) return false;
        _start = Draft.Tree.Parts[Selected];
        _from = new(at.X, at.Y);
        _axis = Hot;
        _last = 0;
        Result = default;
        Tell(null);
        return Dragging = true;
    }

    internal void Adjust(float2 at, bool down, bool fine)
    {
        if (!down)
        {
            // Skipped is this drag's only when the drag changed something.
            if (Draft.EndAdjust() == PartEdit.Done && Draft.Skipped > 0) TellSkipped("stayed behind");
            else if (!Fits(Result)) Tell(Reason(Result));
            Dragging = false;
            Result = default;
            return;
        }
        float travel = Vector2.Dot(new Vector2(at.X, at.Y) - _from, _direction);
        int unit = fine ? Look.Fine : SnapAngles ? Look.Turn : 1;
        int n = Tool switch
        {
            WorkshopTool.Length => (int)MathF.Round(travel / (Scale * Look.StepPixels)),
            WorkshopTool.Slide => (int)MathF.Round(travel * _mm / Look.SlideMm) * Look.SlideMm,
            _ => (int)MathF.Round(travel * 180 / (MathF.PI * Scale * Look.RingPixels * unit)) * unit
        };
        if (n == _last) return;
        _last = n;
        var j = _start.Join;
        Result = Tool switch
        {
            WorkshopTool.Length => Draft.Adjust(steps: _start.Steps + n),
            WorkshopTool.Slide => Draft.Adjust(u: j.U + (_axis == 0 ? n : 0), v: j.V + (_axis == 1 ? n : 0)),
            _ => Draft.Adjust(j.Angles.Turned(_axis == 0 ? n : 0, _axis == 1 ? n : 0, _axis == 2 ? n : 0))
        };
    }
}
