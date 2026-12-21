# Arr and related upstream contract review

For current API routes and update locations, see [media providers](../main/media-providers.md)
and [Jellyfin and optional plugins](../main/jellyfin.md).

## Jellyfin

Deletion Requests runs inside Jellyfin. The supported host is the latest stable
Jellyfin targeted by the suite build. The current acceptance host is **12.4.0**,
ABI **12.4.0.0**, from `83d0d0e7f76e23e2e085c8ff67d28b772d35967d`. The
package uses the matching SDK references and server-owned dependencies from the
generated target snapshot. It does not impose an additional runtime build-string
check in Deletion Requests. A newer compatible host can be targeted without
changing the plugin when its consumed contracts still hold and installed checks
pass. Older Jellyfin binaries are outside the suite support policy; published
plugin data from older hosts remains an upgrade input.

| Jellyfin surface | Used for |
|---|---|
| Native authenticated user claims and `IUserManager` | Enabled state, administrator role, entry-point selection and authorization on each decision |
| `ILibraryManager`, native item/provider IDs and `IMediaSourceManager` | User-scoped visibility, movie/series/season identity, whole-scope enumeration, exact file paths and sizes |
| `IUserDataManager` and `ISessionManager` | Saved playback, live sessions, and playback/user-data events. Unavailable evidence blocks removal. |
| Native scheduled tasks | Rule evaluation, request progression and dispatch. The rule editor's **Test** is read-only; **Run now** can submit but cannot dispatch. |
| `ICollectionManager`, native item image updates and web configuration pages | Reversible presentation changes and the dashboard/media actions |
| Application paths, host server ID and optional plugin contracts | Plugin-owned durable storage, Seerr association, and shared Notifications intake/delivery |

Deletion Requests does not open Jellyfin's database. The suite's reviewed native
database contract for Account Hub is a separate host check and does not authorize
any Deletion Requests effect.

## Radarr and Sonarr

Both providers expose `/api/v3` and accept `X-Api-Key`. Connection checks verify
the application name, and metadata reads validate the required data without
pinning the build number. The versioned status route establishes API v3;
the application version is diagnostic. A conflicting API declaration fails
verification. The releases below document source review history.

[Radarr 7.1.2.11103](https://github.com/Radarr/Radarr/tree/20851c9cdf742c91a2d2d44a025ff0bf5d86273b)
retains the consumed routes. Its missing-file handling skips empty-folder
cleanup for `MissingFromDisk`; Manager still requires exact file evidence.

| Provider | Reviewed stable releases and immutable source |
|---|---|
| Radarr | [6.0.4.10291](https://github.com/Radarr/Radarr/tree/90cd8df1ae4985387ad1965d95a8bebad5c2bb10), [6.1.1.10360](https://github.com/Radarr/Radarr/tree/df8f82c3c61002b97490e003d8455c5dd15f3d76), [6.2.1.10461](https://github.com/Radarr/Radarr/tree/4dcc7c78317ec2a58578c35bfa6dae559d98548f), [6.3.0.10514](https://github.com/Radarr/Radarr/tree/7827e5368947f158ad06f757334f5cde6c406411), [6.4.4.10685](https://github.com/Radarr/Radarr/tree/a96bf7c3ecb23cb76993770727285dc17a613fbc), [7.0.3.10918](https://github.com/Radarr/Radarr/tree/af772b051ac27a0615c7f8b7f78622b6dc183be0) |
| Sonarr | [4.0.16.2944](https://github.com/Sonarr/Sonarr/tree/52972e7efcce800560cbbaa64f5f76aaef6cbe77), [4.0.17.2952](https://github.com/Sonarr/Sonarr/tree/97e85a908d4fd37c0652dd38f462cd6ddd1fa2f6), [4.0.18.2971](https://github.com/Sonarr/Sonarr/tree/d41805bbbbaee5f76f8125c5ef1013896416bc5e), [4.0.19.2979](https://github.com/Sonarr/Sonarr/tree/4ff1b780010d3d9ec76a4864dce96b6494e9caea), [4.0.20.3014](https://github.com/Sonarr/Sonarr/tree/cab419ade8ac7fcab5bf80394ee492abd35d5f5a) |

| Operation | Radarr | Sonarr |
|---|---|---|
| Connection and metadata | `GET system/status`, `movie?tmdbId=…`, `tag`, `qualityprofile` | `GET system/status`, `series?tvdbId=…`, `episode?seriesId=…`, `episodefile?seriesId=…`, `tag`, `qualityprofile` |
| Exact file identity | `GET movie/{id}` (including `hasFile`, `movieFile`), `GET moviefile/{id}` | `GET series/{id}` and its seasons, scoped episode/episode-file lists joined by ID, `GET episodefile/{id}` |
| Stop monitoring | `PUT movie/{id}?moveFiles=false`, preserving the current record except `monitored` | `PUT series/{id}?moveFiles=false`, changing the series or exactly the selected season's `monitored` flag |
| Remove files and record | `DELETE moviefile/{id}` per verified file, then `DELETE movie/{id}?deleteFiles=false&addImportExclusion=false` | `DELETE episodefile/{id}` per verified file; whole series only: `DELETE series/{id}?deleteFiles=false&addImportListExclusion=false` |
| Read-back | Verify the saved record, monitoring state, scoped list and exact file-record absence; final record absence also needs a successful provider-ID lookup. | Same, plus verifying that a season's parent and selected season still exist. A season never deletes its series record. |

The source review covered Radarr `Movies`, `MovieFiles`, `System`, the
API-key/REST handlers, and the core movie/file deletion and recycle paths. Across
the reviewed 6.x releases the consumed movie changes were cover and statistics
projection and an unused bulk resource. Radarr 7 expresses the same operations
with typed HTTP results; the successful delete changes from an empty `204` to
`200`. The client accepts those statuses and reads back the outcome. Provider
media-info and disk-copy/reflink implementation changes do not define a new
request scope. The Sonarr releases retain the same series, season, episode and
file routes, request converters, file-deletion service and record-delete flags.
The host-config and media-info changes in that interval do not replace them.

Successful HTTP mutations are not themselves completion proof. The plugin
persists every effect claim before dispatch, uses only the explicit item/file
routes, and never replays an uncertain attempt. Reconciliation is read-only. A
404 alone cannot establish success, and even confirmed Arr record absence does
not establish physical file absence. **Connections → Test saved connection**
checks the status route. Each dispatch separately checks current target, scope,
authorization and file evidence. Turning off an
unchanged provider connection's removal opt-in does not require the provider to
respond.

To review another stable release, compare the immutable controllers, serializers,
and service implementations above and verify changed semantics with isolated
providers. Reusing an unchanged API major or passing `system/status` is
insufficient to approve writes. See [installed and adapter evidence](review-status.md)
for which releases were actually exercised.

## Seerr and Jellyfin Enhanced

Seerr is optional. The consumed `/api/v1` surface uses `X-Api-Key` and reads
`settings/jellyfin` (server association), movie/TV detail `mediaInfo`, request
records/listing (including requester, edition, state and ownership), and native
Jellyfin user links. Historical reconciliation reads back the original
association and request/media state. Seerr does not dispatch new media removal
or pending-request decline. In the current stable [Seerr 3.5.2 source](https://github.com/seerr-team/seerr/tree/18a90b4ed962cc56abc9087e305da5c18a3c7275),
the movie/TV/request handlers and `Media`, `MediaRequest`, and `User` models
carry these identities. Runtime verifies the required fields and existing
Jellyfin server ID instead of checking the Seerr build string. Missing or
ambiguous evidence cannot prove ownership or satisfy a requester condition.

**Copy from Enhanced** reads one supported enabled Seerr configuration and
then performs the same association check as a manually saved connection. The
[Enhanced 12.18.0.0 source](https://github.com/n00bcodr/Jellyfin-Enhanced/tree/8a5284ffd5df0d3f55c93259d031c619ee204993)
retains the plugin ID and public `JellyseerrEnabled`, `JellyseerrUrls`
and `JellyseerrApiKey` configuration properties that this path consumes.
Enhanced is optional, and copying credentials does not authorize any removal.
Neither integration is required for native Arr removal unless the chosen
requester scope or rule uses it.

The same Enhanced release retains `DownloadsPageEnabled`, the Requests
section and its media identifiers, and the Calendar event/date and filter
renderer. Deletion Requests uses the verified account's queue data for both
pages. It preserves the open queue when Enhanced rebuilds Requests and reads
Calendar dates on entry, an explicit refresh, or a local request change.
Changing a Calendar date range, display mode or filter does not refresh queue
data. Enhanced owns its own downloads, release and optional auto-refresh
settings. Without Requests enabled, the Calendar event opens the native queue.

Enhanced [12.19.0.0](https://github.com/n00bcodr/Jellyfin-Enhanced/tree/d069c38269ccfdc751f5f594bc53108e061ac363)
retains the enabled Seerr configuration properties, Requests and Calendar
feature flags and tab marker elements. Its Requests and Calendar modules now
load on navigation rather than at startup. Deletion Requests uses the reviewed
`requests-page` loader when the Requests page has not been loaded and retains
the eager renderer and native Queue paths. Calendar attaches when the active
Enhanced renderer appears. Its removal filter uses the native legend and
filter state. A completed same-period Calendar load refreshes the removal
dates; changing periods or filters reuses them. A full Requests load refreshes
the open Queue view in place. A Requests filter redraw preserves the view
without another Queue read.

## Release freshness

The [suite freshness gate](dependency-maintenance.md) validates the build SDK,
application dependencies, actions, tools and fixture/infrastructure image pins.
It does not decide which installed Arr API contracts the plugin accepts.
Dapper is a bundled Account Hub dependency, not a Jellyfin SDK/ABI version.
Cloudflared is a tunnel image used by tooling, not a Deletion Requests runtime
dependency. Updating either does not change the supported Jellyfin, Arr, or
Seerr API surfaces.
