namespace CameraTool.Capture;

using System.Runtime.InteropServices;

using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

public static class VideoDeviceCatalog
{
    public static async Task<IReadOnlyList<VideoDevice>> GetDevicesAsync()
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync().AsTask().ConfigureAwait(false);
        var devices = new List<VideoDevice>();
        foreach (var group in groups)
        {
            if (!IsColorCamera([.. group.SourceInfos.Select(static x => x.SourceKind)]))
            {
                continue;
            }

            var device = await GetDeviceAsync(group).ConfigureAwait(false);
            if ((device.Formats.Count > 0) || (device.ErrorMessage is not null))
            {
                devices.Add(device);
            }
        }

        return devices;
    }

    internal static bool IsColorCamera(IReadOnlyCollection<MediaFrameSourceKind> kinds) =>
        kinds.Contains(MediaFrameSourceKind.Color) && kinds.All(static x => x is MediaFrameSourceKind.Color or MediaFrameSourceKind.Custom);

    private static async Task<VideoDevice> GetDeviceAsync(MediaFrameSourceGroup group)
    {
        using var capture = new MediaCapture();
        try
        {
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = group,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                StreamingCaptureMode = StreamingCaptureMode.Video
            }).AsTask().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            return new VideoDevice(group.Id, group.DisplayName, []) { ErrorMessage = ex.Message };
        }

        var source = capture.FrameSources.Values.FirstOrDefault(static x => x.Info.SourceKind == MediaFrameSourceKind.Color);
        return new VideoDevice(group.Id, group.DisplayName, source is null ? [] : GetFormats(source));
    }

    private static IReadOnlyList<VideoFormat> GetFormats(MediaFrameSource source) =>
    [
        .. source.SupportedFormats
            .Select(FormatHelper.ToVideoFormat)
            .Where(static x => x.PixelFormat != VideoPixelFormat.Unknown)
            .Distinct()
            .OrderBy(static x => x.PixelFormat)
            .ThenBy(static x => x.Width * x.Height)
            .ThenBy(static x => x.FrameRate)
    ];
}
