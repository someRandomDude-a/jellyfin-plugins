# Metadata sources and Maintainerr review

Research reference: [Maintainerr](https://github.com/Maintainerr/Maintainerr), MIT,
commit `3dbd5463a82beb4cd970a41c3afd042af4fccfd8` (the `main` head returned during
this review). Reviewed `rules.constants.ts`, the shared rule types, and the
Jellyfin, Seerr, Sonarr and Radarr getters. No upstream implementation or assets
were copied. Maintainerr remains credited for the workflow and condition research.

## Supported behavior

### Native JSON exchange

Only native Deletion Requests JSON is supported. Imports start disabled. Review
library IDs, target scope, handlers and conditions, then Test against representative
media before enabling. New rules default to individual seasons; whole series and
movies are separate scope choices. Existing rules retain their saved behavior.
Do not use third-party watch history or names as native Jellyfin IDs.

Season rules evaluate each season independently. Use **Series title** and **Season
number** to select a particular season. Jellyfin episode playback, completion,
latest addition and stream fields use that season's episodes. Series descriptors
such as genres, ratings, people and provider IDs use the parent series. Sonarr monitored
state, counters, airing dates and file aggregates use the selected season; fields
that describe the parent record (such as its quality profile, series type and
latest regular season) retain their series meaning. Seerr requester and request
metadata require the matching edition and an explicit request for that season.
Fields the provider does not report at season scope remain unavailable.

### Typed condition calculations and membership

Conditions now have an explicit **Metadata conversion** control. Supported
conversions are date age → fractional days/hours, first date minus second date →
signed fractional days/hours, date → Unix seconds, list → count, strict numeric
text → number, and Boolean → number (true = 1, false = 0). Date differences fetch
and validate both metadata sources. UTC instants are used; future ages and reversed
date differences remain negative. No implicit string coercion, absolute-value
conversion, truncation or unknown-to-zero fallback is applied. Numeric conversion
results compare with a numeric threshold; this is not an arbitrary expression
language or a claim of every Maintainerr conversion/composition.

List membership can compare against another metadata field, not just a constant.
User-ID lists accept user metadata; text lists accept text metadata. For example:

1. Select **All episodes watched by (Jellyfin IDs)** (`jellyfin.allEpisodesSeenBy`).
2. Choose **contains** → **Compare with metadata**.
3. Select **Requester Jellyfin user ID** (`seerr.requesterId`).

This tests whether the uniquely mapped requester finished every episode. It does
not mean every server user finished the show. Missing/ambiguous requester evidence
and malformed/missing viewer evidence stay unknown, including under NOT/OR.
GUID membership compares identities rather than textual GUID formatting. For
“everyone who started finished”, compare **All episodes watched by** → **contains
all** → **Episode watchers**, and also require **Episode watchers** count greater
than zero. These
facts still use native aggregates, not an invented exhaustive watch history.

Field and second-operand selectors wire the corresponding typed source cards.
A successful rule can request removal; live playback, consent, approval and
delay remain the responsibility of the selected request handler.

- A source/type/operator catalog (`MetadataCatalog.cs`) drives both server
  validation and the browser's metadata sockets/condition controls. Numeric,
  Boolean, text, native-user, date and text-list values have different operators.
  List membership, partial membership, any/all/none and count comparisons are
  supported. Date comparisons include absolute before/after/equality and relative
  day/hour windows. Relative units are part of the operator; file sizes use MiB
  and runtimes use minutes. Missing evidence never becomes a positive match via
  NOT or a negative comparator.
- Version-2 circuits connect a source card's typed output to a condition, then
  Boolean conditions/gates to the result. There is no Start/execution wire.
  Version 1 remains readable; editing upgrades it while retaining condition IDs,
  rule IDs and submission receipts. Metadata node/source identity and wiring are
  validated, including imported/custom circuits. A dangling required socket is
  an invalid draft, never implicit consent or a true value.
- Library inputs can be connected/disconnected from rule mode; a library card
  opens its filter editor, and **Test path** separately selects its draft test
  scope. Default library cards use native roots, not an administrator-selected
  global library. AND/OR gates fit their connected inputs, retain two required
  slots and have a separate add-input affordance; the existing 128-input/node
  safety bounds remain. Gate fills/source cards have skin-overridable colours.
- Jellyfin scalar metadata: title/year/kind/added/audience rating, genres, tags,
  studios, content/critic rating, release/end dates, original title, production
  locations and runtime. A separate native provider supplies active-user watched
  and favourite IDs, play count/latest played time and whole-series episode
  counts, watched-episode counts, all-episode watchers, episode watchers and latest
  episode added/aired dates. These are native user-state aggregates, **not an
  invented complete per-play history**. Scans have user/episode/work/time bounds;
  removed series parents are rejected before descendant queries.
- Seerr metadata: edition, legacy authorizer-relative ownership, verified
  requester ID/list, request count/presence/first-request date, media-added date
  and availability status. Unique requester attribution is unknown for mixed
  owners; a verified requester list can still represent several owners. Failed
   mappings stay unknown. Automatic queue attribution now uses a uniquely verified
   native requester while retaining the independent automation authorizer; it
   grants no consent and never bypasses native access checks.
- Radarr metadata: title/service ID, added/path/monitored/tags/profile, size,
  language/status/runtime, file added/path/resolution/quality/cutoff/audio,
  physical/digital/cinema dates and IMDb/Trakt/Rotten Tomatoes ratings/votes.
- Sonarr whole-series metadata: title/service ID, added/path/monitored/tags/profile,
  size/language/status/runtime/type, ended/first-air date, season/monitored-season
  and episode/file/missing/unaired counts, rating/votes.
- Sonarr/Radarr configuration is administrator-only, revision checked and stored
  with protected keys. Enhanced import reads public installed-plugin configuration,
  accepts exactly one enabled instance and verifies its application before saving.
  Credentials never appear in GET/status responses. Retained keys cannot be sent
  to a changed endpoint, redirects are refused, and HTTP/body budgets apply.
  Provider IDs must identify one exact source record. All requests are GETs;
  there is no Arr destructive operation or filesystem cleanup.

## Not complete — do not claim full parity

### Added in the Web Push / parity expansion

- Native actors/directors/writers/people, provider IDs, manual collection/playlist
  names and IDs, direct manual-collection sibling watch counts/watchers/latest
  play, all-enabled-user completion/unwatched flags, partial/resume state, and
  bounded whole-target video/audio/subtitle codec/language/range/dimension data.
  Stream lists on series aggregate stored episode streams; they are not a claim
  that every possible version was probed. Membership is explicitly **manual**;
  no dynamic/smart membership is guessed from an empty manual-link result.
- Maintainerr-style **Jellyfin summaries**: latest timestamp on currently watched
  items versus latest playback including unfinished items; completed native
  user/item record count (not total historical completions); users whose native
  watched timestamp is since added; all episodes watched since added; timestamp
  of the highest-numbered watched episode. These use `Played` and
  `LastPlayedDate`, not invented per-play events. Missing dates on watched entries
  make date-dependent summaries unknown. As the upstream Jellyfin adapter does,
  this normalizes per-user state rather than claiming an exhaustive event log.
  The user explicitly chose **native aggregates only**; no separate history
  recorder or retroactive reconstruction was added.
- Sonarr latest **regular** season number, aired/file/missing counts, last/next
  episode dates, explicitly flagged aired season/series finales, episode-file
  qualities/codecs/audio languages, all-file cutoff status and latest file-added
  date. Specials are excluded from latest-regular-season calculations. Date,
  file and series identity omissions remain unknown, and no date authorizes
  removal. The removal target is the exact verified season or whole series
  selected by the rule.
- `exists` / `not-exists` now distinguish explicit provider-confirmed absence
  from missing keys, legacy nulls, failed reads and ambiguous matches. Existing
  null/owner evidence is **not** reinterpreted as confirmed absence. Empty but
  successfully read lists are present; use count comparisons to test emptiness.
- Compatible typed/unit-matched cross-source value comparisons now have a second
  metadata input on condition cards. Both input sources are validated, fetched
  and required; unknown either side blocks OR/NOT and live execution as before.
- Real API checks use `scripts/metadata-arr-acceptance.mjs` with disposable
  current-stable Sonarr/Radarr containers and owned synthetic records. Plugins
  perform GET-only provider reads; production servers and keys are not used.

The catalog intentionally does not advertise getters that are not implemented.
Maintainerr includes functionality beyond this iteration, notably:

- Exhaustive per-play/completion-event history cannot be reconstructed from native
  aggregate user state and is excluded by the user's native-aggregates-only
  decision. The implemented watched-since-added summaries above are not claimed
  to reconstruct every past watch. Parent/smart
  collection/playlist variants and per-provider/parent-show ratings still need
  their own verified semantics; the implemented direct/manual sibling metadata
  above is not substituted for complete history or smart membership.
- Seerr release-date projection for seasons/episodes and precise approval-time
  semantics; no inferred timestamp is presented as an authoritative approval date.
- Individual episode targets and file ranks remain unsupported. Latest-regular-season
  projections describe the parent series, not the selected season.
- Every upstream client-side setting variation. Plex/Tautulli/Ombi/Emby and other
  unrelated sources are not included.

This is not full Maintainerr parity. Disposable provider checks do not certify
production Seerr/removal paths. See [validation status](review-status.md).
