using DeletionQueue.Core;
using Jellyfin.Plugin.AutomaticDeletionRequests;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace AutomaticDeletionRequests.Tests;

public sealed class LiveArrFactAttribute:FactAttribute
{
    public LiveArrFactAttribute(){if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUITE_SONARR_URL")))Skip="Run scripts/metadata-arr-acceptance.mjs against disposable containers";}
}
public sealed class RealArrTests
{
    [LiveArrFact]public async Task ActualSonarrAndRadarrRecordsAreReadUsingExactNativeProviderIds(){
        using var fixture = new ArrMetadataFixture();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            foreach(var source in new[]{"sonarr","radarr"}){
                fixture.Connect(source == "sonarr" ? ArrSource.Sonarr : ArrSource.Radarr,
                    Environment.GetEnvironmentVariable("SUITE_"+source.ToUpperInvariant()+"_URL")!,
                    Environment.GetEnvironmentVariable("SUITE_"+source.ToUpperInvariant()+"_KEY")!);
                BaseItem item=source=="sonarr"?new Series{Id=Guid.NewGuid()}:new Movie{Id=Guid.NewGuid()};item.ProviderIds[source=="sonarr"?"Tvdb":"Tmdb"]="987654321";
                var fields=MetadataCatalog.Fields.Where(f=>f.Source==source).Select(f=>f.Id).ToArray();var facts=await fixture.Metadata.ReadAsync(item,fields,deadline.Token);
                Assert.Equal("Suite synthetic metadata",facts[source+".title"].GetString());Assert.False(facts[source+".monitored"].GetBoolean());Assert.True(facts[source+".id"].GetInt32()>0);Assert.NotEmpty(facts[source+".qualityProfile"].GetString()!);
                if(source=="sonarr"){
                    Assert.Equal(1,facts["sonarr.latestSeasonNumber"].GetInt32());Assert.Equal(1,facts["sonarr.latestSeasonEpisodeCount"].GetInt32());Assert.Equal(1,facts["sonarr.latestSeasonMissingEpisodes"].GetInt32());Assert.Equal(0,facts["sonarr.latestSeasonFileCount"].GetInt32());Assert.Equal(0,facts["sonarr.fileQualityNames"].GetArrayLength());
                    Assert.Equal(2020,facts["sonarr.latestSeasonFinaleAired"].GetDateTimeOffset().Year);
                }
                item.ProviderIds[source=="sonarr"?"Tvdb":"Tmdb"]="987654320";
                facts=await fixture.Metadata.ReadAsync(item,[source+".title"],deadline.Token);Assert.True(MetadataEvidence.IsAbsent(facts[source+".title"]));
            }
    }
}
