
namespace Prospect.Game.World;

/// <summary>One face-mounted tractor's range, acceleration, payload limit and active power cost.</summary>
public sealed record TractorSpec(float Range, float Acceleration, float MaxMass, float BasePower, float PowerPerTonne, ModuleQuality Quality = ModuleQuality.Common)
{
    /// <summary>Active draw in MW, including the loose container's shell mass.</summary>
    public float Power(double kilograms) => BasePower + (float)(kilograms / 1000) * PowerPerTonne;
}
