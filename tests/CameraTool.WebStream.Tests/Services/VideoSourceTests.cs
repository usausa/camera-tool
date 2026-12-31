namespace CameraTool.WebStream.Services;

using CameraTool.WebStream.Components;
using CameraTool.WebStream.Settings;

using Microsoft.Extensions.Logging.Abstractions;

public sealed class VideoSourceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly TestCameraProvider cameras = new();

    //--------------------------------------------------------------------------------
    // Capture
    //--------------------------------------------------------------------------------

    [Fact]
    public async Task CaptureStartsAgainAfterFailure()
    {
        // Arrange
        using var source = CreateSource();
        await source.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(WaitFor(source, static x => x.IsRunning));
        var first = cameras.Capture!;

        // Act
        first.Fail("Camera was unplugged.");

        // Assert
        Assert.True(WaitFor(source, x => x.IsRunning && !ReferenceEquals(cameras.Capture, first)));
        Assert.True(first.IsDisposed);
        Assert.Null(source.ErrorMessage);
        await source.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    //--------------------------------------------------------------------------------
    // Frame
    //--------------------------------------------------------------------------------

    [Fact]
    public async Task HandlerExceptionDoesNotStopOtherHandlers()
    {
        // Arrange
        using var source = CreateSource();
        var frames = 0;
        source.FrameCaptured += static (_, _) => throw new InvalidOperationException("Handler failed.");
        source.FrameCaptured += (_, _) => Interlocked.Increment(ref frames);

        // Act
        await source.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        // Assert
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref frames) >= 3, Timeout));
        await source.StopAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    //--------------------------------------------------------------------------------
    // Helper
    //--------------------------------------------------------------------------------

    private static bool WaitFor(VideoSource source, Func<VideoSource, bool> condition) => SpinWait.SpinUntil(() => condition(source), Timeout);

    private VideoSource CreateSource() =>
        new(NullLogger<VideoSource>.Instance, new CameraSettings { Width = TestCameraProvider.Width, Height = TestCameraProvider.Height, Fps = TestCameraProvider.FrameRate }, cameras);
}
