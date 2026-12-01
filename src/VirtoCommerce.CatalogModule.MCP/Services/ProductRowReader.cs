using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The product rows of a call, as the agent writes them: Catalog's fields are the row's own, and another part's section
// sits under its part's name, such as "price". A field the row does not take, or a value of the wrong type, refuses the
// row only: the other rows of the call go on.
public class ProductRowReader(IProductSetupService setupService)
{
    // Inputs are read with the names the agent sees; a field a section does not have is refused, not ignored.
    private static readonly JsonSerializerOptions _options = new(McpSerialization.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    // Catalog's fields as the agent writes them: sku, name, category, parent_sku and the others.
    public static IReadOnlyList<string> CatalogFields { get; } = typeof(CatalogProductSection).GetProperties()
        .Select(x => McpSerialization.Options.PropertyNamingPolicy?.ConvertName(x.Name) ?? x.Name)
        .ToList();

    public virtual IList<ProductSetupRow> Read(IList<JsonElement> products)
    {
        var parts = setupService.GetParts()
            .OfType<IProductSetupSection>()
            .Where(x => !x.Name.EqualsIgnoreCase(CatalogProductSetupPart.PartName))
            .ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var rows = new List<ProductSetupRow>();

        for (var i = 0; i < products.Count; i++)
        {
            rows.Add(ReadRow(products[i], i + 1, parts));
        }

        return rows;
    }

    protected virtual ProductSetupRow ReadRow(JsonElement element, int number, IDictionary<string, IProductSetupSection> parts)
    {
        var row = AbstractTypeFactory<ProductSetupRow>.TryCreateInstance();
        row.Number = number;

        if (element.ValueKind != JsonValueKind.Object)
        {
            row.Errors.Add("A row is an object: { \"sku\": ..., \"name\": ..., \"category\": ... }.");
            return row;
        }

        var catalogFields = new JsonObject();
        foreach (var field in element.EnumerateObject())
        {
            if (CatalogFields.Contains(field.Name, StringComparer.Ordinal))
            {
                catalogFields[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            }
            else if (parts.TryGetValue(field.Name, out var part))
            {
                row.Sections[part.Name] = ReadSection(row, field.Name, field.Value, part.SectionType);
            }
            else
            {
                row.Errors.Add($"'{field.Name}' is not a field of a product row. A row takes {string.Join(", ", CatalogFields)}" +
                    (parts.Count > 0 ? $", and the sections {string.Join(", ", parts.Keys)}." : "."));
            }
        }

        var section = (CatalogProductSection)ReadSection(row, null, JsonSerializer.SerializeToElement(catalogFields), typeof(CatalogProductSection));
        row.Sections[CatalogProductSetupPart.PartName] = section;
        row.Sku = section?.Sku?.Trim();

        if (section != null && string.IsNullOrEmpty(row.Sku))
        {
            row.Errors.Add("sku is required: the key of every row.");
        }

        return row;
    }

    // A section read into its type; a value of the wrong type refuses the row with the field's path. The refusal of another
    // part's section repeats the shape the part describes, so the agent can write it.
    protected virtual object ReadSection(ProductSetupRow row, string sectionName, JsonElement element, Type type)
    {
        try
        {
            return element.Deserialize(type, _options);
        }
        catch (JsonException ex)
        {
            var path = ex.Path?.TrimStart('$', '.');
            var unknown = GetUnmappedField(ex.Message);
            // The path of an unknown field may end with its name already.
            var parts = unknown == null || path?.EndsWith(unknown, StringComparison.Ordinal) == true ? new[] { sectionName, path } : [sectionName, path, unknown];
            var field = string.Join(".", parts.Where(x => !string.IsNullOrEmpty(x)));
            var refusal = unknown != null ? $"'{field}' is not a field of a product row." : $"'{field}' has a value of the wrong type.";
            var shape = GetSectionShape(sectionName, type);

            row.Errors.Add(shape == null ? refusal : $"{refusal} {sectionName}: {shape}");
            return null;
        }
    }

    // The shape a part gives its section ([Description] on its SectionType); null for Catalog's own fields, which the tool's
    // description lists, and for a part that gives none.
    protected virtual string GetSectionShape(string sectionName, Type type)
    {
        return sectionName == null ? null : type.GetCustomAttribute<DescriptionAttribute>()?.Description;
    }

    // The field an unmapped-member error names ("The JSON property 'colour' could not be mapped ..."); null for another error.
    protected virtual string GetUnmappedField(string message)
    {
        if (message?.Contains("could not be mapped", StringComparison.Ordinal) != true)
        {
            return null;
        }

        var start = message.IndexOf('\'');
        var end = start < 0 ? -1 : message.IndexOf('\'', start + 1);

        return end > start ? message[(start + 1)..end] : null;
    }
}
