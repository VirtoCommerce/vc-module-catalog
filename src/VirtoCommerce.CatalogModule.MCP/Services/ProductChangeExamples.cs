using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Outlines;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The picture of a change of many products in its preview, the same in save_products, delete_products and the two sale
// tools: the products counted by category, which describes every one of them, and examples as the rows of the preview's
// table (McpChangePreview.Changes: the SKU, the name now and what happens), which the Agent approvals screen draws. Data
// is shortened as McpShortening does: names cut, long lists of categories named in part, 20 examples of a long change.
// The rows are the ones the requester's plan found in the catalogs they may read, so nothing else is named.
public class ProductChangeExamples(IItemService itemService)
{
    // The category of a product at a catalog's root.
    public const string NoCategory = "no category";

    // What the counts read of a variation's parent that is not a row of the call.
    public const string ParentResponseGroup = $"{nameof(ItemResponseGroup.ItemInfo)},{nameof(ItemResponseGroup.Outlines)}";

    // "Clothing > Jackets 84, Footwear > Hiking Boots 84": the rows by the category path get_product shows, the largest
    // first, then by name. A row that names a category counts in it (a new product, or one moved), a new variation in its
    // parent's, and getVariationCount gives the variations a row's product takes with it (a deletion), counted with it.
    public virtual async Task<string> CountByCategoryAsync(CatalogStoreView view, IList<ProductSetupRow> rows, Func<ProductSetupRow, int> getVariationCount)
    {
        var rowsById = rows.ToDictionary(x => x.Product.Id, StringComparer.OrdinalIgnoreCase);
        var parents = await GetParentsAsync(rows, rowsById);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var path = GetPath(view, row, rowsById, parents) ?? NoCategory;
            counts[path] = counts.GetValueOrDefault(path) + 1 + getVariationCount(row);
        }

        var ordered = counts.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var shown = McpShortening.ShortenList(ordered);
        var text = string.Join(", ", shown.Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key} {x.Value:N0}")));

        if (shown.Count < ordered.Count)
        {
            var others = ordered.Skip(shown.Count).ToList();
            text += string.Create(CultureInfo.InvariantCulture, $", and {others.Count:N0} more categories with {others.Sum(x => x.Value):N0} products");
        }

        return text;
    }

    // The examples of the rows: every row up to 30, else 20 picked by SKU, the same for the same products whatever the
    // call's order (McpShortening.PickExamples), and listed in the call's order. Two products of one SKU are told apart by
    // their ids; a new product has none yet, so its row's place decides.
    public virtual IList<ProductSetupRow> Pick(IList<ProductSetupRow> rows)
    {
        return McpShortening.PickExamples(rows, x => x.Product.Code, x => x.IsNewProduct ? null : x.Product.Id);
    }

    // Adds the examples to the preview's table, each its SKU as the field (with the product's id when two examples share
    // the SKU, as the screen keys its rows by the field), its name now, cut, and what happens to it, from describe; then
    // the line that says how many products the table shows, when it shows only some.
    public virtual IList<ProductSetupRow> AddExamples(McpChangePreview preview, IList<ProductSetupRow> rows, Func<ProductSetupRow, (string Now, string After)> describe)
    {
        var examples = Pick(rows);
        var repeated = examples.GroupBy(x => x.Product.Code, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1).Select(x => x.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var row in examples)
        {
            var (now, after) = describe(row);

            // Added as it is, not by AddChange, which leaves out a change whose values are equal: a product may be named as
            // what happens to it, such as one named "hidden" that is hidden.
            var change = AbstractTypeFactory<McpFieldChange>.TryCreateInstance();
            change.Field = repeated.Contains(row.Product.Code) ? $"{row.Product.Code} ({row.Product.Id})" : row.Product.Code;
            change.From = McpShortening.ShortenText(now);
            change.To = after;
            preview.Changes.Add(change);
        }

        if (examples.Count < rows.Count)
        {
            preview.Warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"The table shows {examples.Count:N0} examples of the {rows.Count:N0} products; every one is in the arguments, which an " +
                $"approver sees whole in Agent approvals."));
        }

        return examples;
    }

    // The category path of a row's product, as get_product shows it: in the store's catalog, else in the product's own.
    protected virtual string GetPath(CatalogStoreView view, ProductSetupRow row, IDictionary<string, ProductSetupRow> rowsById,
        IDictionary<string, CatalogProduct> parents)
    {
        if (row.CategoryPath != null)
        {
            return row.CategoryPath;
        }

        // A new variation is filed with its parent: a row of the call, or a product of the store.
        if (row.IsNewProduct && !string.IsNullOrEmpty(row.Product.MainProductId))
        {
            return rowsById.TryGetValue(row.Product.MainProductId, out var parentRow) && parentRow != row
                ? GetPath(view, parentRow, rowsById, parents)
                : parents.TryGetValue(row.Product.MainProductId, out var parent) ? GetStorePath(view, parent) : null;
        }

        return GetStorePath(view, row.Product);
    }

    protected virtual string GetStorePath(CatalogStoreView view, CatalogProduct product)
    {
        return GetPath(GetOutline(product, view.StoreCatalog?.Id)) ?? GetPath(GetOutline(product, product.CatalogId));
    }

    // The parents of the new variations whose parent is not a row here, with their outlines.
    protected virtual async Task<IDictionary<string, CatalogProduct>> GetParentsAsync(IList<ProductSetupRow> rows, IDictionary<string, ProductSetupRow> rowsById)
    {
        var ids = rows
            .Where(x => x.IsNewProduct && x.CategoryPath == null && !string.IsNullOrEmpty(x.Product.MainProductId) && !rowsById.ContainsKey(x.Product.MainProductId))
            .Select(x => x.Product.MainProductId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return ids.Count == 0
            ? new Dictionary<string, CatalogProduct>(StringComparer.OrdinalIgnoreCase)
            : (await itemService.GetAsync(ids, ParentResponseGroup)).ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
    }

    protected static Outline GetOutline(CatalogProduct product, string catalogId)
    {
        return catalogId == null ? null : (product.Outlines ?? []).FirstOrDefault(x => x.Items?.FirstOrDefault()?.Id.EqualsIgnoreCase(catalogId) == true);
    }

    // "Printers > Laser": the categories between the outline's catalog and the product; null at a catalog's root.
    protected static string GetPath(Outline outline)
    {
        return outline?.Items == null || outline.Items.Count < 3
            ? null
            : string.Join(CatalogTree.PathSeparator, outline.Items.Skip(1).Take(outline.Items.Count - 2).Select(x => x.Name));
    }
}
