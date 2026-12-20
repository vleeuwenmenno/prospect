using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Engine.Jobs;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class CatalogueMeshTests
{
    [Fact]
    public void AbandonedBuildCannotPublishOverANewCatalogueOrMenu()
    {
        var content = FleetContent.Value;
        HullDesign[] next = [content.Designs[1], content.Starter];
        using var jobs = new JobSystem(1, "Meshes");
        var preparation = new CatalogueMeshes(jobs);
        preparation.Prepare(content.Designs);
        preparation.Prepare(null);
        jobs.CompleteAll();
        Assert.Null(preparation.Prepare(null));
        Assert.False(preparation.IsReady(content.Designs));
        preparation.Prepare(content.Designs);
        preparation.Prepare(next);
        jobs.CompleteAll();
        Assert.Null(preparation.Prepare(next));
        jobs.CompleteAll();
        Assert.NotNull(preparation.Prepare(next));
        Assert.Throws<InvalidOperationException>(() => preparation.Accept(content.Designs));
        preparation.Accept(next);
        Assert.True(preparation.IsReady(next));
        Assert.False(preparation.IsReady(content.Designs));
    }

    [Fact]
    public void FailedBuildDoesNotBecomeReadyAndAnotherAdmissionCanRecover()
    {
        using var jobs = new JobSystem(1, "Meshes");
        var preparation = new CatalogueMeshes(jobs);
        HullDesign[] broken = [null!];
        preparation.Prepare(broken);
        jobs.CompleteAll();
        Assert.Null(preparation.Prepare(broken));
        Assert.NotNull(preparation.Error);
        Assert.False(preparation.IsReady(broken));
        Assert.Null(preparation.Prepare(broken));
        Assert.Equal(0, jobs.Pending);
        var valid = FleetContent.Value.Designs;
        preparation.Prepare(valid);
        jobs.CompleteAll();
        Assert.NotNull(preparation.Prepare(valid));
        Assert.Null(preparation.Error);
    }
}
