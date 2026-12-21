# Automatic rules

Automatic rules are included in [Jellyfin Manager](../../README.md#installation-and-upgrades)
under [Deletion requests](../deletion-queue/README.md) → **Rules**.

## Author rules

1. In **Rules → Automatic**, choose **Add automatic rule**. Select the Jellyfin
   libraries, target and match conditions. To combine movies and TV, choose
   **Movies and whole seasons** or **Movies and entire series**. A season
   request covers only that season. Disable a saved rule before changing scope.
2. For a rule that creates requests, use **Removal request settings** to set the
   delay, checks and actions. If needed, choose **Use standard workflow** and
   **Save rule workflows** before enabling the rule. Artwork and collection
   changes alone do not require a workflow. **Review matches before creating requests** is
   separate from consent and administrator approval for removal.
3. Use **Test** to preview a match without making changes. Use **Save automation**
   or **Ctrl/Cmd+S** to save the rule. **Run now** evaluates the saved rule against
    its connected libraries.

Use **Request workflow →** to move across the canvas from matching to request
processing. Matching and workflow blocks retain separate saves. On compatible
Radarr and Sonarr comparisons, **Copy for movies** or **Copy for series** adds
an equivalent comparison. Connect the new output explicitly and test each
media type.

**Review matches** scans the enabled saved rule without submitting requests.
Results are paged in groups of 100. Save **Exclude** changes before changing
pages. An exclusion affects that rule's removal proposal only. Other rules,
artwork and collection actions still apply. Existing requests are rechecked
against the saved rule; exclusions do not revoke an effect already dispatched.

## Move rules between installations

| Exchange | Includes | Restore it here |
|---|---|---|
| **Rules and libraries** | Target, conditions, matching circuits and library connections | **Rules → Import / export rules** |
| **Request workflow blocks** | Delay, checks, actions and graph connections | **Removal request settings → Import / export workflow blocks** |
| **Custom circuit** | A reusable matching circuit | **Import / export blocks** below the matching circuit |

**Add disabled drafts** leaves existing rules in place and assigns new IDs to the
imported rules. **Replace draft** keeps the IDs from the file and switches off
scheduled rules in the draft. Neither action saves or enables the imported rules.
Review library selections and reselect IDs and presets that differ on the destination.
Set up the rule's request workflow before enabling it. The workflow import adds
blocks to the disabled draft; connect them before using the rule.

Open **AI guide** next to the relevant exchange for a native JSON example. Use
synthetic or redacted examples and keep credentials, production paths and private
history in Jellyfin. External rule formats are not supported.

See [metadata sources](../../docs/dev/metadata-source-parity.md),
[maintenance decisions](../../docs/dev/deletion-requests-maintenance.md)
and [testing](../../docs/dev/testing.md).

The independent implementation was informed by MIT-licensed
[Maintainerr](https://github.com/Maintainerr/Maintainerr) research at
`3dbd5463a82beb4cd970a41c3afd042af4fccfd8`; no upstream code or assets are bundled.
