using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.DiscordBridge;

internal static class LibraryDiscordArtwork
{
    private static readonly SemaphoreSlim Encoders = new(1);

    internal static async Task<byte[]?> RenderAsync(BaseItem item, IImageProcessor processor, CancellationToken ct)
    {
        if (!await Encoders.WaitAsync(0, ct)) return null;
        try
        {
            // No remote fetch, original upload, parent artwork or caller-supplied path.
            var image = item.GetImageInfo(ImageType.Primary, 0);
            if (image is null || !image.IsLocalFile || new FileInfo(image.Path).Length is <= 0 or > 8_388_608)
                return null;
            var dimensions = processor.GetImageDimensions(item, image);
            if (dimensions.Width <= 0 || dimensions.Height <= 0 || dimensions.Width > 8192 ||
                dimensions.Height > 8192 || (long)dimensions.Width * dimensions.Height > 16_000_000)
                return null;

            // Jellyfin's image processor has no cancellation parameter. Keep the
            // encoder permit until it returns, and never upload an original file.
            var rendered = await processor.ProcessImage(new()
            {
                Item = item,
                ItemId = item.Id,
                Image = image,
                ImageIndex = 0,
                // Force a resize even for small source JPEGs so native
                // processing re-encodes rather than returning the original.
                MaxWidth = Math.Clamp(dimensions.Width * 9 / 10, 1, 720),
                MaxHeight = Math.Clamp(dimensions.Height * 9 / 10, 1, 720),
                Quality = 80,
                SupportedOutputFormats = [ImageFormat.Jpg]
            });
            ct.ThrowIfCancellationRequested();
            if (rendered.MimeType != "image/jpeg" ||
                string.Equals(Path.GetFullPath(rendered.Path), Path.GetFullPath(image.Path), StringComparison.OrdinalIgnoreCase))
                return null;
            await using var stream = new FileStream(rendered.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, true);
            if (stream.Length is < 3 or > 500_000) return null;
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, ct);
            return bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff ? bytes : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Unavailable artwork must not prevent a text announcement.
            return null;
        }
        finally { Encoders.Release(); }
    }
}
