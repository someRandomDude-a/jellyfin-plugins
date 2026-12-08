# Radarr, Sonarr and Seerr

Use the configured provider base URL and `X-Api-Key`. The adapters bound reads
and validate the fields they consume. A read error or unsupported response does
not establish a matching rule, ownership, or permission to act.

## Radarr and Sonarr — `/api/v3`

| Provider | `GET` routes and why | Reviewed write path |
|---|---|---|
| **Radarr** | `system/status` identifies the app. `movie` filtered by TMDB ID, `movie/{id}`, `moviefile/{id}`, `tag` and `qualityprofile` supply exact movie identity, files and rule metadata. | `PUT movie/{id}?moveFiles=false` updates monitoring. Individual `DELETE moviefile/{id}` calls precede `DELETE movie/{id}?deleteFiles=false&addImportExclusion=false`. |
| **Sonarr** | `system/status`; `series` filtered by TVDB ID, `series/{id}`, scoped `episode` and `episodefile` lists, `episodefile/{id}`, `tag` and `qualityprofile`. Episode/file IDs establish exact series or season scope. | `PUT series/{id}?moveFiles=false` updates series or selected-season monitoring. Individual `DELETE episodefile/{id}` calls precede whole-series-only `DELETE series/{id}?deleteFiles=false&addImportListExclusion=false`. |

Read-only metadata works on other builds when the required data still matches.
Removal requires an explicit opt-in and a reviewed release. The reviewed list
currently includes **Radarr 6.x builds and 7.0.3.10918**, and **Sonarr 4.0.16.2944
through 4.0.20.3014** as individually listed in the [source review](../dev/arr-contract-review.md#radarr-and-sonarr).
An unknown version still supports compatible reads. It cannot claim new removal.

Update the [Arr client and version list](../../plugins/deletion-queue/src/DeletionQueue.Infrastructure/ArrClient.cs)
after reviewing the exact routes and downstream effects. Keep the
[exact-file mapping](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/ArrTargetResolver.cs),
[durable effect claims and read-back](../../plugins/deletion-queue/src/DeletionQueue.Infrastructure/ArrExecutionCoordinator.cs),
and [disposable metadata test](../../scripts/metadata-arr-acceptance.mjs) aligned.
A successful status or mutation alone is insufficient to prove destructive behavior.

## Seerr — `/api/v1`

| Consumer | Routes and why | Update here |
|---|---|---|
| **Deletion Requests** | Uses `GET` on `settings/jellyfin` to verify server association and on `movie/{tmdbId}`, `tv/{tmdbId}`, `request` and `user/{id}` to verify request and requester identity. Records from the historic Seerr removal path support read-only reconciliation. | [Requester client](../../plugins/deletion-queue/src/DeletionQueue.Infrastructure/SeerrClient.cs) · [Association and target rules](../../plugins/deletion-queue/src/Jellyfin.Plugin.DeletionQueue/TargetResolver.cs) |
| **Account Hub** | Uses `GET` for `status`, `settings/main`, the bounded `user` directory, `user/jellyfin/{id}`, `user/{id}`, and per-user settings and request pages. Uses `POST user/import-from-jellyfin`, `POST user/{id}/settings/main`, `POST user/{id}/settings/permissions`, and `DELETE user/{id}` for authorized lifecycle operations. | [Lifecycle adapter](../../plugins/account-hub/src/AccountHub/Seerr/SeerrUpstream.cs) · [HTTP client](../../modules/user-management/src/Jellyfin.Plugin.UserManager/Services/SeerrClient.cs) · [Installed fixture](../../scripts/seerr-api-integration.mjs) |

Requester reads check response semantics instead of a build string. Hub account
lifecycle currently accepts reviewed **3.5.1 and 3.5.2** builds. Recheck
ordinary-user permissions, immutable account identity, administrator protection,
and read-back on updates. Seerr outages or changed fields affect the operation
that needs Seerr; native account management and unrelated removal requests
remain available. Seerr is not a fallback removal provider. See the
[reviewed Seerr source](../dev/arr-contract-review.md#seerr-and-jellyfin-enhanced).
