# Canonical identities for the plugins a suite release publishes.
# History and source for retired plugins stay in git, but their entries are no
# longer published to the installable catalogs or the release metadata.
$managerIdentity = '280b0e25-bd86-4b8e-bd44-5d78ef04547d'
$catalogPlugins = [ordered]@{
    AccountHub      = 'bc9c3d3e-6da3-4ee5-91cd-c429d58ad901'
    Notifications   = 'c18d78ec-4b70-47cf-a0d2-936d987c37ba'
    DiscordBridge   = '4b047046-a550-4415-b204-4206f1f18201'
    DeletionQueue   = '3de88ba1-6d5c-49f5-854b-65a72f473f21'
    PrivateSyncPlay = '09514a9e-f7a0-4c5a-91bc-3a46338298ca'
}
$retiredCatalogPlugins = [ordered]@{
    AutomaticDeletionRequests = 'a6429fb2-c67c-459d-b6a7-579c4a05dace'
}
