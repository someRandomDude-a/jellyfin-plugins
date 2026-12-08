using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.LibraryNotifications;

public sealed class LibraryNoticeWorker(IServiceProvider services, ILibraryNoticeHost host, ILogger<LibraryNoticeWorker> logger, string storeKey) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await ObserveAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { logger.LogWarning("Library notification observer unavailable; restore original storage/dependencies. No state was reset."); }
            if (ct.IsCancellationRequested) break;
            failures = Math.Min(failures + 1, 7);
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 1 << (failures - 1))) + TimeSpan.FromMilliseconds(Random.Shared.Next(100, 500)), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    private async Task ObserveAsync(CancellationToken ct)
    {
        ILibraryManager? library = null; LibraryNoticeStore? store = null; bool subscribed = false;
        void Added(object? sender, ItemChangeEventArgs change)
        {
            try { if (change.Item is { } item && LibraryNoticeFactory.Kind(item) is { } kind && host.Ready && host.CaptureLocally && !store!.Capture(item.Id, kind, DateTimeOffset.UtcNow)) logger.LogWarning("Library notification intake is full; inspect notification health. No media paths are logged."); }
            catch { logger.LogWarning("Library notification capture failed; inspect storage health. No item details are logged."); }
        }
        try
        {
            while (!services.GetRequiredService<IServerApplicationHost>().CoreStartupHasCompleted || !host.Ready) await Task.Delay(1000, ct);
            store = services.GetRequiredKeyedService<LibraryNoticeStore>(storeKey); library = services.GetRequiredService<ILibraryManager>();
            // Keep the handler attached, but gate capture at event time. Opting in must not
            // lose the first additions while waiting for the worker's next polling cycle.
            if(host.ObserveNative) { library.ItemAdded += Added; subscribed = true; }
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (host.Ready) foreach (var job in store.Due(DateTimeOffset.UtcNow))
                    {
                        try
                        {
                            ct.ThrowIfCancellationRequested();
                            var notice = job.Notice;
                            if (notice is null)
                            {
                                var item = library.GetItemById(job.ItemId);
                                if (item is null || LibraryNoticeFactory.Kind(item) is null) { store.InboxDone(job.Id); store.DiscordDone(job.Id); continue; }
                                 var folders = library.GetCollectionFolders(item).Select(folder => folder.Id).ToArray();
                                  var includeAudience = host.IncludeAudience;
                                  var audience = includeAudience ? services.GetRequiredService<IUserManager>().GetUsers().Where(user => LibraryVisibility.Allows(user, item, folders)).Take(10000).Select(user => user.Id).ToArray() : [];
                                 notice = LibraryNoticeFactory.Create(job.Id, item, folders, audience, job.Created);
                                if (job.LegacyInbox) notice = notice with { LegacySource = "account-hub" };
                                 if(includeAudience){
                                    var favourites=new List<Guid>();var watchlisted=new List<Guid>();var manager=services.GetRequiredService<IUserManager>();var data=services.GetRequiredService<IUserDataManager>();
                                     var parent=item is MediaBrowser.Controller.Entities.TV.Episode episode?library.GetItemById(episode.SeriesId):null;
                                     var parentFolders = parent is null ? [] : library.GetCollectionFolders(parent).Select(folder => folder.Id).ToArray();
                                    foreach(var id in audience){try{var user=manager.GetUserById(id);if(user is null)continue;
                                         var interests=LibraryNoticeFactory.Interests(data.GetUserData(user,item),parent is not null&&LibraryVisibility.Allows(user,parent,parentFolders)?data.GetUserData(user,parent):null);
                                        if(interests.Favourite)favourites.Add(id);if(interests.Watchlisted)watchlisted.Add(id);
                                    }catch{/* Missing personal interest evidence does not affect other categories. */}}
                                    Guid[]? requesters=null;var provider=services.GetKeyedService<Func<Guid,CancellationToken,Task<Guid[]?>>>("Notifications.LibraryRequesters.1");
                                    if(provider is not null)try{requesters=await provider(parent?.Id??item.Id,ct);}catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}catch{/* Requested category stays unknown. */}
                                    notice=notice with{EnrichmentVersion=2,FavouriteAudience=favourites.ToArray(),RequesterAudience=requesters,WatchlistedAudience=watchlisted.ToArray()};
                                }
                                store.Prepare(job.Id, notice);
                            }
                            if (!job.InboxDone) { if (await host.InboxAsync(notice, ct)) store.InboxDone(job.Id); else store.Defer(job.Id, DateTimeOffset.UtcNow); }
                            if (job.DiscordState == 0)
                            {
                                if (host.DirectDiscord)
                                {
                                    // Only the worker that durably claims this job may send it.
                                    if (!host.DiscordConnected || !store.TryDiscordClaim(job.Id)) continue;
                                    try { if (await host.DiscordAsync(notice, ct)) store.DiscordDone(job.Id); else store.DiscordUncertain(job.Id); }
                                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { store.DiscordUncertain(job.Id); throw; }
                                    catch { store.DiscordUncertain(job.Id); }
                                }
                                else if (await host.DiscordAsync(notice, ct)) store.DiscordDone(job.Id);
                                else store.Defer(job.Id, DateTimeOffset.UtcNow);
                            }
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch
                        {
                            store.Defer(job.Id, DateTimeOffset.UtcNow);
                            logger.LogWarning("A library notification was deferred; inspect intake health. No media details are logged.");
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch
                {
                    logger.LogWarning("Library notification processing deferred; inspect dependency/storage health. No media details are logged.");
                    await Task.Delay(5000, ct);
                    continue;
                }
                await store.WaitForWorkAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { if (subscribed) library!.ItemAdded -= Added; }
    }
}
