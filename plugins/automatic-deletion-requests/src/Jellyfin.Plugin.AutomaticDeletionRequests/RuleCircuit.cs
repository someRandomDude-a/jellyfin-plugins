using System.Text.Json;
using global::DeletionQueue.Core.Workflows;

namespace Jellyfin.Plugin.AutomaticDeletionRequests;

public sealed record CircuitNode(string Id, string Kind, float X, float Y, string[] Inputs)
{
    public Condition? Condition { get; init; }
    public RuleCircuit? Circuit { get; init; }
    public string? Name { get; init; }
    public string? Source { get; init; }
    public bool Expanded { get; init; }
    public bool ValueInput { get; init; }
    public string? ValueType { get; init; }
    public string? ValueUnit { get; init; }
    public JsonElement? Value { get; init; }
    public string? PresetId { get; init; }
    public Guid? CollectionId { get; init; }
    public ArtworkInput[]? ArtworkInputs { get; init; }
    public string?[]? ArtworkFields { get; init; }
}
public sealed record RuleCircuit(int Version, CircuitNode[] Nodes)
{
    public Dictionary<string, CanvasPoint> Sources {get;init;} = [];
    public float Zoom { get; init; } = 1;
    public float PanX { get; init; }
    public float PanY { get; init; }
}
public sealed record CanvasPoint(float X,float Y);
public static class CircuitRules
{
    public static bool Presentation(CircuitNode node) => node.Kind is "artwork" or "add-collection" or "remove-collection";
    public static bool ArtworkField(MetadataField? field) => field is { Type: "boolean" or "date" or "number" or "text" } &&
        !field.Id.Contains("path", StringComparison.OrdinalIgnoreCase) &&
        !field.Id.StartsWith("seerr.", StringComparison.Ordinal);

    private static bool ScalarType(ArtworkInput input, string? type) =>
        string.Equals(input.Type.ToString(), type, StringComparison.OrdinalIgnoreCase);

    public static Dictionary<string, string> ArtworkValues(CircuitNode node, RuleCircuit circuit,
        IReadOnlyDictionary<string, JsonElement> evidence, IReadOnlyDictionary<string, bool?> trace)
    {
        var values = new Dictionary<string, string>();
        for (var i = 0; i < (node.ArtworkInputs?.Length ?? 0); i++)
        {
            var input = node.ArtworkInputs![i];
            var source = circuit.Nodes.FirstOrDefault(n => n.Id == node.Inputs[i + 1]);
            JsonElement? raw = source?.Kind switch
            {
                "value" => source.Value,
                "metadata" when node.ArtworkFields?[i] is { } field && evidence.TryGetValue(field, out var value) => value,
                null or "metadata" => null,
                _ when trace.GetValueOrDefault(source.Id) is { } signal => JsonSerializer.SerializeToElement(signal),
                _ => null
            };
            var typed = new WorkflowValue(input.Type);
            if (raw is { } v) typed = input.Type switch
            {
                WorkflowValueKind.Boolean when v.ValueKind is JsonValueKind.True or JsonValueKind.False => WorkflowValue.Bool(v.GetBoolean()),
                WorkflowValueKind.Number when v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var number) && double.IsFinite(number) => WorkflowValue.Numeric(number),
                WorkflowValueKind.Date when v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var date) => typed with { Date = date },
                WorkflowValueKind.Text when v.ValueKind == JsonValueKind.String => typed with { Text = v.GetString() },
                _ => typed
            };
            values.Add(input.Name, ArtworkInput.Format(typed));
        }
        return values;
    }
    public static (string Type, string? Unit) ValueContract(Condition condition)
    {
        var field = MetadataCatalog.Find(condition.Field) ?? throw new InvalidOperationException("Unknown value field");
        if (condition.Conversion is { } conversion) return ("number", conversion == "count" ? "items" : conversion.EndsWith("hours", StringComparison.Ordinal) ? "hours" : conversion.EndsWith("days", StringComparison.Ordinal) ? "days" : conversion == "unix-seconds" ? "seconds" : null);
        if (field.Type == "date" && condition.Operator is not ("equals" or "not-equals" or "before" or "after")) return ("number", condition.Operator.Contains("hours", StringComparison.Ordinal) ? "hours" : "days");
        if (field.Type == "list") {
            if (condition.Operator.StartsWith("count-", StringComparison.Ordinal)) return ("number", "items");
            return (condition.Operator is "contains" or "not-contains" or "contains-partial" or "not-contains-partial" ? "text" : "list", null);
        }
        return (field.Type, field.Unit);
    }
    private static Condition Effective(RuleCircuit circuit, CircuitNode node)
    {
        var condition = node.Condition ?? throw new InvalidOperationException("Missing condition");
        if (!node.ValueInput) return condition;
        if (circuit.Version != 3 || condition.UsersField is not null || condition.Operator is "exists" or "not-exists" or "is-unknown" || condition.ReferenceField is not null && condition.Conversion is null || node.Inputs.Length < 2)
            throw new InvalidOperationException("Unusable value input");
        var literal = circuit.Nodes.SingleOrDefault(n => n.Id == node.Inputs[^1]);
        var contract = ValueContract(condition);
        if (literal is not { Kind: "value", Value: { } value } || literal.ValueType != contract.Type || literal.ValueUnit != contract.Unit)
            throw new InvalidOperationException("Incompatible value input");
        return condition with { Value = value };
    }
    public static Dictionary<string, bool?> Trace(RuleCircuit circuit, Func<Condition, bool?> compare) {
        var map=circuit.Nodes.ToDictionary(n=>n.Id); var result=new Dictionary<string,bool?>();
        bool? Value(string id) {
            if(result.TryGetValue(id,out var prior))return prior;
            var n=map[id]; var inputs=n.Inputs.Where(input => input.Length != 0).Select(Value).ToArray();
            bool? value=n.Kind switch { "start"=>true,"value" when n.ValueType=="boolean"=>n.Value?.GetBoolean(),"metadata" or "value"=>null,"condition"=>compare(Effective(circuit,n)),"custom"=>Trace(n.Circuit!,compare)[n.Circuit!.Nodes.Single(x=>x.Kind=="delete").Id],
                 "not"=>!inputs[0],"and" or "delete"=>inputs.Length == 0 || inputs.Contains(false)?false:inputs.Contains(null)?null:true,
                 "artwork" or "add-collection" or "remove-collection"=>Value(n.Inputs[0]),
                "or"=>inputs.Contains(true)?true:inputs.Contains(null)?null:false,
                "xor"=>BooleanSignals.ExactlyOne(inputs),_=>null };
            result[id]=value;return value;
        }
        foreach(var n in circuit.Nodes)Value(n.Id);
        return result;
    }
    public static void Validate(RuleCircuit circuit) { var budget = 0; Check(circuit, 0, ref budget); }
    private static void Check(RuleCircuit circuit, int nesting, ref int budget)
    {
        static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool valid) { if (!valid) throw new InvalidOperationException("Invalid rule circuit"); }
        Require(circuit is not null && nesting <= 4);
        Require(circuit!.Version is 1 or 2 or 3 && circuit.Nodes is { Length: >= 3 and <= 128 } &&
            float.IsFinite(circuit.Zoom) && circuit.Zoom is >= .25f and <= 2 && float.IsFinite(circuit.PanX) && float.IsFinite(circuit.PanY) &&
            Math.Abs(circuit.PanX) <= 10000 && Math.Abs(circuit.PanY) <= 10000);
        budget += circuit.Nodes.Length; Require(budget <= 256);
        Require(circuit.Sources is not null && circuit.Sources.Count<=50 && circuit.Sources.All(p=>p.Key.Length<=100 && p.Value is not null && float.IsFinite(p.Value.X)&&float.IsFinite(p.Value.Y)&&Math.Abs(p.Value.X)<=10000&&Math.Abs(p.Value.Y)<=10000));
        Require(circuit.Nodes.All(n => n is not null && n.Id is { Length: > 0 and <= 100 } && n.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')));
        Require(circuit.Nodes.Select(n => n.Id).Distinct().Count() == circuit.Nodes.Length);
        var map = circuit.Nodes.ToDictionary(n => n.Id);
        var hasPresentation = circuit.Nodes.Any(Presentation);
        Require(!hasPresentation || circuit.Version == 3 && nesting == 0 && circuit.Nodes.Count(Presentation) <= 16);
        Require(circuit.Nodes.Count(n => n.Kind == "start") == (circuit.Version==1?1:0) && circuit.Nodes.Count(n => n.Kind == "delete") == 1);
        foreach (var n in circuit.Nodes) {
            Require(float.IsFinite(n.X) && float.IsFinite(n.Y) && Math.Abs(n.X) <= 10000 && Math.Abs(n.Y) <= 10000 && n.Name?.Length is not > 100 && n.Inputs is not null);
            if (Presentation(n))
            {
                Require(n.Inputs.Length > 0 &&
                    n.Inputs[0] is { } trigger && map.TryGetValue(trigger, out var signal) &&
                    signal.Kind is not ("delete" or "metadata") && (signal.Kind != "value" || signal.ValueType == "boolean") && !Presentation(signal));
                if (n.Kind != "artwork")
                {
                    Require(n.CollectionId is { } collection ? collection != Guid.Empty && n.PresetId is null : WorkflowGraphRules.Identifier(n.PresetId));
                    Require(n.Inputs.Length == 1 && n.ArtworkInputs is null && n.ArtworkFields is null);
                    continue;
                }
                Require(n.CollectionId is null && WorkflowGraphRules.Identifier(n.PresetId) &&
                    n.ArtworkInputs is not null && n.ArtworkFields?.Length == n.ArtworkInputs.Length &&
                    n.Inputs.Length == n.ArtworkInputs.Length + 1);
                ArtworkInput.Validate(n.ArtworkInputs!);
                for (var i = 0; i < n.ArtworkInputs!.Length; i++)
                {
                    var source = n.Inputs[i + 1];
                    var field = n.ArtworkFields![i];
                    Require(source is not null);
                    if (source.Length == 0) { Require(field is null); continue; }
                    Require(map.TryGetValue(source, out var from) && from.Kind != "delete" && !Presentation(from));
                    if (from.Kind == "metadata")
                    {
                        var metadata = field is null ? null : MetadataCatalog.Find(field);
                        Require(ArtworkField(metadata) && metadata!.Source == from.Source && ScalarType(n.ArtworkInputs[i], metadata.Type));
                    }
                    else Require(field is null && ScalarType(n.ArtworkInputs[i], from.Kind == "value" ? from.ValueType : "boolean"));
                }
                Require(n.Condition is null && n.Circuit is null && n.Source is null && !n.ValueInput && n.Value is null && n.ValueType is null && n.ValueUnit is null);
                continue;
            }
            Require(n.PresetId is null && n.CollectionId is null && n.ArtworkInputs is null && n.ArtworkFields is null);
            Require(n.Inputs!.All(id => id is not null && (id.Length == 0 && hasPresentation && n.Kind == "delete" ||
                map.TryGetValue(id, out var source) && source.Kind != "delete" && !Presentation(source))));
            if(circuit.Version==1)Require(n.Inputs.Select((id,index)=>(n.Kind=="delete"&&index==1)==(map[id].Kind=="start")).All(valid=>valid));
            else Require(n.Inputs.Select((id,index) => id.Length == 0 || (n.Kind == "condition"
                ? n.ValueInput && index == n.Inputs.Length-1 ? map[id].Kind == "value" : map[id].Kind == "metadata"
                : map[id].Kind != "metadata" && (map[id].Kind != "value" || map[id].ValueType == "boolean"))).All(valid => valid));
            Require(n.Kind switch { "start"=>circuit.Version==1&&n.Inputs.Length==0,
                "metadata"=>circuit.Version>=2&&n.Inputs.Length==0&&MetadataCatalog.Sources.Contains(n.Source),
                "value"=>circuit.Version==3&&n.Inputs.Length==0,
                 "condition"=>n.Inputs.Length==(circuit.Version==1?0:(n.Condition?.ReferenceField is null && n.Condition?.UsersField is null?1:2)+(n.ValueInput?1:0)),"custom"=>n.Inputs.Length==0,"not" => n.Inputs.Length == 1,
                 "and" or "or" => n.Inputs.Length is >= 2 and <= 128,
                 "xor" => n.Inputs.Length is >= 2 and <= 128 && n.Inputs.Distinct().Count() == n.Inputs.Length,
                 "delete" => circuit.Version==1?n.Inputs.Length == 2 && map[n.Inputs[1]].Kind == "start":n.Inputs.Length==1, _ => false });
            Require(n.Kind=="metadata"||n.Source is null);
            Require(!n.ValueInput || circuit.Version == 3 && n.Kind == "condition");
            Require(n.Kind == "value" || n.Value is null && n.ValueType is null && n.ValueUnit is null);
            if (n.Kind == "value") {
                Require(n.Value is { } literal && literal.ValueKind != JsonValueKind.Undefined && literal.GetRawText().Length <= 500 && n.ValueUnit?.Length is not > 100);
                var value = n.Value!.Value;
                Require(n.ValueType switch {
                    "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number),
                    "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "text" => value.ValueKind == JsonValueKind.String,
                    "user" => value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var user) && user != Guid.Empty,
                    "date" => value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out _),
                    "list" => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= 100 && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String), _ => false });
            }
            Require(n.Kind == "condition" || n.Condition is null); Require(n.Kind == "custom" || n.Circuit is null);
            if (n.Kind == "condition") {
                Require(n.Condition is not null);
                Require(circuit.Version >= 2 || n.Condition!.UsersField is null);
                RuleEngine.Validate(new(0, false, Guid.Empty, Guid.Empty, 24, [new("check", "Check", false, "all", [Effective(circuit,n)])]));
                if(circuit.Version>=2)Require(map[n.Inputs[0]].Source==MetadataCatalog.Find(n.Condition!.Field)!.Source);
                if(circuit.Version>=2&&n.Condition!.ReferenceField is {} reference)Require(map[n.Inputs[1]].Source==MetadataCatalog.Find(reference)!.Source);
                if(circuit.Version>=2&&n.Condition!.UsersField is {} userField)Require(map[n.Inputs[1]].Source==MetadataCatalog.Find(userField)!.Source);
            }
            if (n.Kind == "custom") { Require(n.Circuit is not null); Check(n.Circuit!, nesting + 1, ref budget); }
        }
        var visiting = new HashSet<string>(); var complete = new HashSet<string>();
        void Visit(string id, int depth) {
            Require(depth <= 64 && !visiting.Contains(id)); if (complete.Contains(id)) return;
            visiting.Add(id); foreach (var input in map[id].Inputs.Where(input => input.Length != 0)) Visit(input, depth + 1); visiting.Remove(id); complete.Add(id);
        }
        foreach (var n in circuit.Nodes) Visit(n.Id, 0);
        Require(Conditions(circuit).Any());
    }
    public static IEnumerable<Condition> Conditions(RuleCircuit circuit) => circuit.Nodes.SelectMany(n => n.Kind == "condition" ? new[] { Effective(circuit,n) } : n.Kind == "custom" ? Conditions(n.Circuit!) : Array.Empty<Condition>());

    private static IEnumerable<CircuitNode> ConnectedNodes(RuleCircuit circuit, bool presentation)
    {
        var nodes = circuit.Nodes.ToDictionary(node => node.Id);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(circuit.Nodes
            .Where(node => node.Kind == "delete" || presentation && Presentation(node)).Select(node => node.Id));
        while (pending.TryPop(out var id))
        {
            if (!seen.Add(id) || !nodes.TryGetValue(id, out var node)) continue;
            yield return node;
            foreach (var source in node.Inputs) pending.Push(source);
        }
    }

    internal static IEnumerable<Condition> ConnectedConditions(RuleCircuit circuit, bool presentation) =>
        ConnectedNodes(circuit, presentation).SelectMany(node => node.Kind == "condition" ? [Effective(circuit, node)] :
            node.Circuit is { } nested ? ConnectedConditions(nested, false) : []);

    internal static IEnumerable<string> ArtworkMetadata(RuleCircuit circuit) => circuit.Nodes
        .Where(node => node.Kind == "artwork" && node.Inputs[0].Length > 0)
        .SelectMany(node => node.ArtworkFields?.Where((_, index) => node.Inputs[index + 1].Length > 0) ?? [])
        .OfType<string>();
    public static bool Evaluate(RuleCircuit circuit, Func<Condition, bool> compare)
    {
        var map = circuit.Nodes.ToDictionary(n => n.Id); var cache = new Dictionary<string, bool>();
        bool Value(string id) {
            if (cache.TryGetValue(id, out var prior)) return prior;
            var n = map[id];
            return cache[id] = n.Kind switch {
                "start" => true, "value" when n.ValueType == "boolean" => n.Value?.GetBoolean() == true,
                "condition" => compare(Effective(circuit,n)), "custom" => Evaluate(n.Circuit!, compare),
                "not" => !Value(n.Inputs[0]), "and" => n.Inputs.All(Value), "or" => n.Inputs.Any(Value),
                "xor" => BooleanSignals.ExactlyOne(n.Inputs.Select(input => (bool?)Value(input))) == true,
                "delete" => n.Inputs.All(input => input.Length != 0 && Value(input)), _ => false
            };
        }
        return Value(circuit.Nodes.Single(n => n.Kind == "delete").Id);
    }
}
