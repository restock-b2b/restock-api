using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Restock.Api.OpenApi;

/// <summary>
/// Restores HTTP header parameters to their declared names (<c>Idempotency-Key</c>).
/// </summary>
/// <remarks>
/// <c>DescribeAllParametersInCamelCase</c> keeps query parameters consistent with the JSON bodies,
/// but it renames headers too (<c>idempotency-Key</c>). Header names are case-insensitive, so the
/// API still works, but generated clients and the documentation would show a name nobody uses.
/// </remarks>
internal sealed class HeaderNamesOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (operation.Parameters is null) return;
        var declared = context.ApiDescription.ParameterDescriptions
            .Where(p => p.Source == BindingSource.Header)
            .Select(p => p.Name)
            .ToList();

        foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>().Where(p => p.In == ParameterLocation.Header))
        {
            var name = declared.FirstOrDefault(d => string.Equals(d, parameter.Name, StringComparison.OrdinalIgnoreCase));
            if (name is not null) parameter.Name = name;
        }
    }
}
