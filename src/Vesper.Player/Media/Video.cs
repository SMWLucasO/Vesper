namespace Vesper.Player;

public sealed record Video
{
    public const string Extensions = "*.mp4;*.m4v;*.mkv;*.webm;*.mov;*.avi;*.ts;*.m2ts;*.mts;*.mpg;*.mpeg;*.wmv;*.flv;*.3gp;*.ogv;*.vob";
    public string? FilePath { get; private init; }
    public Uri? Link { get; private init; }
    public CaptureTarget? Capture { get; private init; }
    public string Title { get; private init; } = "";
    public string Extension { get; private init; } = "";
    public long? Size { get; private init; }
    public bool IsPage => Link != null && !Supported(Extension);
    public bool IsYouTubePage => IsPage && Link!.IdnHost.TrimEnd('.') is { } host &&
        (host is "youtu.be" or "youtube.com" or "youtube-nocookie.com" ||
         host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
         host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase));

    private Video() { }

    public static Video FromCapture(CaptureTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Validate(allowPending: true);
        return new Video { Capture = target, Title = target.Label };
    }

    private static readonly HashSet<string> SupportedExtensions =
        Extensions.Split(';').Select(pattern => pattern[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool Supported(string ext) => SupportedExtensions.Contains(ext);

    public static Video Open(string path)
    {
        var file = new FileInfo(path);
        string ext = file.Extension.ToLowerInvariant();
        if (!Supported(ext)) throw new ArgumentException("Choose a video file, such as an MP4, MKV or MOV.");
        if (!file.Exists || file.Length == 0) throw new IOException("This video is missing or empty. Choose another file.");
        return new Video { FilePath = file.FullName, Extension = ext, Size = file.Length, Title = file.Name };
    }

    public static Video FromLink(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) ||
            url.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(url.UserInfo) || string.IsNullOrEmpty(url.Host))
            throw new ArgumentException("Paste a full http or https video link without a login.");
        var ext = Path.GetExtension(url.AbsolutePath).ToLowerInvariant();
        var name = Supported(ext) ? Uri.UnescapeDataString(Path.GetFileName(url.AbsolutePath)) : url.IdnHost;
        return new Video { Title = name, Link = url, Extension = ext };
    }
}
