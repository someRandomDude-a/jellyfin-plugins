# External notification delivery

| Method | Contract and purpose | Update here |
|---|---|---|
| **Discord** | Discord.Net uses Discord REST and Gateway **v10** for the bot, slash commands and scoped messages. A configured channel or verified DM destination is resolved through Bridge; Discord roles do not grant native Jellyfin authority. | [Gateway and worker](../../plugins/discord-bridge/src/Jellyfin.Plugin.DiscordBridge/BridgeRuntime.cs) · [Commands](../../plugins/discord-bridge/src/Jellyfin.Plugin.DiscordBridge/SlashCommands.cs) |
| **HTTPS webhook** | Notifications sends signed JSON by `POST` to the configured HTTPS destination. Recipient policy, DNS/TLS checks, delivery claims and retry limits apply independently of the inbox. | [Webhook sender](../../modules/notifications/src/AccountHub.Notifications/WebhookSender.cs) · [Delivery worker](../../modules/notifications/src/AccountHub.Notifications/DeliveryWorker.cs) |
| **Browser Web Push** | Uses Push API subscriptions and service worker notifications. The server sends encrypted messages by `POST` to the subscription endpoint using [Web Push](https://www.rfc-editor.org/rfc/rfc8030) with VAPID. Requires an enrolled browser and permission. A revoked or unavailable subscription leaves the inbox available. | [Server transport](../../modules/notifications/src/AccountHub.Notifications/WebPush.cs) · [Service worker](../../modules/notifications/src/AccountHub.Notifications/Web/push-worker.js) · [Enrollment guide](notifications.md#browser-web-push) |

When updating a transport, check response handling, recipient scope, credential
handling and uncertain delivery claims. Use disposable tests for changed
contracts; the [delivery setup and evidence](../dev/discord-suite-integration.md)
distinguish synthetic from live Discord results.
