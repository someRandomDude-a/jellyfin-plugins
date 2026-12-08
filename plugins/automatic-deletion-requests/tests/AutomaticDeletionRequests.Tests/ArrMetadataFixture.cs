using System.Reflection;
using DeletionQueue.Core;
using DeletionQueue.Infrastructure;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using Jellyfin.Plugin.DeletionQueue;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutomaticDeletionRequests.Tests;

internal sealed class ArrMetadataFixture : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "arr-metadata-" + Guid.NewGuid().ToString("N"));
    private readonly QueueRuntime runtime;
    public ArrMetadata Metadata { get; }

    public ArrMetadataFixture()
    {
        var paths = DispatchProxy.Create<IApplicationPaths, LiveRuleTests.Proxy>();
        ((LiveRuleTests.Proxy)(object)paths).Call = (method, _) =>
            method.Name == "get_DataPath" ? root : throw new NotSupportedException();
        runtime = new(paths, NullLogger<QueueRuntime>.Instance, TimeProvider.System);
        Metadata = new(new QueueArrMetadataReader(runtime, new ArrClientFactory()));
    }

    public void Connect(ArrSource source, string url, string key)
    {
        runtime.Write(Guid.NewGuid(), "fixture", "ArrConnectionChanged", state =>
        {
            state.Arr.Set(source, ArrRemovalRules.Change(state.Arr.Get(source), new(0, url, key, false)));
            return true;
        });
    }

    public void Dispose()
    {
        runtime.Dispose();
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
