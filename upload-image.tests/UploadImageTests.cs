using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.UploadImage.Tests;

public sealed class FakeGitHubRunner : IGitHubRunner
{
    public List<string[]> Calls { get; } = [];

    public GhResult RepoResult { get; set; } = new(0, "419297497", "");

    public GhResult TokenResult { get; set; } = new(0, "a-token", "");

    public Task<GhResult> RunAsync(params string[] args)
    {
        Calls.Add(args);
        return Task.FromResult(args.Length > 0 && args[0] == "auth" ? TokenResult : RepoResult);
    }
}

public sealed class FakeGitHubUploads : IGitHubUploads
{
    public List<string> Uploaded { get; } = [];

    public List<string> Fetched { get; } = [];

    public AssetUpload UploadResult { get; set; } = new(true, "https://github.com/user-attachments/assets/abc", "");

    public AssetFetch FetchResult { get; set; } = new(true, "image/png", "");

    public Task<AssetUpload> UploadAssetAsync(string repositoryId, string fileName, string contentType, byte[] content, string token)
    {
        Uploaded.Add(fileName);
        return Task.FromResult(UploadResult);
    }

    public Task<AssetFetch> FetchAssetAsync(string assetUrl, string token)
    {
        Fetched.Add(assetUrl);
        return Task.FromResult(FetchResult);
    }
}

public sealed class UploadImageTests : IDisposable
{
    private readonly string _png = Path.Combine(Path.GetTempPath(), $"upload-image-test-{Guid.NewGuid():N}.png");

    public UploadImageTests() => File.WriteAllBytes(_png, [0x89, 0x50, 0x4E, 0x47]);

    public void Dispose()
    {
        if (File.Exists(_png))
            File.Delete(_png);
    }

    private static (UploadImagePlugin Plugin, FakeGitHubRunner Gh, FakeGitHubUploads Uploads) Build()
    {
        var gh = new FakeGitHubRunner();
        var uploads = new FakeGitHubUploads();
        return (new UploadImagePlugin(gh, uploads), gh, uploads);
    }

    [Fact]
    public async Task MissingRepoUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();

        var exit = await plugin.RunAsync([_png]);

        exit.Should().Be(1);
        uploads.Uploaded.Should().BeEmpty();
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task UnknownOptionUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();

        var exit = await plugin.RunAsync(["--repo=StoreFeeder/sfclassic", "--wat", _png]);

        exit.Should().Be(1);
        uploads.Uploaded.Should().BeEmpty();
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task BadRepoSlugUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();

        var exit = await plugin.RunAsync(["--repo=sfclassic", _png]);

        exit.Should().Be(1);
        uploads.Uploaded.Should().BeEmpty();
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task NoFileUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();

        var exit = await plugin.RunAsync(["--repo=StoreFeeder/sfclassic"]);

        exit.Should().Be(1);
        uploads.Uploaded.Should().BeEmpty();
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingFileUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();

        var exit = await plugin.RunAsync(["--repo=StoreFeeder/sfclassic", "C:/tmp/not-here-at-all.png"]);

        exit.Should().Be(1);
        uploads.Uploaded.Should().BeEmpty();
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnExtensionTheMapDoesNotCarryStillUploads()
    {
        var (plugin, _, uploads) = Build();
        var exotic = Path.ChangeExtension(_png, ".jxl");
        File.WriteAllBytes(exotic, [0x00, 0x01]);

        try
        {
            var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [exotic], null, false);

            outcomes[0].Kind.Should().Be(UploadOutcomeKind.Uploaded);
            uploads.Uploaded.Should().ContainSingle();
        }
        finally
        {
            File.Delete(exotic);
        }
    }

    [Theory]
    [InlineData("a.png", "image/png")]
    [InlineData("a.SVG", "image/svg+xml")]
    [InlineData("a.tiff", "image/tiff")]
    [InlineData("a.jxl", "application/octet-stream")]
    public void TheContentTypeComesFromTheExtension(string path, string expected) =>
        UploadImagePlugin.ContentTypeFor(path).Should().Be(expected);

    [Fact]
    public async Task CaptionWithSeveralFilesUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();
        var second = Path.Combine(Path.GetTempPath(), $"upload-image-test-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(second, [0x89, 0x50]);

        try
        {
            var exit = await plugin.RunAsync(["--repo=StoreFeeder/sfclassic", "--caption=one", _png, second]);

            exit.Should().Be(1);
            uploads.Uploaded.Should().BeEmpty();
            gh.Calls.Should().BeEmpty();
        }
        finally
        {
            File.Delete(second);
        }
    }

    [Fact]
    public async Task DryRunUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();

        var exit = await plugin.RunAsync(["--repo=StoreFeeder/sfclassic", _png, "--dry-run"]);

        exit.Should().Be(0);
        uploads.Uploaded.Should().BeEmpty();
        gh.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadsAndVerifies()
    {
        var (plugin, _, uploads) = Build();

        var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [_png], null, false);

        outcomes.Should().ContainSingle();
        outcomes[0].Kind.Should().Be(UploadOutcomeKind.Uploaded);
        outcomes[0].Url.Should().Be("https://github.com/user-attachments/assets/abc");
        uploads.Fetched.Should().ContainSingle();
    }

    [Fact]
    public async Task AnAssetThatDoesNotReadBackAsAnImageIsAFailure()
    {
        var (plugin, _, uploads) = Build();
        uploads.FetchResult = new AssetFetch(false, "text/html", "the asset read back as 'text/html' rather than an image");

        var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [_png], null, false);

        outcomes.Should().ContainSingle();
        outcomes[0].Kind.Should().Be(UploadOutcomeKind.Failed);
        outcomes[0].Markdown.Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedUploadIsNotVerified()
    {
        var (plugin, _, uploads) = Build();
        uploads.UploadResult = new AssetUpload(false, "", "HTTP 404 from the uploads endpoint");

        var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [_png], null, false);

        outcomes[0].Kind.Should().Be(UploadOutcomeKind.Failed);
        uploads.Fetched.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnreadableRepositoryUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();
        gh.RepoResult = new GhResult(1, "", "gh: Not Found");

        var outcomes = await plugin.ApplyAsync("StoreFeeder/nope", [_png], null, false);

        outcomes[0].Kind.Should().Be(UploadOutcomeKind.Failed);
        uploads.Uploaded.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEmptyTokenUploadsNothing()
    {
        var (plugin, gh, uploads) = Build();
        gh.TokenResult = new GhResult(0, "", "");

        var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [_png], null, false);

        outcomes[0].Kind.Should().Be(UploadOutcomeKind.Failed);
        uploads.Uploaded.Should().BeEmpty();
    }

    [Fact]
    public async Task TheCaptionBecomesTheAltText()
    {
        var (plugin, _, _) = Build();

        var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [_png], "Blocked page", false);

        outcomes[0].Markdown.Should().Be("![Blocked page](https://github.com/user-attachments/assets/abc)");
    }

    [Fact]
    public async Task WithoutACaptionTheFileNameIsTheAltText()
    {
        var (plugin, _, _) = Build();

        var outcomes = await plugin.ApplyAsync("StoreFeeder/sfclassic", [_png], null, false);

        outcomes[0].Markdown.Should().Be($"![{Path.GetFileNameWithoutExtension(_png)}](https://github.com/user-attachments/assets/abc)");
    }

    [Theory]
    [InlineData("{\"href\":\"https://x/1\"}", "https://x/1")]
    [InlineData("{\"url\":\"https://x/2\"}", "https://x/2")]
    [InlineData("{\"asset_url\":\"https://x/3\"}", "https://x/3")]
    public void TheAssetUrlIsReadFromWhicheverPropertyCarriesIt(string json, string expected) =>
        UploadImagePlugin.ParseAssetUrl(json).Should().Be(expected);

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"href\":\"\"}")]
    public void AResponseWithNoUsableUrlYieldsNone(string json) =>
        UploadImagePlugin.ParseAssetUrl(json).Should().BeNull();

    [Theory]
    [InlineData("StoreFeeder/sfclassic", true)]
    [InlineData("sfclassic", false)]
    [InlineData("a/b/c", false)]
    [InlineData("StoreFeeder/", false)]
    public void ARepoSlugIsOwnerThenName(string text, bool expected) =>
        UploadImagePlugin.IsRepoSlug(text).Should().Be(expected);
}
