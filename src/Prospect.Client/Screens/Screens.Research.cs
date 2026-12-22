using System.Text;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Engine.IO;
using Prospect.Game.Client;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

internal sealed record ResearchLook(float Width, float Height, float ButtonWidth, float LockedAlpha, float LockSize)
{
    internal static readonly ResearchLook Current = Load();

    private static ResearchLook Load()
    {
        var look = JsonSerializer.Deserialize<ResearchLook>(File.ReadAllBytes(AppPaths.Content("visuals", "research.json")), JsonSerializerOptions.Web);
        if (look is not
            {
                Width: >= 320 and <= 1200, Height: >= 240 and <= 1200, ButtonWidth: >= 90 and <= 180,
                LockedAlpha: > 0 and < 1, LockSize: >= 8 and <= 18
            })
            throw new InvalidDataException("Invalid research window figures.");
        return look;
    }
}

/// <summary>Prepare the labels once. Only the owner's snapshot decides which buttons are live.</summary>
internal sealed class ResearchView
{
    internal readonly record struct Row(byte[] Parts, byte[] Requires);
    internal readonly Row[] Rows;

    internal ResearchView(GameContent content)
    {
        _ = ResearchLook.Current;
        var cards = WorkshopLook.ReadCards();
        var nodes = content.Research.Nodes;
        Rows = new Row[nodes.Length];
        for (var i = 0; i < nodes.Length; i++)
        {
            var parts = new List<string>();
            foreach (var index in nodes[i].Parts)
            {
                var part = content.Parts.Parts[index];
                parts.Add($"{cards[part.Id].Title} {part.Size}");
            }
            var needs = new List<string>();
            for (var j = 0; j < i; j++)
                if ((nodes[i].Requires & (1UL << j)) != 0) needs.Add(nodes[j].Name);
            Rows[i] = new(Encoding.UTF8.GetBytes(string.Join("  ·  ", parts)),
                Encoding.UTF8.GetBytes(needs.Count == 0 ? "Starting parts" : "Requires " + string.Join(" + ", needs)));
        }
    }

    internal static bool Available(ResearchRules rules, ResearchState state, int index) =>
        rules.Unlock(ref state, index) == ResearchReply.Granted;

    internal static string Answer(ResearchReply answer) => answer switch
    {
        ResearchReply.Granted => "Unlocked",
        ResearchReply.AlreadyHeld => "Already unlocked",
        ResearchReply.MissingPrerequisite => "Unlock prerequisites first",
        ResearchReply.InsufficientPoints => "Insufficient points",
        ResearchReply.TooSoon => "Please retry",
        _ => ""
    };
}

internal sealed partial class ScreenHost
{
    private readonly ResearchView _researchView;

    private void DrawResearchPane(SessionSnapshot snapshot)
    {
        var rules = snapshot.Content.Research;
        var state = snapshot.Research;
        var title = snapshot.ResearchNode >= 0
            ? Kit.F($"Research   {state.Points} points    {rules.Nodes[snapshot.ResearchNode].Name}   {ResearchView.Answer(snapshot.ResearchAnswer)}")
            : Kit.F($"Research   {state.Points} points");
        if (!BeginPane(SocialPane.Research, "##research"u8, title, true, out var width, out var input))
            return;
        var button = ResearchLook.Current.ButtonWidth;
        var room = width - Kit.Px(button + Theme.Space3);
        for (var i = 0; i < rules.Nodes.Length; i++)
        {
            var node = rules.Nodes[i];
            var row = _researchView.Rows[i];
            var held = state.Has(i);
            var available = ResearchView.Available(rules, state, i);
            var at = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            Kit.ClippedText(draw, _ui.SansMedium, Theme.FontBody, at, held ? Theme.Good : available ? Theme.Accent : Theme.TextDim, Kit.F($"{node.Name}"), room);
            Kit.ClippedText(draw, _ui.Sans, Theme.FontCaption, at + new float2(0, Kit.Px(20)), Theme.TextMute, row.Requires, room);
            ImGui.SetCursorScreenPos(at + new float2(width - Kit.Px(button), 0));
            ImGui.PushID(i);
            if (Kit.Button(held ? "Unlocked"u8 : available ? Kit.F($"Unlock  {node.Cost}") : Kit.F($"Locked  {node.Cost}"),
                available ? ButtonKind.Primary : ButtonKind.Secondary, button, available && input != FloatingInput.Passive))
                Bridge?.UnlockResearch(i);
            ImGui.PopID();
            Kit.Space(Theme.Space1);
            Kit.Paragraph(_ui.Sans, Theme.FontCaption, Theme.TextDim, row.Parts, width / Kit.Scale);
            Kit.Space(Theme.Space2);
            var line = ImGui.GetCursorScreenPos();
            draw.AddLine(line, line + new float2(width, 0), Kit.Color(Theme.Line));
            Kit.Space(Theme.Space2);
        }
        EndPane();
    }
}
