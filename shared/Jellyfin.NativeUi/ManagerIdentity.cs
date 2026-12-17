namespace Jellyfin.PluginSupport;

internal static class ManagerIdentity
{
    internal static readonly Guid Id = new("280b0e25-bd86-4b8e-bd44-5d78ef04547d");
    internal static Guid Owner(Guid module)
    {
#if MANAGER
        if (module.ToString() is "bc9c3d3e-6da3-4ee5-91cd-c429d58ad901" or "c18d78ec-4b70-47cf-a0d2-936d987c37ba"
            or "09514a9e-f7a0-4c5a-91bc-3a46338298ca" or "4b047046-a550-4415-b204-4206f1f18201"
            or "3de88ba1-6d5c-49f5-854b-65a72f473f21") return Id;
#endif
        return module;
    }
}
