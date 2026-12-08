using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeletionQueue.Core.Workflows;

public sealed record WorkflowExport(int Version, string Format, RequestHandler Handler)
{
    public string[] Warnings { get; init; } = [];
    public WorkflowGraph? ExternalGraph { get; init; }
}

public static class WorkflowDocuments
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32,
        Converters = { new DocumentIdConverter() }
    };

    private sealed class DocumentIdConverter : JsonConverter<Guid>
    {
        // Jellyfin emits compact GUIDs; standalone JSON tools typically use
        // the hyphenated representation for the same identifier.
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var text = reader.GetString();
                if (Guid.TryParseExact(text, "N", out var id) || Guid.TryParseExact(text, "D", out id)) return id;
            }
            throw new JsonException("Invalid identifier.");
        }

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    public static WorkflowExport Export(RequestHandler handler, bool external)
    {
        if (external) throw new QueueException("UnsupportedWorkflowDocumentVersion");
        WorkflowGraphRules.Validate(handler.Graph, handler.Enabled);
        return new(1, "deletion-requests", handler with { Enabled = false });
    }

    public static RequestHandler Import(string document, string newId)
    {
        if (!WorkflowGraphRules.Identifier(newId)) throw new QueueException("InvalidWorkflowDocument");
        var parsed = Read(document);
        if (parsed.ValueKind != JsonValueKind.Object) throw new QueueException("InvalidWorkflowDocument");
        WorkflowExport? native = null;
        try { native = parsed.Deserialize<WorkflowExport>(Json); }
        catch (JsonException) { /* Unknown upstream shape is retained as a disabled placeholder. */ }
        if (native is { Version: 1, Format: "deletion-requests", Handler: not null, ExternalGraph: null, Warnings.Length: 0 })
        {
            var handler = native.Handler with { Id = newId, Enabled = false };
            ValidateHandlers([handler]);
            return handler;
        }
        if (parsed.EnumerateObject().Any(property => property.Name.Equals("format", StringComparison.OrdinalIgnoreCase)))
            throw new QueueException("UnsupportedWorkflowDocumentVersion");
        // Keep unsupported semantics inspectable, never drop them or enable a partial
        // translation. Provider credentials/connection documents are not rule imports.
        var raw = parsed.GetRawText();
        if (raw.Length > 16000) throw new QueueException("UnsupportedWorkflowDocumentTooLarge");
        return new(newId, "Imported rule — replacement required", false,
            new(1, [new("unsupported", WorkflowNodeKind.Unsupported) { Name = "Unsupported imported rule", Description = "Replace unsupported fields/actions before enabling.", UnsupportedPayload = raw }], []));
    }

    public static JsonElement Read(string document)
    {
        if (document is null || Encoding.UTF8.GetByteCount(document) > 262144) throw new QueueException("InvalidWorkflowDocument");
        try
        {
            using var parsed = JsonDocument.Parse(document, new() { MaxDepth = 32 });
            RequireUniqueProperties(parsed.RootElement);
            RejectSecrets(parsed.RootElement);
            return parsed.RootElement.Clone();
        }
        catch (JsonException) { throw new QueueException("InvalidWorkflowDocument"); }
    }

    public static T Decode<T>(JsonElement document)
    {
        try { return document.Deserialize<T>(Json) ?? throw new QueueException("InvalidWorkflowDocument"); }
        catch (JsonException) { throw new QueueException("InvalidWorkflowDocument"); }
    }

    public static void ValidateHandlers(RequestHandler[] handlers)
    {
        WorkflowGraphRules.Validate(new() { Handlers = handlers });
        foreach (var handler in handlers) WorkflowFactCatalog.ValidateFields(handler.Graph);
    }

    private static void RequireUniqueProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject()) { if (!names.Add(property.Name)) throw new QueueException("AmbiguousWorkflowDocument"); RequireUniqueProperties(property.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RequireUniqueProperties(item);
    }
    private static void RejectSecrets(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
            {
                if (property.Name.Equals("apiKey", StringComparison.OrdinalIgnoreCase) || property.Name.Equals("password", StringComparison.OrdinalIgnoreCase) || property.Name.Equals("token", StringComparison.OrdinalIgnoreCase) || property.Name.Equals("connection", StringComparison.OrdinalIgnoreCase))
                    throw new QueueException("WorkflowImportContainsConnectionData");
                RejectSecrets(property.Value);
            }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RejectSecrets(item);
    }

    public static string Yaml(object value)
    {
        var root = JsonSerializer.SerializeToElement(value);
        var text = new StringBuilder();
        void Write(JsonElement element, int indent)
        {
            var prefix = new string(' ', indent);
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (!element.EnumerateObject().Any()) text.Append(prefix).AppendLine("{}");
                foreach (var property in element.EnumerateObject())
                {
                    text.Append(prefix).Append(JsonSerializer.Serialize(property.Name)).Append(':');
                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) { text.AppendLine(); Write(property.Value, indent + 2); }
                    else text.Append(' ').AppendLine(property.Value.GetRawText());
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                if (element.GetArrayLength() == 0) text.Append(prefix).AppendLine("[]");
                foreach (var item in element.EnumerateArray())
                {
                    text.Append(prefix).Append('-');
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array) { text.AppendLine(); Write(item, indent + 2); }
                    else text.Append(' ').AppendLine(item.GetRawText());
                }
            }
        }
        Write(root, 0);
        return text.ToString();
    }
}
