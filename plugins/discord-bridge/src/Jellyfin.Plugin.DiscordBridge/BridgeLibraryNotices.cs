using DiscordBridge.Api;
using Jellyfin.LibraryNotifications;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DiscordBridge;

public sealed class BridgeLibraryNotices(IServiceProvider services) : ILibraryNoticeHost
{
    private Configuration Settings => services.GetRequiredService<BridgeStore>().Read().Settings;
    public bool Ready => true;
    public bool ObserveNative => false; // Transport worker only; never subscribe to ItemAdded.
    public bool CaptureLocally => false; // Notifications alone observes native library events.
    public bool IncludeAudience => false;
    public bool DirectDiscord => true;
    public bool DiscordConnected => services.GetRequiredService<BridgeRuntime>().Connected;
    public Task<bool> InboxAsync(LibraryNotice notice, CancellationToken ct) => Task.FromResult(true);
    public bool Accept(LibraryNotice notice)
    {
        LibraryNoticeFactory.Validate(notice);
        if (notice.Audience.Length != 0 || notice.FavouriteAudience is {Length:>0} || notice.RequesterAudience is {Length:>0} || notice.WatchlistedAudience is {Length:>0}) throw new ArgumentException("Shared announcements must not contain Jellyfin audience identities.");
        var config = Settings;
        if (!InScope(config, notice)) return true; // Deliberately disabled/unapproved, no backfill on later enable.
        return services.GetRequiredKeyedService<LibraryNoticeStore>(ServiceRegistrator.LibraryStoreKey).Capture(notice.ItemId, notice.Kind, notice.OccurredAt, notice);
    }
    public static bool InScope(Configuration config, LibraryNotice notice) => config.LibraryAnnouncementsEnabled && config.LibraryDisclosureAcknowledged &&
        config.LibraryEnabledSince is { } since && notice.OccurredAt >= since && notice.LibraryIds.Any(config.LibraryIds.Contains) &&
        config.LibraryChannelIds.Any(config.AllowedChannelIds.Contains) &&
        (notice.Kind == "episode" ? config.LibraryEpisodes : config.LibraryMovies);
    public async Task<bool> DiscordAsync(LibraryNotice notice, CancellationToken ct)
    {
        var (config, revision, _) = services.GetRequiredService<BridgeStore>().Read();
        if (!InScope(config, notice)) return true;
        // Recheck the live item/library scope: deleted or moved media must not be announced
        // using the library membership frozen at intake.
        var library = services.GetRequiredService<ILibraryManager>();
        if (FindLiveItem() is not { } item) return true;
        var runtime = services.GetRequiredService<BridgeRuntime>();
        var artwork = config.LibraryArtworkEnabled && services.GetService<IImageProcessor>() is { } processor
            ? await LibraryDiscordArtwork.RenderAsync(item, processor, ct) : null;
        var card = LibraryDiscordCard.Create(notice, artwork is not null, config.LibraryEmbedTemplateV1);
        if (card.Image is null && card.Thumbnail is null) artwork = null;
        foreach (var channel in config.LibraryChannelIds.Where(config.AllowedChannelIds.Contains).Distinct())
            await runtime.SendAsync(channel, false, null, revision, ct, card, () => FindLiveItem() is not null, artwork: artwork);
        return true;

        BaseItem? FindLiveItem() => library.GetItemById(notice.ItemId) is { } live && LibraryNoticeFactory.Kind(live) == notice.Kind &&
            library.GetCollectionFolders(live).Any(folder => config.LibraryIds.Contains(folder.Id)) ? live : null;
    }
}
