using System.Text.Json.Nodes;

namespace Ams.Infrastructure.Services;

public static class AzureOpenAiDictionarySchema
{
    public static bool Translate(JsonNode? schema)
    {
        if (schema is JsonArray array) return array.Select(Translate).ToArray().Any(x => x);
        if (schema is not JsonObject obj) return false;
        if (obj["additionalProperties"] is JsonObject valueSchema && obj["properties"] is null)
        {
            var value = valueSchema.DeepClone();
            Translate(value);
            obj.Clear();
            obj["type"] = "array";
            obj["description"] = "Dictionary represented as key/value entries. Preserve exact field names as keys; use an empty array for an empty dictionary. Keys must be unique.";
            obj["items"] = new JsonObject
            {
                ["type"] = "object", ["additionalProperties"] = false,
                ["properties"] = new JsonObject { ["key"] = new JsonObject { ["type"] = "string" }, ["value"] = value },
                ["required"] = new JsonArray("key", "value")
            };
            return true;
        }
        var changed = false;
        foreach (var key in new[] { "properties", "items", "anyOf", "oneOf", "allOf", "$defs", "definitions" })
        {
            if (obj[key] is JsonObject map && key is "properties" or "$defs" or "definitions")
            {
                foreach (var entry in map) changed |= Translate(entry.Value);
            }
            else changed |= Translate(obj[key]);
        }
        return changed;
    }

    public static JsonNode? Restore(JsonNode? content, JsonNode? schema)
    {
        if (content is null || schema is not JsonObject obj) return content;
        if (obj["additionalProperties"] is JsonObject valueSchema && obj["properties"] is null)
        {
            if (content is not JsonArray entries) throw new InvalidOperationException("Azure OpenAI returned an invalid dictionary representation.");
            var dictionary = new JsonObject();
            foreach (var entry in entries)
            {
                if (entry is not JsonObject item || item["key"] is not JsonValue keyNode || !keyNode.TryGetValue<string>(out var key) || !item.ContainsKey("value"))
                    throw new InvalidOperationException("Azure OpenAI returned an invalid dictionary entry.");
                if (dictionary.ContainsKey(key)) throw new InvalidOperationException("Azure OpenAI returned duplicate dictionary keys. No draft changes were saved.");
                dictionary[key] = Restore(item["value"]?.DeepClone(), valueSchema);
            }
            return dictionary;
        }
        if (content is JsonObject data && obj["properties"] is JsonObject properties)
            foreach (var property in properties)
                if (data.ContainsKey(property.Key)) data[property.Key] = Restore(data[property.Key]?.DeepClone(), property.Value);
        if (content is JsonArray array && obj["items"] is JsonObject items)
            for (var i = 0; i < array.Count; i++) array[i] = Restore(array[i]?.DeepClone(), items);
        return content;
    }
}
