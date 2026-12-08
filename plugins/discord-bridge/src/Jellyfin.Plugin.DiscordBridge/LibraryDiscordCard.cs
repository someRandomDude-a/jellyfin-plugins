using Discord;
using Jellyfin.LibraryNotifications;

namespace Jellyfin.Plugin.DiscordBridge;

/// <summary>Explicit media-only shared-channel projection, never a serialized domain/user object.</summary>
public static class LibraryDiscordCard
{
    internal const string ArtworkName = "artwork.jpg";

    public static Embed Create(LibraryNotice notice, bool hasArtwork = false, string? template = null)
    {
        LibraryNoticeFactory.Validate(notice);
        if (template is not null)
        {
            try { return LibraryEmbedTemplate.Parse(template).Render(notice, hasArtwork); }
            catch (LibraryEmbedException) { /* A longer or missing media value can exceed Discord's limits. */ }
        }
        var episode = notice.Kind == "episode";
        var lines = notice.Body.Split('\n', 2);
        var heading = Plain(lines[0].Trim());
        var description = heading.Length > 0 ? $"**{heading}**" : "";
        if (lines.Length == 2 && !string.IsNullOrWhiteSpace(lines[1]))
            description = string.Join("\n", new[] { description, Plain(lines[1].Trim()) }.Where(line => line.Length > 0));

        // Deliberately project media text and a fixed attachment name only.
        var card = new EmbedBuilder()
            .WithTitle(episode ? "New episode available" : "New movie available")
            .WithColor(new Color(episode ? 0x5865F2u : 0x248046u))
            .WithTimestamp(notice.OccurredAt);
        if (description.Length > 0) card.WithDescription(description);
        if (hasArtwork)
        {
            var attachment = "attachment://" + ArtworkName;
            if (episode) card.WithImageUrl(attachment);
            else card.WithThumbnailUrl(attachment);
        }
        return card.Build();
    }

    internal static string Plain(string value) => string.Concat(value.Where(c => !char.IsControl(c))
        .Select(c => c == '@' ? "＠" : "\\`*_~|[]()<>#".Contains(c) ? "\\" + c : c.ToString()));
}
