# Radarr, Sonarr and Seerr

Use the configured provider base URL and `X-Api-Key`. The adapters bound reads
and validate the fields they consume. A read error or unsupported response does
not establish a matching rule, ownership, or permission to act.

## Radarr and Sonarr — `/api/v3`

| Provider | `GET` routes and why | Reviewed write path |
|---|---|---|
| **Radarr** | `system/status` identifies the app. `movie` filtered by TMDB ID, `movie/{id}`, `moviefile/{id}`, `tag` and `qualityprofile` supply exact movie identity, files and rule metadata. | `PUT movie/{id}?moveFiles=false` updates monitoring. Individual `DELETE moviefile/{id}` calls precede `DELETE movie/{id}?deleteFiles=false&addImportExclusion=false`. |
| **Sonarr** | `system/status`; `series` filtered by TVDB ID, `series/{id}`, scoped `episode` and `episodefile` lists, `episodefile/{id}`, `tag` and `qualityprofile`. Episode/file IDs establish exact series or season scope. | `PUT series/{id}?moveFiles=false` updates series or selected-season monitoring. Individual `DELETE episodefile/{id}` calls precede whole-series-only `DELETE series/{id}?deleteFiles=false&addImportListExclusion=false`. |

Manager checks `/api/v3/system/status` for the expected application. Compatible
application updates do not require a plugin update. Removal still requires
provider opt-in, exact file and scope verification, consent and separate approval.
An existing opt-in can become usable after upgrading Manager. To keep a connection
read-only, turn off removal in **Connections** before upgrading.

Update the [Arr client](../../plugins/deletion-queue/src/DeletionQueue.Infrastructure/ArrClient.cs)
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

Requester reads and Hub account management use the v1 routes and validate the
fields each operation needs. Application build numbers are diagnostic. Recheck
ordinary-user permissions, immutable account identity, administrator protection,
and read-back on updates. Seerr outages or changed fields affect the operation
that needs Seerr; native account management and unrelated removal requests
remain available. Seerr is not a fallback removal provider. See the
[reviewed Seerr source](../dev/arr-contract-review.md#seerr-and-jellyfin-enhanced).
