using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FinanceAgent.Api.Api;

/// <summary>
/// Writes the tool catalog as an OpenAPI 2.0 (Swagger) file, the format Power Platform custom connectors
/// import. Response schemas are built from the C# response types, with their [Description] text.
/// </summary>
public static class SwaggerGenerator
{
    public enum AuthKind { EntraId, Demo }

    public static JsonObject Build(string host, AuthKind auth)
    {
        var definitions = new JsonObject();
        var paths = new JsonObject();

        foreach (var tool in ToolCatalog.All)
        {
            var parameters = new JsonArray();
            foreach (var p in tool.Params)
            {
                var param = new JsonObject
                {
                    ["name"] = p.Name,
                    ["in"] = "query",
                    ["type"] = p.Type,
                    ["required"] = p.Required,
                    ["description"] = p.Description,
                    ["x-ms-summary"] = p.Name,
                };
                if (p.Type == "integer") param["format"] = "int32";
                if (p.Enum is not null) param["enum"] = new JsonArray(p.Enum.Select(e => (JsonNode)e!).ToArray());
                if (p.Default is not null) param["default"] = p.Type == "integer" ? JsonValue.Create(int.Parse(p.Default)) : JsonValue.Create(p.Default);
                parameters.Add(param);
            }

            paths[tool.Path] = new JsonObject
            {
                ["get"] = new JsonObject
                {
                    ["operationId"] = tool.OperationId,
                    ["summary"] = tool.Summary,
                    ["description"] = tool.Description,
                    ["parameters"] = parameters,
                    ["responses"] = new JsonObject
                    {
                        ["200"] = new JsonObject { ["description"] = "OK", ["schema"] = SchemaFor(tool.ResponseType, definitions) },
                        ["400"] = new JsonObject { ["description"] = "The request wasn't valid, for example an unknown period." },
                        ["403"] = new JsonObject { ["description"] = "The user's role can't see this data." },
                        ["404"] = new JsonObject { ["description"] = "Not found, or not visible to this user." },
                    },
                },
            };
        }

        var doc = new JsonObject
        {
            ["swagger"] = "2.0",
            ["info"] = new JsonObject
            {
                ["title"] = "Finance Agent",
                ["description"] = "Read-only financial data (P&L, cash, receivables, payables, projects, job cost, CRM pipeline) with per-user access control. All figures are calculated by the service.",
                ["version"] = "1.0",
            },
            ["host"] = host,
            ["basePath"] = "/",
            ["schemes"] = new JsonArray("https"),
            ["consumes"] = new JsonArray(),
            ["produces"] = new JsonArray("application/json"),
            ["paths"] = paths,
            ["definitions"] = definitions,
        };

        if (auth == AuthKind.EntraId)
        {
            doc["securityDefinitions"] = new JsonObject
            {
                ["oauth2_auth"] = new JsonObject
                {
                    ["type"] = "oauth2",
                    ["flow"] = "accessCode",
                    ["authorizationUrl"] = "https://login.microsoftonline.com/common/oauth2/authorize",
                    ["tokenUrl"] = "https://login.windows.net/common/oauth2/authorize",
                    ["scopes"] = new JsonObject(),
                },
            };
            doc["security"] = new JsonArray(new JsonObject { ["oauth2_auth"] = new JsonArray() });
        }
        else
        {
            doc["securityDefinitions"] = new JsonObject
            {
                ["demo_user"] = new JsonObject { ["type"] = "apiKey", ["in"] = "header", ["name"] = "X-Demo-User" },
            };
            doc["security"] = new JsonArray(new JsonObject { ["demo_user"] = new JsonArray() });
        }
        return doc;
    }

    public static string ToJson(JsonObject doc) => doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    private static JsonObject SchemaFor(Type type, JsonObject definitions)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string)) return new() { ["type"] = "string" };
        if (underlying == typeof(DateOnly)) return new() { ["type"] = "string", ["format"] = "date" };
        if (underlying == typeof(int)) return new() { ["type"] = "integer", ["format"] = "int32" };
        if (underlying == typeof(decimal) || underlying == typeof(double)) return new() { ["type"] = "number", ["format"] = "double" };
        if (underlying == typeof(bool)) return new() { ["type"] = "boolean" };
        if (underlying.IsArray) return new() { ["type"] = "array", ["items"] = SchemaFor(underlying.GetElementType()!, definitions) };

        var name = underlying.Name;
        if (!definitions.ContainsKey(name))
        {
            definitions[name] = new JsonObject(); // placeholder, stops recursion
            var props = new JsonObject();
            foreach (var prop in underlying.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var schema = SchemaFor(prop.PropertyType, definitions);
                var description = prop.GetCustomAttribute<DescriptionAttribute>()?.Description;
                // Power Platform doesn't handle allOf well, so a description is only added beside plain types.
                if (description is not null && !schema.ContainsKey("$ref")) schema["description"] = description;
                props[JsonNamingPolicy.CamelCase.ConvertName(prop.Name)] = schema;
            }
            definitions[name] = new JsonObject { ["type"] = "object", ["properties"] = props };
        }
        return new() { ["$ref"] = "#/definitions/" + name };
    }
}
