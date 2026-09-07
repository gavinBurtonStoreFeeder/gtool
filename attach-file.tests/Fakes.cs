using System.Text.Json;
using Gavin.Plugins.AttachFile;

namespace Gavin.Plugins.AttachFile.Tests;

public sealed class FakeAzRunner : IAzRunner
{
    private readonly Func<string[], AzResult> _handler;

    public List<string[]> Calls { get; } = [];

    public FakeAzRunner(Func<string[], AzResult> handler)
    {
        _handler = handler;
    }

    public Task<AzResult> RunAsync(params string[] args)
    {
        Calls.Add(args);
        return Task.FromResult(_handler(args));
    }

    public static bool IsShow(string[] args) =>
        args.Length > 2 && args[0] == "boards" && args[1] == "work-item" && args[2] == "show";

    public static bool IsToken(string[] args) =>
        args.Length > 1 && args[0] == "account" && args[1] == "get-access-token";
}

public sealed record UploadCall(string FileName, byte[] Content);

public sealed record RelationCall(string WorkItemId, string AttachmentUrl, string? Comment);

public sealed class FakeAdoHttp : IAdoHttp
{
    public List<UploadCall> Uploads { get; } = [];
    public List<RelationCall> Relations { get; } = [];

    public UploadResult UploadResponse { get; set; } = new(true, "https://dev.azure.com/storefeeder/_apis/wit/attachments/abc-123", "");
    public RelationResult RelationResponse { get; set; } = new(true, "");

    public int WriteCount => Uploads.Count + Relations.Count;

    public Task<UploadResult> UploadAttachmentAsync(string org, string fileName, byte[] content, string token)
    {
        Uploads.Add(new UploadCall(fileName, content));
        return Task.FromResult(UploadResponse);
    }

    public Task<RelationResult> AddAttachedFileRelationAsync(string org, string workItemId, string attachmentUrl, string? comment, string token)
    {
        Relations.Add(new RelationCall(workItemId, attachmentUrl, comment));
        return Task.FromResult(RelationResponse);
    }
}

public static class Json
{
    public const string TokenResponse = """{"accessToken":"a-token","expiresOn":"2026-09-07 18:00:00.000000"}""";

    public static string WorkItem(params (string Name, long Size)[] attachments)
    {
        var payload = new
        {
            id = 124117,
            fields = new Dictionary<string, object>
            {
                ["System.Title"] = "A work item",
                ["System.WorkItemType"] = "Bug",
            },
            relations = attachments.Select(attachment => new
            {
                rel = "AttachedFile",
                url = $"https://dev.azure.com/storefeeder/_apis/wit/attachments/{Guid.NewGuid()}",
                attributes = new { name = attachment.Name, resourceSize = attachment.Size },
            }).ToArray(),
        };

        return JsonSerializer.Serialize(payload);
    }
}
