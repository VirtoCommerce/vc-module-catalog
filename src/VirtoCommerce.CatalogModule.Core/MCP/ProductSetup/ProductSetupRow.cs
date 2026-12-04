using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

public class ProductSetupRow
{
    // From 1, as answers name it.
    public int Number { get; set; }

    public string Sku { get; set; }

    // A copy of the saved product, or a new one; the parts change it in place as they plan.
    public CatalogProduct Product { get; set; }

    public bool IsNewProduct { get; set; }

    // In the product's own catalog: a new product's category, or the one an existing product moves to; null for none.
    public Category Category { get; set; }

    // As the store's customers browse it.
    public string CategoryPath { get; set; }

    // Before the row, in a catalog whose categories the user may read; null for a new product or when none is readable.
    public string CurrentCategoryPath { get; set; }

    // By part name; Catalog's fields are the "product" section.
    public IDictionary<string, object> Sections { get; set; } = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

    // Found before the parts plan the row, such as a category that does not exist.
    public IList<string> Errors { get; set; } = [];

    public IDictionary<string, McpSetupPartPlan> Plans { get; set; } = new Dictionary<string, McpSetupPartPlan>(StringComparer.OrdinalIgnoreCase);

    public IList<string> Warnings { get; set; } = [];

    public IList<string> MissingImages { get; set; } = [];

    // A part after Catalog's that failed, and the parts after it; what the parts before them saved stays saved.
    public IList<string> PartsNotSaved { get; set; } = [];

    public bool IsRefused => Errors.Count > 0 || Plans.Values.Any(x => x.Errors.Count > 0);

    public bool HasChanges => IsNewProduct || Plans.Values.Any(x => x.Changes.Count > 0);

    public object GetSection(string partName)
    {
        return Sections.TryGetValue(partName, out var section) ? section : null;
    }

    public IList<string> GetErrors()
    {
        return Errors.Concat(Plans.Values.SelectMany(x => x.Errors)).ToList();
    }
}
