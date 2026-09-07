using System.Text;
using System.Text.Json;
using FluentAssertions;
using Gavin.Plugins.AttachFile;
using Xunit;

namespace Gavin.Plugins.AttachFile.Tests;

public class AttachFilePluginTests : IDisposable
{
    private readonly List<string> _tempFiles = [];

    private string TempFile(string name, string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"attach-file-tests-{Guid.NewGuid():N}-{name}");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in _tempFiles)
            File.Delete(path);
    }

    [Theory]
    [InlineData("124117", "124117")]
    [InlineData("#124117", "124117")]
    [InlineData("AB#124117", "124117")]
    [InlineData("ab#124117", "124117")]
    [InlineData("https://dev.azure.com/storefeeder/Proj/_workitems/edit/124117", "124117")]
    [InlineData("https://dev.azure.com/storefeeder/Proj/_workitems/edit/124117/", "124117")]
    [InlineData("https://dev.azure.com/storefeeder/Proj/_workitems/edit/124117?x=1", "124117")]
    public void NormaliseId_accepts_every_form_an_agent_might_paste(string input, string expected) =>
        AttachFilePlugin.NormaliseId(input).Should().Be(expected);

    [Fact]
    public void ParseExistingAttachments_reads_name_and_size_and_ignores_other_relations()
    {
        const string json = """
            {
              "relations": [
                { "rel": "System.LinkTypes.Hierarchy-Reverse", "url": "https://x/_apis/wit/workItems/99" },
                { "rel": "AttachedFile", "url": "https://x/_apis/wit/attachments/1", "attributes": { "name": "log.json", "resourceSize": 3744 } },
                { "rel": "ArtifactLink", "url": "vstfs:///Git/PullRequestId/x" }
              ]
            }
            """;

        AttachFilePlugin.ParseExistingAttachments(json)
            .Should().BeEquivalentTo([new ExistingAttachment("log.json", 3744)]);
    }

    [Fact]
    public void ParseExistingAttachments_survives_a_work_item_with_no_relations() =>
        AttachFilePlugin.ParseExistingAttachments("""{"id":1,"fields":{}}""").Should().BeEmpty();

    [Fact]
    public void ParseExistingAttachments_survives_junk() =>
        AttachFilePlugin.ParseExistingAttachments("not json").Should().BeEmpty();

    [Fact]
    public void IsAlreadyAttached_matches_on_name_and_size_ignoring_name_case()
    {
        List<ExistingAttachment> existing = [new("Log.json", 3744)];

        AttachFilePlugin.IsAlreadyAttached(existing, "log.json", 3744).Should().BeTrue();
        AttachFilePlugin.IsAlreadyAttached(existing, "log.json", 9999).Should().BeFalse();
        AttachFilePlugin.IsAlreadyAttached(existing, "other.json", 3744).Should().BeFalse();
    }

    [Fact]
    public void BuildRelationPatch_is_an_add_of_an_AttachedFile_relation()
    {
        var patch = AttachFilePlugin.BuildRelationPatch("https://x/_apis/wit/attachments/1", null);

        using var doc = JsonDocument.Parse(patch);
        var operation = doc.RootElement.EnumerateArray().Single();

        operation.GetProperty("op").GetString().Should().Be("add");
        operation.GetProperty("path").GetString().Should().Be("/relations/-");
        operation.GetProperty("value").GetProperty("rel").GetString().Should().Be("AttachedFile");
        operation.GetProperty("value").GetProperty("url").GetString().Should().Be("https://x/_apis/wit/attachments/1");
        operation.GetProperty("value").TryGetProperty("attributes", out _).Should().BeFalse();
    }

    [Fact]
    public void BuildRelationPatch_carries_the_comment_when_one_is_given()
    {
        var patch = AttachFilePlugin.BuildRelationPatch("https://x/1", "Live log for 5de71ce9");

        using var doc = JsonDocument.Parse(patch);
        doc.RootElement.EnumerateArray().Single()
            .GetProperty("value").GetProperty("attributes").GetProperty("comment").GetString()
            .Should().Be("Live log for 5de71ce9");
    }

    [Fact]
    public void ParseAccessToken_and_ParseAttachmentUrl_read_their_fields()
    {
        AttachFilePlugin.ParseAccessToken(Json.TokenResponse).Should().Be("a-token");
        AttachFilePlugin.ParseAttachmentUrl("""{"id":"abc","url":"https://x/1"}""").Should().Be("https://x/1");
        AttachFilePlugin.ParseAccessToken("nope").Should().BeNull();
        AttachFilePlugin.ParseAttachmentUrl("nope").Should().BeNull();
    }

    [Fact]
    public async Task A_dry_run_writes_nothing()
    {
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(_ => new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);
        var path = TempFile("log.json", "{}");

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: false, dryRun: true);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.WouldUpload);
        http.WriteCount.Should().Be(0);
        az.Calls.Any(FakeAzRunner.IsToken).Should().BeFalse();
    }

    [Fact]
    public async Task A_file_of_the_same_name_and_size_is_skipped_and_nothing_is_uploaded()
    {
        var http = new FakeAdoHttp();
        var path = TempFile("log.json", "{}");
        var size = new FileInfo(path).Length;
        var az = new FakeAzRunner(_ => new AzResult(0, Json.WorkItem((Path.GetFileName(path), size)), ""));
        var plugin = new AttachFilePlugin(az, http);

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: false, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.AlreadyAttached);
        http.WriteCount.Should().Be(0);
        az.Calls.Any(FakeAzRunner.IsToken).Should().BeFalse();
    }

    [Fact]
    public async Task Force_uploads_a_file_that_is_already_attached()
    {
        var http = new FakeAdoHttp();
        var path = TempFile("log.json", "{}");
        var size = new FileInfo(path).Length;
        var az = new FakeAzRunner(args => FakeAzRunner.IsToken(args)
            ? new AzResult(0, Json.TokenResponse, "")
            : new AzResult(0, Json.WorkItem((Path.GetFileName(path), size)), ""));
        var plugin = new AttachFilePlugin(az, http);

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: true, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.Uploaded);
        http.Uploads.Should().HaveCount(1);
        http.Relations.Should().HaveCount(1);
    }

    [Fact]
    public async Task An_unreadable_work_item_fails_without_uploading()
    {
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(_ => new AzResult(1, "", "TF401232: work item does not exist"));
        var plugin = new AttachFilePlugin(az, http);
        var path = TempFile("log.json", "{}");

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: false, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.Failed);
        outcomes.Single().Message.Should().Contain("could not read AB#124117");
        http.WriteCount.Should().Be(0);
    }

    [Fact]
    public async Task A_missing_access_token_fails_without_uploading()
    {
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(args => FakeAzRunner.IsToken(args)
            ? new AzResult(1, "", "please run az login")
            : new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);
        var path = TempFile("log.json", "{}");

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: false, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.Failed);
        outcomes.Single().Message.Should().Contain("access token");
        http.WriteCount.Should().Be(0);
    }

    [Fact]
    public async Task An_upload_that_is_not_linked_is_reported_as_an_orphan()
    {
        var path = TempFile("log.json", "{}");
        var http = new FakeAdoHttp { RelationResponse = new RelationResult(false, "HTTP 400 adding the relation: bad request") };
        var az = new FakeAzRunner(args => FakeAzRunner.IsToken(args)
            ? new AzResult(0, Json.TokenResponse, "")
            : new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: false, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.Failed);
        outcomes.Single().Message.Should().Contain("orphaned");
    }

    [Fact]
    public async Task A_patch_that_does_not_show_up_on_the_work_item_fails()
    {
        var path = TempFile("log.json", "{}");
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(args => FakeAzRunner.IsToken(args)
            ? new AzResult(0, Json.TokenResponse, "")
            : new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);

        var outcomes = await plugin.ApplyAsync("124117", [path], null, force: false, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.Failed);
        outcomes.Single().Message.Should().Contain($"does not list {Path.GetFileName(path)}");
    }

    [Fact]
    public async Task A_successful_attach_uploads_links_and_confirms()
    {
        var path = TempFile("log.json", "{\"a\":1}");
        var fileName = Path.GetFileName(path);
        var size = new FileInfo(path).Length;
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(args =>
        {
            if (FakeAzRunner.IsToken(args))
                return new AzResult(0, Json.TokenResponse, "");

            return new AzResult(0, http.Relations.Count > 0 ? Json.WorkItem((fileName, size)) : Json.WorkItem(), "");
        });
        var plugin = new AttachFilePlugin(az, http);

        var outcomes = await plugin.ApplyAsync("124117", [path], "a comment", force: false, dryRun: false);

        outcomes.Single().Kind.Should().Be(AttachOutcomeKind.Uploaded);
        http.Uploads.Single().FileName.Should().Be(fileName);
        http.Relations.Single().WorkItemId.Should().Be("124117");
        http.Relations.Single().Comment.Should().Be("a comment");
    }

    [Fact]
    public async Task No_file_argument_is_refused_without_reading_anything()
    {
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(_ => new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);

        var exitCode = await plugin.RunAsync(["124117"]);

        exitCode.Should().Be(1);
        az.Calls.Should().BeEmpty();
        http.WriteCount.Should().Be(0);
    }

    [Fact]
    public async Task A_path_that_does_not_exist_is_refused_before_any_call()
    {
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(_ => new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);

        var exitCode = await plugin.RunAsync(["124117", Path.Combine(Path.GetTempPath(), "definitely-not-here.json")]);

        exitCode.Should().Be(1);
        az.Calls.Should().BeEmpty();
        http.WriteCount.Should().Be(0);
    }

    [Fact]
    public async Task A_bad_work_item_id_is_refused_before_any_call()
    {
        var http = new FakeAdoHttp();
        var az = new FakeAzRunner(_ => new AzResult(0, Json.WorkItem(), ""));
        var plugin = new AttachFilePlugin(az, http);

        var exitCode = await plugin.RunAsync(["not-an-id", "whatever.json"]);

        exitCode.Should().Be(1);
        az.Calls.Should().BeEmpty();
        http.WriteCount.Should().Be(0);
    }

    [Fact]
    public void Describe_reports_bytes_under_a_kilobyte_and_kilobytes_above()
    {
        AttachFilePlugin.Describe(512).Should().Be("512 B");
        AttachFilePlugin.Describe(3744).Should().Be("3.7 KB");
    }
}
