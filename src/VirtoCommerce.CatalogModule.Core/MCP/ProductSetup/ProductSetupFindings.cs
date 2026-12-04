using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

public class ProductSetupFindings : IProductSetupFindings
{
    // An outline's catalog, first, and the product itself, last.
    private const int NonCategoryItemCount = 2;

    public virtual McpFinding ForProduct(CatalogProduct product, string part, string id, string severity)
    {
        var finding = AbstractTypeFactory<McpFinding>.TryCreateInstance();
        finding.Id = id;
        finding.Category = part;
        finding.Severity = severity;
        finding.Screen = GetScreen(product);
        finding.ObjectType = nameof(CatalogProduct);
        finding.ObjectId = product.Id;
        finding.ObjectName = product.Name;

        return finding;
    }

    protected virtual string GetScreen(CatalogProduct product)
    {
        var names = new List<string> { "Catalog", product.Catalog?.Name ?? product.CatalogId };
        names.AddRange(GetCategoryNames(product));
        names.Add(product.Name ?? product.Code);

        return string.Join(" > ", names.Where(x => !string.IsNullOrEmpty(x)));
    }

    protected virtual IEnumerable<string> GetCategoryNames(CatalogProduct product)
    {
        var outline = product.Outlines?.FirstOrDefault(x => x.Items?.FirstOrDefault()?.Id.EqualsIgnoreCase(product.CatalogId) == true);

        if (outline == null)
        {
            return [];
        }

        return outline.Items.Skip(1).Take(outline.Items.Count - NonCategoryItemCount).Select(x => x.Name);
    }
}
