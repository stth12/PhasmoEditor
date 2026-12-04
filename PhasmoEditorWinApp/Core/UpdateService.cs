using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace PhasmoEditor.Core;

public sealed record AvailableUpdate(Version InstalledVersion, Version Version, string Notes, Uri ReleasePage);

public sealed class UpdateService
{
    public const string Repository = "stth12/PhasmoEditor";
    public const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly HttpClient client;
    private readonly Version installed;
    private int started;
    public static Version InstalledVersion => typeof(UpdateService).Assembly.GetName().Version!;

    public UpdateService(HttpClient? client = null, Version? installed = null)
    { this.client = client ?? DefaultClient; this.installed = installed ?? InstalledVersion; }

    public async Task<AvailableUpdate?> CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            request.Headers.UserAgent.ParseAdd("PhasmoEditor/" + installed.ToString(3));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 262144) return null;
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            byte[] buffer = new byte[4096];
            int count;
            while ((count = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + count > 262144) return null;
                bytes.Write(buffer, 0, count);
            }
            return ParseRelease(bytes.ToArray(), installed);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or
            JsonException or FormatException or ArgumentException or InvalidOperationException)
        { return null; }
    }

    public static bool TryParseStableVersion(string? tag, out Version? version)
    {
        version = null;
        if (string.IsNullOrEmpty(tag)) return false;
        if (tag[0] is 'v' or 'V') tag = tag[1..];
        string[] parts = tag.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        int[] values = new int[4];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out values[i])) return false;
        version = new Version(values[0], values[1], values[2], values[3]);
        return true;
    }

    public static bool IsTrustedReleasePage(Uri? uri) => uri is { IsAbsoluteUri: true } &&
        uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && uri.IsDefaultPort &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        uri.AbsolutePath.StartsWith("/" + Repository + "/releases/tag/", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.Length > ("/" + Repository + "/releases/tag/").Length;

    public static AvailableUpdate? ParseRelease(ReadOnlyMemory<byte> json, Version installed)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False) return null;
        if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            !TryParseStableVersion(tag.GetString(), out var available)) return null;
        var current = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build), Math.Max(0, installed.Revision));
        if (available! <= current || !root.TryGetProperty("html_url", out var url) || url.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var page) || !IsTrustedReleasePage(page)) return null;
        string notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString()! : "";
        if (notes.Length > 1200) notes = notes[..1200] + "…";
        return new(current, available!, notes, page);
    }
}
