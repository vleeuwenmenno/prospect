using System.Diagnostics;
using Prospect.Client.Render;
using Prospect.Engine.Jobs;
using IJob = Brutal.Concurrency.Jobs.IJob;

namespace Prospect.Client.Diagnostics;

/// <summary>What a sky run (<c>--bench-sky</c>) exercises.</summary>
internal enum SkyBench
{
    None,
    /// <summary>The sky's camera drifts across rebake distances: bakes, uploads, fades and star sets follow one another.</summary>
    Drift,
    /// <summary>The pilot's own jump: the sky is made for the jump's end and must show when the jump ends.</summary>
    Jump,
}

/// <summary>What the sky did inside a sky run's measurement; see <see cref="Benchmark.Report"/>.</summary>
internal struct SkyBenchResult
{
    /// <summary>Bakes of the far galaxy and sets of stars finished inside the measurement.</summary>
    public int Bakes, StarSets;

    /// <summary>The longest a slice kept a worker, and the longest the look lets a slice be asked to run, in milliseconds.</summary>
    public float LongestSliceMs, SliceLimitMs;

    /// <summary>Managed memory the sky's own work took, on any thread.</summary>
    public long Bytes;

    /// <summary>For a jump: whether it ended inside the measurement, and how far, in sector edges, the sky then shown was baked from the camera.</summary>
    public bool Arrived;
    public float ArrivalAway, RebakeSectors;
}

/// <summary>
/// A job that only notes when a worker ran it. A sky run sends one just before each hand-out of jobs and reads how
/// long it waited: that is how long whatever else the game asks of the workers is held up, with the sky at work and
/// without. It is what a bake that kept every worker would show and a frame time would not.
/// </summary>
internal sealed class WorkerProbe : IJob
{
    private long _asked, _ran;
    private volatile bool _out;

    public void Run()
    {
        Volatile.Write(ref _ran, Stopwatch.GetTimestamp());
        _out = false;
    }

    /// <summary>
    /// Sends the probe again if it has come back. Returns how long the one before waited for a worker, in
    /// milliseconds, or a negative figure while it is still out or none was sent.
    /// </summary>
    public float Turn(JobSystem jobs)
    {
        if (_out)
            return -1f;
        var waited = _asked == 0 ? -1f : (float)Stopwatch.GetElapsedTime(_asked, Volatile.Read(ref _ran)).TotalMilliseconds;
        _asked = Stopwatch.GetTimestamp();
        _out = true;
        jobs.Schedule(this);
        return waited;
    }
}

/// <summary>
/// Measures steady-state frame pacing and allocation for a fixed time and judges them against the project's
/// targets: at least 144 frames per second and no managed allocation in the frame loop.
/// </summary>
internal sealed class Benchmark(float seconds, int resizes, int moduleScansWanted = 0, bool fpsNotJudged = false, SkyBench sky = SkyBench.None)
{
    /// <summary>
    /// Under two frames of a sixty hertz display nothing is called a spike: a compositor that holds a present back
    /// for one refresh does that to any frame, with or without a sky.
    /// </summary>
    private const float SpikeFloorMs = 2000f / 60f;

    /// <summary>How much longer than the run's other frames, or waits, one with the sky at work may be.</summary>
    private const float SkyOverOthers = 1.5f;

    /// <summary>Bakes a drifting sky run must finish inside its measurement, so that a run that baked nothing cannot pass.</summary>
    public const int SkyBakesRequired = 2;

    private const float TargetFps = 144f;

    /// <summary>
    /// How many module scans a <c>--module-repeat</c> run must complete. Without the count a scan that never started
    /// (no target, no cloud in reach, no module on the ship) would leave a run that measured nothing and passed.
    /// </summary>
    public const int ModuleScansRequired = 5;

    private readonly float[] _frameMs = new float[(int)(seconds * 20000)];
    private int _frames;
    private double _elapsedMs;
    private long _threadBytes;
    private int _allocatingFrames;
    private long _processBytesAtStart = -1;
    private readonly int _gen0AtStart = GC.CollectionCount(0);
    private int _resizesAsked, _rebuildsAsked;
    private int _swapchainRebuildsAtStart, _swapchainRebuilds;
    private int _targetRebuildsAtStart, _targetRebuilds;
    private int _skyFrames;
    private float _skyWorstMs, _quietWorstMs;
    private readonly WorkerProbe _probe = new();
    private bool _probeSky;
    private int _probes;
    private float _skyWaitMs, _quietWaitMs;

    /// <summary>Whether this run is judged as a sky run.</summary>
    public SkyBench Sky => sky;

    /// <summary>Whether the measurement has begun: the frames before it are the game loading and settling.</summary>
    public bool Measuring => _processBytesAtStart >= 0;

    /// <summary>
    /// A sky run only, once a frame just before the jobs are handed out: sends the worker probe and takes the wait
    /// of the one before, counted as the sky's if a worker had a slice of it at any time the probe was out.
    /// </summary>
    public void Probe(JobSystem jobs, bool skyWorking)
    {
        if (sky == SkyBench.None || !Measuring || Finished)
            return;
        _probeSky |= skyWorking;
        var waited = _probe.Turn(jobs);
        if (waited < 0f)
            return;
        _probes++;
        if (_probeSky)
            _skyWaitMs = MathF.Max(_skyWaitMs, waited);
        else
            _quietWaitMs = MathF.Max(_quietWaitMs, waited);
        _probeSky = skyWorking;
    }

    public bool Finished => _elapsedMs >= seconds * 1000.0 || _frames == _frameMs.Length;

    /// <summary>
    /// True once for each resize the run was asked to make (<c>--bench-resize</c>), evenly spaced over the
    /// measurement and never in its last frames, so that the rebuilding a resize causes is measured whole.
    /// </summary>
    public bool ResizeDue() => Due(ref _resizesAsked, 0.25);

    /// <summary>
    /// True once after each of those resizes, halfway to the next: the swapchain and the render targets are then
    /// rebuilt at the size they have. That is the rebuild of a swapchain that went out of date or changed present
    /// mode, and it measures a resize's work on a machine whose window manager will not resize the window.
    /// </summary>
    public bool RebuildDue() => Due(ref _rebuildsAsked, 0.75);

    private bool Due(ref int asked, double phase)
    {
        if (asked >= resizes || _processBytesAtStart < 0 || _elapsedMs < (asked + phase) * seconds * 1000.0 / resizes)
            return false;
        asked++;
        return true;
    }

    /// <summary>
    /// Adds the frame that just ended. <paramref name="swapchainRebuilds"/> and <paramref name="targetRebuilds"/>
    /// are the renderer's running counts; the report says how many fell inside the measurement.
    /// </summary>
    public void Record(FrameStats stats, int swapchainRebuilds, int targetRebuilds, bool skyWorking = false)
    {
        if (Finished)
            return;

        if (_processBytesAtStart < 0)
        {
            // An exact process-wide count pauses every thread, so it is taken only at the two ends of the run.
            _processBytesAtStart = GC.GetTotalAllocatedBytes(precise: true);
            _swapchainRebuildsAtStart = swapchainRebuilds;
            _targetRebuildsAtStart = targetRebuilds;
            return;
        }

        _swapchainRebuilds = swapchainRebuilds - _swapchainRebuildsAtStart;
        _targetRebuilds = targetRebuilds - _targetRebuildsAtStart;

        _frameMs[_frames++] = stats.LastFrameMs;
        _elapsedMs += stats.LastFrameMs;
        _threadBytes += stats.ThreadAllocatedBytes;
        if (stats.ThreadAllocatedBytes > 0)
            _allocatingFrames++;
        if (skyWorking)
        {
            _skyFrames++;
            _skyWorstMs = MathF.Max(_skyWorstMs, stats.LastFrameMs);
        }
        else
            _quietWorstMs = MathF.Max(_quietWorstMs, stats.LastFrameMs);
    }

    /// <summary>Prints the result and returns whether both targets were met.</summary>
    public bool Report(GraphicsDevice gpu, Swapchain swapchain, int moduleScans = 0, SkyBenchResult skyResult = default)
    {
        var processBytes = GC.GetTotalAllocatedBytes(precise: true) - _processBytesAtStart;
        var times = _frameMs.AsSpan(0, _frames);
        times.Sort();
        var average = _elapsedMs / _frames;
        var fps = 1000.0 / average;
        var p99 = times[Math.Min(_frames - 1, (int)(_frames * 0.99))];
        var worst = times[^1];
        var fpsOk = fpsNotJudged || fps >= TargetFps;
        // A jump makes the sectors it arrives in and names each sector it crosses: that memory is the world's, taken
        // with or without a sky. Such a run asks the sky for none of its own instead.
        var allocJudged = sky != SkyBench.Jump;
        var allocOk = !allocJudged || (_threadBytes == 0 && processBytes == 0);
        // A frame or a wait with the sky at work fails only when it is both long enough to be seen and clearly longer
        // than the same run's frames without: a busy machine lengthens both alike.
        var spikeOk = sky == SkyBench.None || _skyWorstMs <= MathF.Max(_quietWorstMs * SkyOverOthers, SpikeFloorMs);
        var sliceOk = sky == SkyBench.None || skyResult.LongestSliceMs <= skyResult.SliceLimitMs * 2f;
        var waitOk = sky == SkyBench.None || _skyWaitMs <= MathF.Max(_quietWaitMs * SkyOverOthers, skyResult.SliceLimitMs * 2f);
        var skyBytesOk = sky == SkyBench.None || skyResult.Bytes == 0;
        var skyDone = sky switch
        {
            SkyBench.Drift => skyResult.Bakes >= SkyBakesRequired && skyResult.StarSets >= 1,
            SkyBench.Jump => skyResult.Arrived && skyResult.ArrivalAway <= skyResult.RebakeSectors,
            _ => true,
        };
        var validationOk = GraphicsDevice.ValidationErrorCount == 0;
        var scansOk = moduleScans >= moduleScansWanted;
        // The forced rebuilds always happen, so a run that asked for them and did not measure them has failed. The
        // resizes are the window system's to grant: how many it granted is reported, not required.
        var resizeOk = _resizesAsked == resizes && _rebuildsAsked == resizes && _swapchainRebuilds >= resizes && _targetRebuilds >= resizes;
        var resized = Math.Max(0, _targetRebuilds - _rebuildsAsked);

        Console.WriteLine();
        Console.WriteLine("PROSPECT benchmark");
        Console.WriteLine($"  GPU                  {gpu.DeviceName}");
        Console.WriteLine($"  Resolution           {swapchain.Extent.Width}x{swapchain.Extent.Height}, {swapchain.PresentMode}");
        Console.WriteLine($"  Frames               {_frames} in {_elapsedMs / 1000.0:F1} s");
        Console.WriteLine($"  Average              {fps:F0} fps ({average:F3} ms){(fpsNotJudged ? "   (not judged)" : $"   target >= {TargetFps:F0}   {(fpsOk ? "PASS" : "FAIL")}")}");
        Console.WriteLine($"  99th percentile      {p99:F3} ms ({1000.0 / p99:F0} fps)");
        Console.WriteLine($"  Worst frame          {worst:F3} ms");
        if (_skyFrames > 0)
            Console.WriteLine($"  Worst, sky at work   {_skyWorstMs:F3} ms in {_skyFrames} frames with a worker on the sky; {_quietWorstMs:F3} ms in the others{(sky == SkyBench.None ? "" : $"   target <= {MathF.Max(_quietWorstMs * SkyOverOthers, SpikeFloorMs):F1}   {(spikeOk ? "PASS" : "FAIL")}")}");
        Console.WriteLine($"  Allocated, render    {_threadBytes} bytes in {_allocatingFrames} frames");
        Console.WriteLine($"  Allocated, process   {processBytes} bytes (all threads)   {(allocJudged ? $"target 0   {(allocOk ? "PASS" : "FAIL")}" : "(not judged: a jump makes and names the sectors it crosses)")}");
        if (sky != SkyBench.None)
        {
            Console.WriteLine($"  Sky, own memory      {skyResult.Bytes} bytes on any thread   target 0   {(skyBytesOk ? "PASS" : "FAIL")}");
            Console.WriteLine($"  Sky, longest slice   {skyResult.LongestSliceMs:F2} ms on a worker   target <= {skyResult.SliceLimitMs * 2f:F0}   {(sliceOk ? "PASS" : "FAIL")}");
            Console.WriteLine($"  Sky, worker wait     {_skyWaitMs:F2} ms at most for other work with the sky at work; {_quietWaitMs:F2} ms without ({_probes} probes)   target <= {MathF.Max(_quietWaitMs * SkyOverOthers, skyResult.SliceLimitMs * 2f):F1}   {(waitOk ? "PASS" : "FAIL")}");
            Console.WriteLine(sky == SkyBench.Drift
                ? $"  Sky, measured        {skyResult.Bakes} bakes, {skyResult.StarSets} star sets   target >= {SkyBakesRequired} and 1   {(skyDone ? "PASS" : "FAIL")}"
                : $"  Sky, at arrival      {(skyResult.Arrived ? $"baked {skyResult.ArrivalAway:F2} sectors from the camera" : "the jump did not end")}   target <= {skyResult.RebakeSectors:F2}   {(skyDone ? "PASS" : "FAIL")}");
        }
        Console.WriteLine($"  Gen-0 collections    {GC.CollectionCount(0) - _gen0AtStart}");
        Console.WriteLine($"  Rebuilt, measured    swapchain {_swapchainRebuilds}, render targets {_targetRebuilds}{(resizes > 0 ? $"   target >= {resizes} each (forced)   {(resizeOk ? "PASS" : "FAIL")}" : "")}");
        if (resizes > 0)
            Console.WriteLine($"  Resized, measured    {resized} times for {resizes} asked{(resized < resizes ? "   (the window manager kept the window's size)" : "")}");
        if (moduleScansWanted > 0)
            Console.WriteLine($"  Module scans         {moduleScans} completed   target >= {moduleScansWanted}   {(scansOk ? "PASS" : "FAIL")}");
        Console.WriteLine($"  Validation           {(gpu.ValidationEnabled ? $"{GraphicsDevice.ValidationErrorCount} errors" : "layers not active")}   {(validationOk ? "PASS" : "FAIL")}");
        Console.WriteLine();
        return fpsOk && allocOk && validationOk && resizeOk && scansOk && spikeOk && sliceOk && waitOk && skyBytesOk && skyDone;
    }
}
