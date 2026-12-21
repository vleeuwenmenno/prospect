using System.Numerics;

namespace Prospect.Game.Server;

public sealed partial class ServerHost
{
    private long _scriptedFleetHurtTick = -1;
    private bool _scriptedFleetHurtBroken;
    private bool _scriptedFleetHurtTank, _scriptedFleetHurtCargo;
    private int _scriptedCutPart = -1;
    private int[]? _scriptedCrackParts, _scriptedDentParts;
    private int _scriptedDentStrength;

    /// <summary>
    /// The scripted capture's fleet damage: once, at the configured tick, the player's hulls other than the one flown
    /// are hurt so the target panel has something to show. Hurt means a shield half charged and a hull at 60 %; with
    /// <c>broken</c> it is a broken shield (as <c>HullSim.Damage</c> leaves it, a third of the way to its restart
    /// point) and a hull at 20 %. At most two hulls are touched, the rest are left alone. With <c>tank</c> the hull
    /// flown loses instead its last fuel tank, in design order, as a hit that destroys the block would take it, so
    /// the fuel callout has a lost tank to show.
    /// </summary>
    private void TickScriptedFleetHurt(long tick)
    {
        if (_scriptedFleetHurtTick < 0 || tick < _scriptedFleetHurtTick)
            return;
        _scriptedFleetHurtTick = -1;
        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active)
                continue;
            var own = connection.Hull.Index;
            if (_scriptedDentParts is { } dents)
            {
                for (var i = 0; i < _hulls.Slots; i++)
                    if (_hulls.IsAliveAt(i) && _hulls.Info(i).Owner == _hulls.Info(own).Owner)
                        DentRightSide(i, dents);
                continue;
            }
            if (_scriptedCrackParts is { } cracks)
            {
                var info = _hulls.Info(own);
                var design = _content.Designs[info.Design];
                for (var b = 0; b < design.BlockCount; b++)
                    if (cracks.Length == 0 || Array.IndexOf(cracks, b) >= 0)
                        _hulls.BlockStates.Hit(info.BlockState, b, design.BlockHitPoints(b) * (1f - 0.8f * _content.Rules.CrackedBelow));
                _hulls.Info(own).DamageTick = _tick;
                _hulls.State(own).Hull = (float)_hulls.BlockStates.HitTotal(info.BlockState);
                _field.Refit(own);

                // Nothing was lost, so it is not a refit that finds the cracks.
                _field.ReadPartFigures(own);
                continue;
            }
            if (_scriptedCutPart >= 0)
            {
                // One part of the flown ship is destroyed, as a hit that empties it would: what leaves with
                // it is the wreckage rule's work, after this tick's round.
                var info = _hulls.Info(own);
                var design = _content.Designs[info.Design];
                if (_scriptedCutPart < design.BlockCount && _hulls.BlockStates.Hit(info.BlockState, _scriptedCutPart, float.MaxValue))
                {
                    _hulls.Info(own).DamageTick = _tick;
                    _hulls.State(own).Hull = (float)_hulls.BlockStates.HitTotal(info.BlockState);
                }

                continue;
            }
            if (_scriptedFleetHurtCargo)
            {
                var info = _hulls.Info(own);
                var design = _content.Designs[info.Design];
                for (var b = 0; b < design.BlockCount; b++)
                {
                    if (design.Types[b].Cargo <= 0 || !_hulls.BlockStates.Hit(info.BlockState, b, float.MaxValue)) continue;
                    _hulls.Info(own).DamageTick = _tick;
                    _hulls.State(own).Hull = (float)_hulls.BlockStates.HitTotal(info.BlockState);
                    _field.Refit(own);
                    break;
                }
                continue;
            }
            if (_scriptedFleetHurtTank)
            {
                LoseLastTank(own);
                continue;
            }

            var owner = _hulls.Info(own).Owner;
            var hurt = 0;
            for (var i = 0; i < _hulls.Slots && hurt < 2; i++)
            {
                if (i == own || !_hulls.IsAliveAt(i) || _hulls.Info(i).Owner != owner)
                    continue;
                ref var state = ref _hulls.State(i);
                var flight = _hulls.Flight(i);
                if (!_scriptedFleetHurtBroken)
                {
                    state.Shield = flight.ShieldCapacity * 0.5f;
                    state.Hull = flight.HullPoints * 0.6f;
                }
                else
                {
                    state.Shield = flight.ShieldCapacity * flight.ShieldRestartFraction * 0.33f;
                    state.ShieldOffline = flight.ShieldCapacity > 0f;
                    state.ShieldChangeTicks = 0;
                    state.ShieldCooldown = 0f;
                    state.Hull = flight.HullPoints * 0.2f;
                }

                hurt++;
            }
        }
    }

    // Through the one way a dent is made, a little off the middle of each part's right face and never quite square to it.
    // Strength 1 is the lightest blow that dents (dentThreshold) and 255 the one that dents fully (dentFullDamage), so
    // every strength the option takes leaves a dent.
    private void DentRightSide(int index, int[] parts)
    {
        ref var info = ref _hulls.Info(index);
        var design = _content.Designs[info.Design];
        var rules = _content.Rules;
        var share = rules.DentThreshold + (rules.DentFullDamage - rules.DentThreshold) * ((_scriptedDentStrength - 1) / 254f);
        for (var b = 0; b < design.BlockCount; b++)
        {
            if (parts.Length != 0 && Array.IndexOf(parts, b) < 0) continue;
            var points = design.BlockHitPoints(b);
            var damage = share * points;
            while (damage / points < rules.DentThreshold) damage = MathF.BitIncrement(damage);
            var at = design.BlockOffsets[b] + design.BlockHalfExtents[b] * new Vector3(1f, 0.15f, 0.1f);
            info.Visual.Hit(design, b, damage, at, new Vector3(-1f, -0.2f, 0.15f), _tick);
        }
    }

    private void LoseLastTank(int index)
    {
        ref var info = ref _hulls.Info(index);
        var tanks = _content.Designs[info.Design].Tanks;
        if (tanks.Length == 0 || !_hulls.BlockStates.Hit(info.BlockState, tanks[^1].Block, float.MaxValue))
            return;
        info.DamageTick = _tick;
        _hulls.State(index).Hull = (float)_hulls.BlockStates.HitTotal(info.BlockState);
        _field.Refit(index);
    }
}
