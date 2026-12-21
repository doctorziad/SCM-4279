using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using RentalService.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RentalService.Swagger;

public sealed class RentalExampleSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(CreateRentalRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4279-R1"),
                ["quantity"] = new OpenApiInteger(3),
                ["days"] = new OpenApiInteger(2),
                ["customerName"] = new OpenApiString("Site Crew Alpha")
            };
        }
        else if (context.Type == typeof(UpdateRentalRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["quantity"] = new OpenApiInteger(4),
                ["days"] = new OpenApiInteger(3),
                ["customerName"] = new OpenApiString("Site Crew Alpha")
            };
        }
        else if (context.Type == typeof(RentalRecord))
        {
            schema.Example = new OpenApiObject
            {
                ["transactionId"] = new OpenApiString("TX-4279-a1b2c3d4e5f6"),
                ["resourceId"] = new OpenApiString("4279-R1"),
                ["quantity"] = new OpenApiInteger(3),
                ["days"] = new OpenApiInteger(2),
                ["cost"] = new OpenApiInteger(6),
                ["remainingCapacity"] = new OpenApiInteger(4293),
                ["customerName"] = new OpenApiString("Site Crew Alpha"),
                ["createdAtUtc"] = new OpenApiString("2026-12-21T10:00:00Z"),
                ["updatedAtUtc"] = new OpenApiString("2026-12-21T10:00:00Z")
            };
        }
        else if (context.Type == typeof(RentalUpdateResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["transactionId"] = new OpenApiString("TX-4279-a1b2c3d4e5f6"),
                ["resourceId"] = new OpenApiString("4279-R1"),
                ["quantity"] = new OpenApiInteger(4),
                ["days"] = new OpenApiInteger(3),
                ["oldCost"] = new OpenApiInteger(6),
                ["newCost"] = new OpenApiInteger(12),
                ["delta"] = new OpenApiInteger(6),
                ["remainingCapacity"] = new OpenApiInteger(4287),
                ["customerName"] = new OpenApiString("Site Crew Alpha"),
                ["createdAtUtc"] = new OpenApiString("2026-12-21T10:00:00Z"),
                ["updatedAtUtc"] = new OpenApiString("2026-12-21T10:05:00Z")
            };
        }
        else if (context.Type == typeof(RentalDeleteResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["transactionId"] = new OpenApiString("TX-4279-a1b2c3d4e5f6"),
                ["resourceId"] = new OpenApiString("4279-R1"),
                ["releasedCost"] = new OpenApiInteger(12),
                ["remainingCapacity"] = new OpenApiInteger(4299),
                ["eventType"] = new OpenApiString("cancelled"),
                ["message"] = new OpenApiString("Rental cancelled and credits released.")
            };
        }
        else if (context.Type == typeof(ResetResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["success"] = new OpenApiBoolean(true),
                ["message"] = new OpenApiString("Credits store reset to seed capacities."),
                ["resources"] = new OpenApiObject
                {
                    ["4279-R1"] = new OpenApiInteger(4299),
                    ["4279-R2"] = new OpenApiInteger(4304),
                    ["4279-R3"] = new OpenApiInteger(4309)
                }
            };
        }
    }
}
