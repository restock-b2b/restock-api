using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Restock.Api.OpenApi;

/// <summary>
/// Marks properties of non-nullable value types (<see cref="Guid"/>, numbers, <see cref="bool"/>,
/// enums, dates) as required in the OpenAPI schema, so generated clients do not type them as optional.
/// </summary>
/// <remarks>
/// <c>NonNullableReferenceTypesAsRequired</c> covers reference types only. A non-nullable value can
/// never be absent from a response: the serializer writes every property. A property whose record
/// constructor parameter has a default value (<c>bool IsActive = true</c>) stays optional, because
/// a request may leave it out.
/// </remarks>
internal sealed class RequiredValueTypesSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema target || target.Properties is not { Count: > 0 } properties) return;

        var defaulted = context.Type.GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Where(p => p.HasDefaultValue && p.Name is not null)
            .Select(p => p.Name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var property in context.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                       ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (!properties.ContainsKey(name)) continue;

            if (defaulted.Contains(property.Name))
            {
                // Swashbuckle's non-nullable handling marks these required too; a default means optional.
                target.Required?.Remove(name);
            }
            else if (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null)
            {
                (target.Required ??= new HashSet<string>()).Add(name);
            }
        }
    }
}
