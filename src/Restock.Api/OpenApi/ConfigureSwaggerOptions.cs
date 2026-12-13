using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Restock.Api.OpenApi;

/// <summary>One OpenAPI document per API version, generated from the controllers.</summary>
public sealed class ConfigureSwaggerOptions(IApiVersionDescriptionProvider provider) : IConfigureOptions<SwaggerGenOptions>
{
    private const string BearerScheme = "Bearer";

    public void Configure(SwaggerGenOptions options)
    {
        foreach (var description in provider.ApiVersionDescriptions)
        {
            options.SwaggerDoc(description.GroupName, new OpenApiInfo
            {
                Title = "Restock API",
                Version = description.ApiVersion.ToString(),
                Description = "B2B distribution platform." + (description.IsDeprecated ? " This version is deprecated." : ""),
            });
        }

        options.AddSecurityDefinition(BearerScheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Paste the accessToken from /auth/login (without the 'Bearer ' prefix).",
        });
        options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(BearerScheme, document)] = [],
        });

        // Matches DecimalStringConverter: decimals are strings on the wire.
        options.MapType<decimal>(() => new OpenApiSchema { Type = JsonSchemaType.String, Format = "decimal" });
        options.MapType<decimal?>(() => new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, Format = "decimal" });

        // Make the document as precise as the C# types, so generated clients are too: a field the
        // API always sends is required, `string?` is nullable, and query parameters use the same
        // camelCase as the JSON bodies (binding is case-insensitive, so this changes no behavior).
        options.SupportNonNullableReferenceTypes();
        options.NonNullableReferenceTypesAsRequired();
        options.SchemaFilter<RequiredValueTypesSchemaFilter>();
        options.DescribeAllParametersInCamelCase();
        options.OperationFilter<HeaderNamesOperationFilter>();

        // XML comments of the controllers (operations, and tag descriptions from the controller
        // summaries) and of the Application layer (request and response models).
        foreach (var assembly in new[] { "Restock.Api", "Restock.Application" })
        {
            var xml = Path.Combine(AppContext.BaseDirectory, assembly + ".xml");
            if (File.Exists(xml)) options.IncludeXmlComments(xml, includeControllerXmlComments: assembly == "Restock.Api");
        }
    }
}
