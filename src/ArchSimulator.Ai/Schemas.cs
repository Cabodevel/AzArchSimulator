using System.Text.Json;
using System.Text.Json.Nodes;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Ai;

/// <summary>Listas separadas y todos los campos obligatorios: los modelos locales omiten lo opcional.</summary>
public static class Schemas
{
    private static JsonObject Str() => new JsonObject { ["type"] = "string" };

    private static JsonObject OneOf(IEnumerable<string> v) => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. v.Select(x => (JsonNode)x)]) };

    private static JsonObject Arr(JsonNode item) => new JsonObject { ["type"] = "array", ["items"] = item };

    private static JsonObject Obj(params (string Key, JsonNode Node)[] props)
    {
        var o = new JsonObject();
        foreach (var (k, n) in props)
            o[k] = n;
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = o,
            ["required"] = new JsonArray([.. props.Select(p => (JsonNode)p.Key)]),
            ["additionalProperties"] = false,
        };
    }

    private static JsonObject Set() => Arr(Obj(("id", Str()), ("key", Str()), ("value", Str()), ("quote", Str())));

    private static JsonObject Add() =>
        Arr(Obj(("id", Str()), ("service", OneOf(ServiceCatalog.All.Select(s => s.Id))), ("name", Str()), ("parent", Str()), ("quote", Str())));

    private static JsonObject Connect() =>
        Arr(
            Obj(
                ("kind", OneOf(Enum.GetNames<LinkKind>().Select(JsonNamingPolicy.CamelCase.ConvertName))),
                ("from", Str()),
                ("to", Str()),
                ("props", Arr(Obj(("key", Str()), ("value", Str()), ("quote", Str()))))
            )
        );

    private static JsonElement Done(JsonNode n) => JsonSerializer.SerializeToElement(n);

    public static JsonElement Topology { get; } =
        Done(Obj(("summary", Str()), ("add", Add()), ("connect", Connect()), ("remove", Arr(Str())), ("assumptions", Arr(Str())), ("questions", Arr(Str()))));
    public static JsonElement Properties { get; } = Done(Obj(("set", Set())));
    public static JsonElement Fix { get; } = Done(Obj(("add", Add()), ("connect", Connect()), ("set", Set()), ("remove", Arr(Str()))));
    public static JsonElement Advice { get; } =
        Done(Obj(("summary", Str()), ("observations", Arr(Obj(("title", Str()), ("detail", Str()), ("elements", Arr(Str())))))));
}
