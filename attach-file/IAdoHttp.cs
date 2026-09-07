using System.Net.Http.Headers;
using System.Text;

namespace Gavin.Plugins.AttachFile;

public sealed record UploadResult(bool Ok, string AttachmentUrl, string Error);

public sealed record RelationResult(bool Ok, string Error);

public interface IAdoHttp
{
    Task<UploadResult> UploadAttachmentAsync(string org, string fileName, byte[] content, string token);

    Task<RelationResult> AddAttachedFileRelationAsync(string org, string workItemId, string attachmentUrl, string? comment, string token);
}

public sealed class AdoHttpClient : IAdoHttp, IDisposable
{
    private const string ApiVersion = "7.1";

    private readonly HttpClient _client = new();

    public async Task<UploadResult> UploadAttachmentAsync(string org, string fileName, byte[] content, string token)
    {
        var url = $"{org.TrimEnd('/')}/_apis/wit/attachments?fileName={Uri.EscapeDataString(fileName)}&api-version={ApiVersion}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new ByteArrayContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            return new UploadResult(false, "", $"HTTP {(int)response.StatusCode} from the attachments API: {AttachFilePlugin.FirstLine(body)}");

        var attachmentUrl = AttachFilePlugin.ParseAttachmentUrl(body);
        return attachmentUrl is null
            ? new UploadResult(false, "", "the attachments API returned no url")
            : new UploadResult(true, attachmentUrl, "");
    }

    public async Task<RelationResult> AddAttachedFileRelationAsync(string org, string workItemId, string attachmentUrl, string? comment, string token)
    {
        var url = $"{org.TrimEnd('/')}/_apis/wit/workitems/{workItemId}?api-version={ApiVersion}";
        var payload = AttachFilePlugin.BuildRelationPatch(attachmentUrl, comment);

        using var request = new HttpRequestMessage(HttpMethod.Patch, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(payload, Encoding.UTF8);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json-patch+json");

        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        return response.IsSuccessStatusCode
            ? new RelationResult(true, "")
            : new RelationResult(false, $"HTTP {(int)response.StatusCode} adding the relation: {AttachFilePlugin.FirstLine(body)}");
    }

    public void Dispose() => _client.Dispose();
}
