using DeletionQueue.Core;

namespace DeletionQueue.Tests;

public sealed class ArrPathMappingTests
{
    [Theory]
    [InlineData("/movies/film/a.mkv", "/movies/film/a.mkv")]
    [InlineData("C:\\Media\\film.mkv", "C:/Media/film.mkv")]
    public void EmptyDefaultsPreserveExactPaths(string path, string expected) =>
        Assert.Equal(expected, ArrPathMappings.ToArr(path, []));

    [Fact]
    public void TranslationUsesWholePrefixAndPreservesRelativeIdentity()
    {
        ArrPathMapping[] rows = [new("/movies", "/jellyfin/media")];
        Assert.Equal("/movies/film/a.mkv", ArrPathMappings.ToArr("/jellyfin/media/film/a.mkv", rows));
        Assert.Equal("/jellyfin/medial/film/a.mkv", ArrPathMappings.ToArr("/jellyfin/medial/film/a.mkv", rows));
        Assert.Equal("/movies", ArrPathMappings.ToArr("/jellyfin/media", rows));
        Assert.Equal("/jellyfin/media2", ArrPathMappings.ToArr("/jellyfin/media2", rows));
    }

    [Fact]
    public void ScopeTranslatorRetainsItsValidatedSnapshotAcrossMappingEdits()
    {
        ArrPathMapping[] rows = [new("/movies", "/native")];
        var translate = ArrPathMappings.NativeTranslator(rows);
        rows[0] = new("/different", "/native");
        Assert.Equal("/movies/film.mkv", translate("/native/film.mkv"));
        Assert.Equal("/different/film.mkv", ArrPathMappings.ToArr("/native/film.mkv", rows));
        Assert.Throws<QueueException>(() => translate("/native/../escape"));
    }

    [Theory]
    [InlineData("/movies", "/movies/child", "/native-a", "/native-b")]
    [InlineData("/movies-a", "/movies-b", "/native", "/native/child")]
    [InlineData("/movies", "/movies", "/native-a", "/native-b")]
    [InlineData("/", "/movies", "/native-a", "/native-b")]
    public void OverlappingEitherDirectionIsRejected(string arrA, string arrB, string nativeA, string nativeB) =>
        Assert.Throws<QueueException>(() => ArrPathMappings.Validate([new(arrA, nativeA), new(arrB, nativeB)]));

    [Theory]
    [InlineData("../movies")]
    [InlineData("/movies/../escape")]
    [InlineData("/movies/./film")]
    [InlineData("//host/share")]
    [InlineData("/a//b")]
    [InlineData("https://host/media")]
    [InlineData("/a/\n/b")]
    public void UnsafePathIsRejected(string path) =>
        Assert.Throws<QueueException>(() => ArrPathMappings.ToArr(path, []));

    [Fact]
    public void EndpointEditsPreserveMappingsAndEmptyArrayExplicitlyClearsThem()
    {
        var saved = new ArrConnectionSettings { BaseUrl = "https://fixture.invalid", ApiKey = "synthetic", PathMappings = [new("/arr", "/native")] };
        var retained = ArrRemovalRules.Change(saved, new(0, saved.BaseUrl, null, false));
        Assert.Equal(saved.PathMappings, retained.PathMappings);
        Assert.Empty(ArrRemovalRules.Change(retained, new(1, saved.BaseUrl, null, false) { PathMappings = [] }).PathMappings);
        Assert.Equal(saved.PathMappings, ArrRemovalRules.Status(saved).PathMappings);
    }
}
