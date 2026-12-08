using AccountHub.Api;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Notifications;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Notifications.Tests;

public sealed class PushImageTests
{
    [Theory]
    [InlineData("valid")] [InlineData("hidden")] [InlineData("disabled")] [InlineData("remote")]
    [InlineData("large-input")] [InlineData("large-output")] [InlineData("wrong-format")] [InlineData("bad-bytes")]
    public async Task NativeArtworkRequiresVisibilityAndBoundedLocalJpegProcessing(string mode)
    {
        var root=Path.Combine(Path.GetTempPath(),"opencode","push-art-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try {
            var user=new User("synthetic","auth","reset"){Id=Guid.NewGuid()};if(mode=="disabled")user.SetPermission(PermissionKind.IsDisabled,true);
            var users=new Mock<IUserManager>();users.Setup(value=>value.GetUserById(user.Id)).Returns(user);
            var item=new Mock<BaseItem>{CallBase=true};item.Object.Id=Guid.NewGuid();item.Setup(value=>value.IsVisibleStandalone(user)).Returns(mode!="hidden");
            item.Object.ImageInfos=[new(){Type=ImageType.Primary,Path=mode=="remote"?"https://evil.invalid/art":Path.Combine(root,"source.jpg")}];
            await File.WriteAllBytesAsync(Path.Combine(root,"source.jpg"),[0xff,0xd8,0xff,0xd9]);
            var library=new Mock<ILibraryManager>();library.Setup(value=>value.GetItemById(item.Object.Id)).Returns(item.Object);
            var output=Path.Combine(root,"rendered.jpg");await File.WriteAllBytesAsync(output,mode=="large-output"?new byte[250001]:mode=="bad-bytes"?[1,2,3]:[0xff,0xd8,0xff,0xd9]);
            var processor=new Mock<IImageProcessor>();processor.Setup(value=>value.GetImageDimensions(item.Object,It.IsAny<ItemImageInfo>())).Returns(mode=="large-input"?new ImageDimensions(8192,8192):new ImageDimensions(1200,1800));
            processor.Setup(value=>value.ProcessImage(It.Is<ImageProcessingOptions>(options=>options.ItemId==item.Object.Id&&options.MaxWidth==640&&options.MaxHeight==360&&options.Quality==80&&options.SupportedOutputFormats.Single()==ImageFormat.Jpg))).ReturnsAsync((output,mode=="wrong-format"?"text/html":"image/jpeg",DateTime.UtcNow));
            var services=new ServiceCollection();services.AddSingleton(users.Object);services.AddSingleton(library.Object);services.AddSingleton(processor.Object);using var provider=services.BuildServiceProvider();
            var host=new NativeHost(provider,new Storage(new Mock<IApplicationPaths>().Object));
            var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.updated","info","Movie","Review",[],true,DateTimeOffset.UtcNow,Metadata:new(){["imageItemId"]=item.Object.Id.ToString("D")});
            var result=await host.PushImageAsync(user.Id,entry,default);
            if(mode=="valid")Assert.StartsWith("data:image/jpeg;base64,",result);else Assert.Null(result);
            processor.Verify(value=>value.ProcessImage(It.IsAny<ImageProcessingOptions>()),mode is "hidden" or "disabled" or "remote" or "large-input"?Times.Never():Times.Once());
        } finally { Directory.Delete(root,true); }
    }
}
