namespace CameraTool.WebStream.Services;

using CameraTool.Capture;
using CameraTool.Vision;
using CameraTool.WebStream.Components;
using CameraTool.WebStream.Settings;

public sealed class VideoSource : IHostedService, IDisposable
{
    private const double FrameRateTolerance = 0.5;

    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly ILogger<VideoSource> log;

    private readonly CameraSettings settings;

    private readonly ICameraProvider cameras;

    private readonly CancellationTokenSource stopping = new();

    private readonly LatencyCounter captureLatency = new();

    private Task? captureTask;

    private long capturedFrames;

    private bool handlerFailed;

    // Raised on the capture thread, the frame is valid only while the handler runs
    public event EventHandler<FrameCapturedEventArgs>? FrameCaptured;

    public VideoDevice? Device { get; private set; }

    public VideoFormat? Format { get; private set; }

    public bool IsRunning { get; private set; }

    public string? ErrorMessage { get; private set; }

    public long CapturedFrames => Interlocked.Read(ref capturedFrames);

    public VideoSource(ILogger<VideoSource> log, CameraSettings settings, ICameraProvider cameras)
    {
        this.log = log;
        this.settings = settings;
        this.cameras = cameras;
    }

    public void Dispose()
    {
        stopping.Cancel();
        stopping.Dispose();
    }

    //--------------------------------------------------------------------------------
    // Hosted service
    //--------------------------------------------------------------------------------

    public Task StartAsync(CancellationToken cancellationToken)
    {
        captureTask = RunAsync(stopping.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await stopping.CancelAsync();
        if (captureTask is not null)
        {
            await captureTask.WaitAsync(cancellationToken);
        }
    }

    //--------------------------------------------------------------------------------
    // Capture
    //--------------------------------------------------------------------------------

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await CaptureAsync(cancellationToken);
            await Task.Delay(RetryInterval, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task CaptureAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<VideoDevice> devices;
#pragma warning disable CA1031
        try
        {
            devices = await cameras.GetDevicesAsync();
        }
        catch (Exception ex)
        {
            if (ChangeError(ex.Message))
            {
                log.ErrorCameraEnumerationFailed(ex);
            }

            return;
        }
#pragma warning restore CA1031

        if (ErrorMessage is null)
        {
            log.InfoCameraDevices(devices.Count);
        }

        var device = String.IsNullOrEmpty(settings.Name)
            ? (devices.FirstOrDefault(static x => x.ErrorMessage is null) ?? (devices.Count > 0 ? devices[0] : null))
            : devices.FirstOrDefault(x => String.Equals(x.Name, settings.Name, StringComparison.OrdinalIgnoreCase));
        if (device is null)
        {
            if (ChangeError("Camera not found."))
            {
                log.WarnCameraNotFound(settings.Name);
            }

            return;
        }

        if (device.ErrorMessage is not null)
        {
            if (ChangeError(device.ErrorMessage))
            {
                log.WarnCameraUnavailable(device.Name, device.ErrorMessage);
            }

            return;
        }

        if (FindPreferredFormat(device) is not { } format)
        {
            if (ChangeError("Camera format not supported."))
            {
                log.WarnCameraFormatNotFound(device.Name, String.Create(CultureInfo.InvariantCulture, $"{settings.Format} {settings.Width}x{settings.Height} {settings.Fps}fps"));
            }

            return;
        }

#pragma warning disable CA1031
        try
        {
            await CaptureAsync(device, format, cancellationToken);
        }
        catch (Exception ex)
        {
            if (ChangeError(ex.Message))
            {
                log.ErrorCameraStartFailed(ex, device.Name, format.ToString());
            }
        }
#pragma warning restore CA1031
    }

    private bool ChangeError(string message)
    {
        if (ErrorMessage == message)
        {
            return false;
        }

        ErrorMessage = message;
        return true;
    }

    private VideoFormat? FindPreferredFormat(VideoDevice device)
    {
        foreach (var format in device.Formats)
        {
            if ((format.PixelFormat == settings.Format) &&
                (format.Width == settings.Width) &&
                (format.Height == settings.Height) &&
                (Math.Abs(format.FrameRate - settings.Fps) < FrameRateTolerance))
            {
                return format;
            }
        }

        return null;
    }

    private async Task CaptureAsync(VideoDevice device, VideoFormat format, CancellationToken cancellationToken)
    {
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Native output, converted by the consumer
        await using (var video = cameras.CreateCapture(device.Id))
        {
            video.FrameCaptured += OnFrameCaptured;
            video.Failed += (_, e) =>
            {
                log.ErrorCameraFailed(e.Message, e.Code);
                ErrorMessage = e.Message;
                failed.TrySetResult();
            };
            await video.OpenAsync(format);
            await video.StartAsync();

            Device = device;
            Format = format;
            IsRunning = true;
            ErrorMessage = null;
            log.InfoCameraStarted(device.Name, format.ToString(), video.OutputPixelFormat.ToString());

            await failed.Task.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            IsRunning = false;
        }

        log.InfoCameraStopped();
    }

    //--------------------------------------------------------------------------------
    // Statistics
    //--------------------------------------------------------------------------------

    public LatencySnapshot TakeCaptureLatency() => captureLatency.Take();

    //--------------------------------------------------------------------------------
    // Frame
    //--------------------------------------------------------------------------------

    private void OnFrameCaptured(object? sender, FrameCapturedEventArgs e)
    {
        var frame = e.Frame;
        captureLatency.Add(frame.ArrivalTime - frame.CaptureTime);
        Interlocked.Increment(ref capturedFrames);

        RaiseFrameCaptured(e);
    }

    private void RaiseFrameCaptured(FrameCapturedEventArgs e)
    {
        var failed = false;
        foreach (var handler in Delegate.EnumerateInvocationList(FrameCaptured))
        {
#pragma warning disable CA1031
            try
            {
                handler(this, e);
            }
            catch (Exception ex)
            {
                failed = true;
                if (!handlerFailed)
                {
                    log.ErrorFrameHandlerFailed(ex);
                }
            }
#pragma warning restore CA1031
        }

        handlerFailed = failed;
    }
}
