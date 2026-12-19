using System.Diagnostics;
using System.Security.Cryptography;
using Prospect.Game.World;
using Xunit;
namespace Prospect.Tests;
public class P5Measure(ITestOutputHelper output)
{
    [Fact]
    public void Time()
    {
        var content = PartShipRig.Shipped;
        var catalog = content.Parts;
        var dense = PartAdmissionTests.Dense(catalog,30);
        var big = dense.ToArray();
        var index = Array.FindIndex(big, part => part.Parent == 0 && part.Join.On == "top");
        big[index] = big[index] with {Type = "shield"};
        var drives=PartShieldCostProbe.LimitTree("original").Parts.ToArray();
        var cases = new List<PartInstance[]> { dense, dense, big, big };
        for(int n=0;n<cases.Count;n++)
        {
            var parts=cases[n];
            var bytes=HostileParts.Design(catalog,parts);
            var hash=SHA256.HashData(bytes);
            var clock=Stopwatch.StartNew();
            var ship=DesignBytes.Decode(bytes,hash,content,parts:true);
            clock.Stop();
            output.WriteLine($"measure {n} {parts.Length} parts {ship.Colliders.Length} solids step {ship.ShellStep} m {ship.IntactShell.Length} vertices {ship.IntactIndices.Length} indices {clock.Elapsed.TotalMilliseconds:F2} ms");
            
        }
    }
}
