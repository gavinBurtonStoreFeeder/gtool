using System.Diagnostics;
using System.Net.Http.Headers;

namespace Gavin.Plugins.UploadImage;

public sealed record GhResult(int ExitCode, string Stdout, string Stderr);

public interface IGitHubRunner
{
    Task<GhResult> RunAsync(params string[] args);
}

public sealed class GhCliRunner : IGitHubRunner
{
    private const string GhExe = @"C:\Program Files\GitHub CLI\gh.exe";

    public async Task<GhResult> RunAsync(params string[] args)
    {
        var psi = new ProcessStartInfo(GhExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return new GhResult(proc.ExitCode, stdout, stderr);
    }
}

public sealed record AssetUpload(bool Ok, string AssetUrl, string Error);

public sealed record AssetFetch(bool Ok, string ContentType, string Error);

public interface IGitHubUploads
{
    Task<AssetUpload> UploadAssetAsync(string repositoryId, string fileName, string contentType, byte[] content, string token);

    Task<AssetFetch> FetchAssetAsync(string assetUrl, string token);
}

public sealed class GitHubUploadsClient : IGitHubUploads, IDisposable
{
    private const string UploadsEndpoint = "https://uploads.github.com/user-attachments/assets";
    private const string ApiVersionHeader = "X-GitHub-Api-Version";
    private const string ApiVersion = "2022-11-28";

    private readonly HttpClient _client = new();

    public async Task<AssetUpload> UploadAssetAsync(string repositoryId, string fileName, string contentType, byte[] content, string token)
    {
        var url = $"{UploadsEndpoint}?name={Uri.EscapeDataString(fileName)}&content_type={Uri.EscapeDataString(contentType)}&repository_id={Uri.EscapeDataString(repositoryId)}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add(ApiVersionHeader, ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("gavin-upload-image", "1.0"));
        request.Content = new ByteArrayContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            return new AssetUpload(false, "", $"HTTP {(int)response.StatusCode} from the uploads endpoint: {UploadImagePlugin.FirstLine(body)}");

        var assetUrl = UploadImagePlugin.ParseAssetUrl(body);
        return assetUrl is null
            ? new AssetUpload(false, "", $"the uploads endpoint returned no asset url: {UploadImagePlugin.FirstLine(body)}")
            : new AssetUpload(true, assetUrl, "");
    }

    public async Task<AssetFetch> FetchAssetAsync(string assetUrl, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, assetUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("gavin-upload-image", "1.0"));

        using var response = await _client.SendAsync(request);

        if (!response.IsSuccessStatusCode)
            return new AssetFetch(false, "", $"HTTP {(int)response.StatusCode} reading the asset back");

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        return mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            ? new AssetFetch(true, mediaType, "")
            : new AssetFetch(false, mediaType, $"the asset read back as '{mediaType}' rather than an image");
    }

    public void Dispose() => _client.Dispose();
}
