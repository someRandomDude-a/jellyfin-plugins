using Jellyfin.Plugin.Notifications;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Notifications.Tests;

public sealed class WebInjectionTests
{
    [Fact] public async Task OversizedNativeResponseStreamsUnchangedBeforeDownstreamCompletes()
    {
        using var services=new ServiceCollection().AddOptions().AddLogging().BuildServiceProvider();var builder=new ApplicationBuilder(services);
        using var output=new MemoryStream();var chunk=new byte[1024*1024];Array.Fill(chunk,(byte)'x');
        new WebInjection().Configure(app=>app.Run(async context=>{
            context.Response.ContentType="text/html";
            await context.Response.Body.WriteAsync(chunk);await context.Response.Body.WriteAsync(chunk);await context.Response.Body.WriteAsync(chunk);
            Assert.Equal(3L*chunk.Length,output.Length);
        }))(builder);
        var context=new DefaultHttpContext{RequestServices=services};context.Request.Method="GET";context.Request.Path="/web/index.html";context.Response.Body=output;
        await builder.Build()(context);Assert.Equal(3L*chunk.Length,output.Length);Assert.All(output.ToArray(),b=>Assert.Equal((byte)'x',b));
    }
    [Fact] public async Task SmallNativeHtmlStillReceivesExactlyOneBootstrap()
    {
        using var services=new ServiceCollection().AddOptions().AddLogging().BuildServiceProvider();var builder=new ApplicationBuilder(services);
        new WebInjection().Configure(app=>app.Run(async context=>{context.Response.ContentType="text/html";await context.Response.WriteAsync("<html><body>native</body></html>");}))(builder);
        using var output=new MemoryStream();var context=new DefaultHttpContext{RequestServices=services};context.Request.Method="GET";context.Request.PathBase="/jellyfin";context.Request.Path="/web/index.html";context.Response.Body=output;
        await builder.Build()(context);var html=System.Text.Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("native",html);Assert.Contains("/jellyfin/Notifications/assets/bell.js",html);Assert.Equal(1,html.Split("data-notifications-bootstrap").Length-1);
    }
}
