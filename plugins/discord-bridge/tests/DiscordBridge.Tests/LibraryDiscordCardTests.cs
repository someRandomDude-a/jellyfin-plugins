using System.Reflection;
using System.Text.Json;
using Jellyfin.LibraryNotifications;
using Jellyfin.Plugin.DiscordBridge;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using Xunit;

namespace DiscordBridge.Tests;

public sealed class LibraryDiscordCardTests
{
    [Theory]
    [InlineData("episode", "Disposable series · Season 1, episode 2\nSynthetic episode", "**Disposable series · Season 1, episode 2**\nSynthetic episode", 0x5865F2u)]
    [InlineData("movie", "Disposable movie (2030)", "**Disposable movie \\(2030\\)**", 0x248046u)]
    public void SharedCardContainsMediaOnlyAndCannotExposeAudienceOrInjectedTitle(string kind, string body, string description, uint color)
    {
        var user = Guid.NewGuid(); var item = Guid.NewGuid(); var library = Guid.NewGuid();
        var notice = new LibraryNotice(Guid.NewGuid(), item, [library], kind, "Requested by private-user", body, DateTimeOffset.UtcNow, [user]);
        foreach (var hasArtwork in new[] { false, true })
        {
            var card = LibraryDiscordCard.Create(notice, hasArtwork);
            Assert.Equal(kind == "episode" ? "New episode available" : "New movie available", card.Title);
            Assert.Equal(description, card.Description);
            Assert.Equal(color, card.Color?.RawValue);
            Assert.Equal(notice.OccurredAt, card.Timestamp);
            Assert.Null(card.Author); Assert.Null(card.Footer); Assert.Null(card.Url);
            Assert.Equal(hasArtwork && kind == "episode" ? "attachment://artwork.jpg" : null, card.Image?.Url);
            Assert.Equal(hasArtwork && kind == "movie" ? "attachment://artwork.jpg" : null, card.Thumbnail?.Url);
            var serialized = JsonSerializer.Serialize(card);
            foreach (var value in new[] { user.ToString(), item.ToString(), library.ToString(), notice.Id.ToString(), "private-user" }) Assert.DoesNotContain(value, serialized);
        }
    }
    [Fact]
    public void MetadataCannotForgeMentionsOrMarkdownIdentityFields()
    {
        var notice = new LibraryNotice(Guid.NewGuid(), Guid.NewGuid(), [], "movie", "unused", "**Requested by** <@123456789> @everyone", DateTimeOffset.UtcNow, []);
        var card = LibraryDiscordCard.Create(notice);
        Assert.DoesNotContain('@', card.Description); Assert.Contains('＠', card.Description);
        Assert.Contains("\\*\\*Requested by\\*\\*", card.Description);
        Assert.Empty(card.Fields);
    }

    [Fact]
    public void SavedTemplateFormatsOnlySharedMediaWithAnApprovedAttachment()
    {
        const string template = """
            {"title":"Fresh {{kind}}","description":"**{{title}}**\n{{details}}","color":16711680,
             "author":{"name":"Library"},"footer":{"text":"{{announcement}}"},
             "fields":[{"name":"Type","value":"{{kind}}","inline":true}],
             "timestamp":"{{addedAt}}","image":{"url":"{{artwork}}"}}
            """;
        BridgeStore.Validate(new Configuration { LibraryEmbedTemplateV1 = template });
        var notice = new LibraryNotice(Guid.NewGuid(), Guid.NewGuid(), [], "episode", "Private event label",
            "Example series\n<@12345> **Episode**", DateTimeOffset.UtcNow, []);
        var card = LibraryDiscordCard.Create(notice, hasArtwork: true, template);
        Assert.Equal("Fresh Episode", card.Title);
        Assert.Equal("Library", card.Author?.Name);
        Assert.Equal("New episode available", card.Footer?.Text);
        Assert.Equal("Episode", Assert.Single(card.Fields).Value);
        Assert.Equal(0xff0000u, card.Color?.RawValue);
        Assert.Equal(notice.OccurredAt, card.Timestamp);
        Assert.Equal("attachment://artwork.jpg", card.Image?.Url);
        Assert.DoesNotContain('@', card.Description);
        Assert.DoesNotContain("Private event label", JsonSerializer.Serialize(card));
        Assert.Null(LibraryDiscordCard.Create(notice, hasArtwork: false, template).Image);
    }

    [Theory]
    [InlineData("""{"title":"{{audience}}"}""")]
    [InlineData("""{"title":"name","thumbnail":{"url":"https://example.invalid/image"}}""")]
    [InlineData("""{"title":"name","title":"another"}""")]
    [InlineData("""{"title":"name","allowed_mentions":{"parse":["everyone"]}}""")]
    [InlineData("""{"fields":[{"name":"Details","value":"{{details}}"}]}""")]
    public void InvalidEmbedSettingsDoNotAdvanceRevision(string template)
    {
        var folder = Directory.CreateTempSubdirectory("discord-template-");
        try
        {
            var store = new BridgeStore(folder.FullName);
            Assert.ThrowsAny<ArgumentException>(() => store.Save(new() { LibraryEmbedTemplateV1 = template }, 0, null, false));
            Assert.Equal(0, store.Read().Revision);
            Assert.Null(store.Read().Settings.LibraryEmbedTemplateV1);
        }
        finally { folder.Delete(recursive: true); }
    }

    public class ImageProcessorProbe : DispatchProxy
    {
        public ImageDimensions Dimensions { get; set; } = new(640, 360);
        public string Output { get; set; } = "";
        public ImageProcessingOptions? Options { get; private set; }

        protected override object Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetImageDimensions") return Dimensions;
            if (method?.Name != "ProcessImage" || args is not [ImageProcessingOptions options])
                throw new NotSupportedException();
            Options = options;
            return Task.FromResult((Output, "image/jpeg", DateTime.UtcNow));
        }
    }

    [Theory]
    [InlineData("local", true)]
    [InlineData("remote", false)]
    [InlineData("oversized pixels", false)]
    [InlineData("original output", true)]
    [InlineData("oversized output", true)]
    public async Task ArtworkRequiresBoundedLocalPrimaryImageAndReprocessedJpeg(string scenario, bool encodes)
    {
        var folder = Directory.CreateTempSubdirectory("discord-art-");
        try
        {
            var source = Path.Combine(folder.FullName, "local-primary.jpg");
            var output = Path.Combine(folder.FullName, "resized.jpg");
            byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
            await File.WriteAllBytesAsync(source, jpeg);
            await File.WriteAllBytesAsync(output, scenario == "oversized output" ? new byte[500_001] : jpeg);
            var movie = new Movie { Id = Guid.NewGuid(), ImageInfos = [
                new() { Type = ImageType.Primary, Path = scenario == "remote" ? "https://example.invalid/primary.jpg" : source }
            ] };
            var processor = DispatchProxy.Create<IImageProcessor, ImageProcessorProbe>();
            var probe = (ImageProcessorProbe)(object)processor;
            probe.Output = scenario == "original output" ? source : output;
            if (scenario == "oversized pixels") probe.Dimensions = new(8192, 8192);

            var result = await LibraryDiscordArtwork.RenderAsync(movie, processor, default);

            if (scenario == "local") Assert.Equal(jpeg, result); else Assert.Null(result);
            Assert.Equal(encodes, probe.Options is not null);
            if (probe.Options is { } options)
            {
                Assert.Same(movie, options.Item);
                Assert.Equal(576, options.MaxWidth);
                Assert.Equal(324, options.MaxHeight);
                Assert.Equal(ImageFormat.Jpg, Assert.Single(options.SupportedOutputFormats));
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
