# Automatic rules

Automatic rules now belong to [Deletion Requests](../deletion-queue/README.md).
For upgrades from a published standalone installation, follow the
[1.0 upgrade guide](../../docs/dev/migration-consolidation-review.md).

## Author rules

In **Deletion Requests → Automatic rules**, connect library filters and rules
on the canvas. Each rule chooses a handler and can require submission review.
Choose **Test** to preview a rule on one item. Choose **Run now** to evaluate the
saved rule and submit matching requests. Requests still need their configured
consent and approval.

Use **Save automation** or **Ctrl/Cmd+S** in the canvas. Native JSON imports
start disabled. Open **AI guide** for native schema examples and available
fields. External formats are not supported.

See [metadata sources](../../docs/dev/metadata-source-parity.md),
[maintenance decisions](../../docs/dev/deletion-requests-maintenance.md)
and [testing](../../docs/dev/testing.md).

The independent implementation was informed by MIT-licensed
[Maintainerr](https://github.com/Maintainerr/Maintainerr) research at
`3dbd5463a82beb4cd970a41c3afd042af4fccfd8`; no upstream code or assets are bundled.
