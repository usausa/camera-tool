namespace CameraTool.Capture;

public sealed record VideoDevice(string Id, string Name, IReadOnlyList<VideoFormat> Formats)
{
    public string? ErrorMessage { get; init; }

    public override string ToString() => Name;
}
