# Automatic rules

Automatic rules now belong to [Deletion Requests](../deletion-queue/README.md).
For upgrades from a published standalone installation, follow the
[1.0 upgrade guide](../../docs/dev/migration-consolidation-review.md).

## Author rules

1. In **Deletion Requests → Automatic rules**, connect library inputs to a rule
   and set its target and match conditions.
2. For a rule that creates requests, open **Edit request workflow** to set the
   delay, checks and actions. **Review matches before creating requests** is
   separate from consent and administrator approval for removal.
3. Use **Test** to preview a match without making changes. Use **Save automation**
   or **Ctrl/Cmd+S** to save the rule. **Run now** evaluates the saved rule against
   its connected libraries.

## Move rules between installations

| Exchange | Includes | Restore it here |
|---|---|---|
| **Rules and library inputs** | Target, conditions, matching circuits and library connections | **Automatic rules → Import / export rules** |
| **Request workflow blocks** | Delay, checks, actions and graph connections | **Edit request workflow → Workflow blocks → Import / export workflow blocks** |
| **Custom circuit** | A reusable matching circuit | **Import / export blocks** below the matching circuit |

**Add disabled drafts** leaves existing rules in place and assigns new IDs to the
imported rules. **Replace draft** keeps the IDs from the file and switches off
scheduled rules in the draft. Neither action saves or enables the imported rules.
Review library inputs and reselect IDs and presets that differ on the destination.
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
