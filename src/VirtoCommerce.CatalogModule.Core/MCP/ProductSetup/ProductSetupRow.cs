using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.MCP.Core.Models;

namespace VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;

// A product row of a call, as the tools resolved it and the parts planned it.
public class ProductSetupRow
{
    // The row's place in the call, from 1, as answers name it.
    public int Number { get; set; }

    public string Sku { get; set; }

    // The product the row works on: a copy of the saved one, or a new one in the row's category. The parts change it in
    // place as they plan; ApplyAsync saves it.
    public CatalogProduct Product { get; set; }

    public bool IsNewProduct { get; set; }

    // The category the row names, as the tools resolved it in the product's own catalog: a new product's category, or the
    // one an existing product moves to; null when the row names none.
    public Category Category { get; set; }

    // That category's path as the store's customers browse it, for answers.
    public string CategoryPath { get; set; }

    // An existing product's category path before the row, as the tools show it to the user (get_product's path, in a
    // catalog whose categories the user may read), for answers; null for a new product, or when the user may read no path.
    public string CurrentCategoryPath { get; set; }

    // The row's sections by part name, each of its part's SectionType; Catalog's fields are the "product" section.
    public IDictionary<string, object> Sections { get; set; } = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

    // Why the row cannot be planned, found before the parts plan it, such as a category that does not exist.
    public IList<string> Errors { get; set; } = [];

    // Each part's plan of the row, by part name.
    public IDictionary<string, McpSetupPartPlan> Plans { get; set; } = new Dictionary<string, McpSetupPartPlan>(StringComparer.OrdinalIgnoreCase);

    // What applying the row found worth a warning, other than the images it did not find (MissingImages).
    public IList<string> Warnings { get; set; } = [];

    // The images the row names, by name, whose files were not uploaded for its SKU: applying the row left them out.
    public IList<string> MissingImages { get; set; } = [];

    // The names of the parts whose changes of the row were not saved, in the parts' order: a part after Catalog's that
    // failed, and the parts after it, which were not applied. What the parts before them saved of the row stays saved.
    public IList<string> PartsNotSaved { get; set; } = [];

    public bool IsRefused => Errors.Count > 0 || Plans.Values.Any(x => x.Errors.Count > 0);

    public bool HasChanges => IsNewProduct || Plans.Values.Any(x => x.Changes.Count > 0);

    public object GetSection(string partName)
    {
        return Sections.TryGetValue(partName, out var section) ? section : null;
    }

    // The errors of the row and of its plans, in the parts' order.
    public IList<string> GetErrors()
    {
        return Errors.Concat(Plans.Values.SelectMany(x => x.Errors)).ToList();
    }
}
