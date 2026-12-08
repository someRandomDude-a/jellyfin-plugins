using System.Text.Json;
using DeletionQueue.Infrastructure;

namespace DeletionQueue.Tests;

public sealed class SeerrRoutingTests
{
    [Theory]
    [InlineData("[{\"id\":0,\"isDefault\":true,\"is4k\":false}]",0,false,true)]
    [InlineData("[{\"id\":0,\"isDefault\":false,\"is4k\":false},{\"id\":1,\"isDefault\":true,\"is4k\":false}]",0,false,false)]
    [InlineData("[{\"id\":0,\"isDefault\":false,\"is4k\":false},{\"id\":1,\"isDefault\":true,\"is4k\":false}]",1,false,true)]
    [InlineData("[{\"id\":0,\"isDefault\":true,\"is4k\":true}]",0,false,false)]
    [InlineData("[{\"id\":0,\"isDefault\":true,\"is4k\":true}]",0,true,true)]
    [InlineData("[{\"id\":1,\"isDefault\":false,\"is4k\":false}]",1,false,true)]
    [InlineData("[{\"id\":0,\"isDefault\":false,\"is4k\":false}]",0,false,false)]
    [InlineData("[{\"id\":0,\"isDefault\":true,\"is4k\":false},{\"id\":1,\"isDefault\":true,\"is4k\":false}]",0,false,false)]
    [InlineData("[{\"id\":0}]",0,false,false)]
    [InlineData("[]",0,false,false)]
    [InlineData("{}",0,false,false)]
    public void EffectiveRouteMustAgreeWithReviewedScope(string json,int service,bool quality,bool expected)
        => Assert.Equal(expected,SeerrRouting.Matches(JsonSerializer.Deserialize<JsonElement>(json),service,quality));
}
