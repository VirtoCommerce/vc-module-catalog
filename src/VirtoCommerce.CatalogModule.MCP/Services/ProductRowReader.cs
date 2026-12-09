using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// A field the row does not take, or a value of the wrong type, refuses the row only: the other rows go on.
public class ProductRowReader(IProductSetupService setupService)
{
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

    protected virtual object ReadSection(ProductSetupRow row, string sectionName, JsonElement element, Type type)
    {
        try
        {
            // A field a section does not have is refused, not ignored.
            return element.Deserialize(type, McpSerialization.StrictOptions);
        }
        catch (JsonException ex)
        {
            var path = ex.Path?.TrimStart('$', '.');
            var unknown = McpSerialization.TryGetUnmappedMember(ex, out var name) ? name : null;
            // The path of an unknown field may end with its name already.
            string[] parts = unknown == null || path?.EndsWith(unknown, StringComparison.Ordinal) == true ? [sectionName, path] : [sectionName, path, unknown];
            var field = string.Join(".", parts.Where(x => !string.IsNullOrEmpty(x)));
            var refusal = unknown != null ? $"'{field}' is not a field of a product row." : $"'{field}' has a value of the wrong type.";
            var shape = GetSectionShape(sectionName, type);

            row.Errors.Add(shape == null ? refusal : $"{refusal} {sectionName}: {shape}");
            return null;
        }
    }

    // Null for Catalog's own fields, which the tool's description lists.
    protected virtual string GetSectionShape(string sectionName, Type type)
    {
        return sectionName == null ? null : type.GetCustomAttribute<DescriptionAttribute>()?.Description;
    }
}
