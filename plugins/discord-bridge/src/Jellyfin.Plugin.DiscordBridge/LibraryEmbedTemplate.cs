using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Discord;
using Jellyfin.LibraryNotifications;

namespace Jellyfin.Plugin.DiscordBridge;

internal sealed partial record LibraryEmbedTemplate(
    string? Title, string? Description, uint? Color, string? Timestamp,
    LibraryEmbedTemplate.FooterContent? Footer, LibraryEmbedTemplate.AuthorContent? Author,
    LibraryEmbedTemplate.FieldContent?[]? Fields, LibraryEmbedTemplate.ArtworkContent? Image,
    LibraryEmbedTemplate.ArtworkContent? Thumbnail)
{
    public const string Example = """
        {
          "title": "{{announcement}}",
          "description": "**{{title}}**\n{{details}}",
          "color": 5793266,
          "timestamp": "{{addedAt}}",
          "thumbnail": { "url": "{{artwork}}" }
        }
        """;

    private const string Artwork = "{{artwork}}";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 5
    };

    [GeneratedRegex(@"\{\{(.*?)\}\}|\{\{|\}\}", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();

    public static LibraryEmbedTemplate Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > 8192) throw new LibraryEmbedException("size", "Use at most 8 KB of JSON.");
        try
        {
            return JsonSerializer.Deserialize<LibraryEmbedTemplate>(json, Json)
                ?? throw new LibraryEmbedException("json", "Enter a JSON object for one embed.");
        }
        catch (JsonException)
        {
            throw new LibraryEmbedException("json", "Check the JSON and use only the listed fields.");
        }
    }

    public Embed Render(LibraryNotice notice, bool hasArtwork)
    {
        if (Color > 0xffffff) throw new LibraryEmbedException("color", "Color must be a number from 0 to 16777215.");
        if (Timestamp is not (null or "{{addedAt}}")) throw new LibraryEmbedException("timestamp", "Use {{addedAt}} for the timestamp.");
        if (Image is not null && Image.Url != Artwork || Thumbnail is not null && Thumbnail.Url != Artwork)
            throw new LibraryEmbedException("artwork", "Use {{artwork}} for image and thumbnail URLs.");
        if (Fields is { Length: > 25 }) throw new LibraryEmbedException("field_count", "Use no more than 25 fields.");

        var lines = notice.Body.Split('\n', 2);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["announcement"] = notice.Kind == "episode" ? "New episode available" : "New movie available",
            ["title"] = LibraryDiscordCard.Plain(lines[0].Trim()),
            ["details"] = lines.Length == 2 ? LibraryDiscordCard.Plain(lines[1].Trim()) : "",
            ["kind"] = notice.Kind == "episode" ? "Episode" : "Movie"
        };
        var total = 0;
        var card = new EmbedBuilder();
        if (RenderText(Title, 256, "Title") is { } title) card.WithTitle(title);
        if (RenderText(Description, 4096, "Description") is { } description) card.WithDescription(description);
        if (Color is { } color) card.WithColor(new Color(color));
        if (Timestamp is not null) card.WithTimestamp(notice.OccurredAt);
        if (Footer is not null) card.WithFooter(Required(Footer.Text, 2048, "Footer text"));
        if (Author is not null) card.WithAuthor(Required(Author.Name, 256, "Author name"));
        foreach (var field in Fields ?? [])
        {
            if (field is null) throw new LibraryEmbedException("required_text", "Each field needs a name and value.");
            card.AddField(Required(field.Name, 256, "Field name"), Required(field.Value, 1024, "Field value"), field.Inline);
        }
        if (hasArtwork)
        {
            var attachment = "attachment://" + LibraryDiscordCard.ArtworkName;
            if (Image is not null) card.WithImageUrl(attachment);
            if (Thumbnail is not null) card.WithThumbnailUrl(attachment);
        }
        if (total is 0 or > 6000) throw new LibraryEmbedException("total", "Use between 1 and 6000 characters of embed text.");
        return card.Build();

        string? RenderText(string? template, int limit, string label)
        {
            if (template is null) return null;
            var text = Tokens().Replace(template, token => values.TryGetValue(token.Groups[1].Value, out var value)
                ? value : throw new LibraryEmbedException("variable", "Use only the listed variables.")).Trim();
            if (text.Length > limit) throw new LibraryEmbedException("text_limit", $"{label} must be {limit} characters or fewer after filling in variables.");
            total += text.Length;
            return text.Length == 0 ? null : text;
        }

        string Required(string? template, int limit, string label) =>
            RenderText(template, limit, label) ?? throw new LibraryEmbedException("required_text", $"{label} cannot be empty.");
    }

    public static LibraryNotice Sample(string kind) => new(Guid.NewGuid(), Guid.NewGuid(), [], kind, "Library addition",
        kind == "episode" ? "Example series · Season 1, episode 2\nA new beginning" : "Example movie (2030)",
        new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero), []);

    public sealed record FooterContent(string? Text);
    public sealed record AuthorContent(string? Name);
    public sealed record FieldContent(string? Name, string? Value, bool Inline);
    public sealed record ArtworkContent(string? Url);
}

internal sealed class LibraryEmbedException(string reason, string message) : ArgumentException(message)
{
    public string Code => "invalid_embed_" + reason;
}
