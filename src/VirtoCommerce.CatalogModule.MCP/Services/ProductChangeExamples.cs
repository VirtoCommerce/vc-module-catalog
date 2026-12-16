using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The same preview picture in every bulk product tool, from the rows the requester's plan found in the catalogs they
// may read, so nothing else is named.
public class ProductChangeExamples(IItemService itemService, ProductCategoryPaths categoryPaths)
{
    public const string NoCategory = "no category";

    public const string ParentResponseGroup = $"{nameof(ItemResponseGroup.ItemInfo)},{nameof(ItemResponseGroup.Outlines)}";

    // A new or moved product counts in the row's category, a new variation in its parent's; getVariationCount gives the
    // variations a row's product takes with it, as in a deletion.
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
        var shown = ordered.ShortenList();
        var text = string.Join(", ", shown.Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key} {x.Value:N0}")));

        if (shown.Count < ordered.Count)
        {
            var others = ordered.Skip(shown.Count).ToList();
            text += string.Create(CultureInfo.InvariantCulture, $", and {others.Count:N0} more categories with {others.Sum(x => x.Value):N0} products");
        }

        return text;
    }

    // Two products of one SKU are told apart by their ids; a new product has none yet, so its row's place decides.
    public virtual IList<ProductSetupRow> Pick(IList<ProductSetupRow> rows)
    {
        return rows.PickExamples(x => x.Product.Code, x => x.IsNewProduct ? null : x.Product.Id);
    }

    // A SKU two examples share gets the product's id too: the approvals screen keys its rows by the field. getDetails
    // gives the field changes listed under an example's line, by the example's place among the examples; each is
    // named by the line's field and its own, such as "X-100 price.USD.list".
    public virtual IList<ProductSetupRow> AddExamples(McpChangePreview preview, IList<ProductSetupRow> rows, Func<ProductSetupRow, (string Now, string After)> describe,
        Func<ProductSetupRow, int, IList<McpFieldChange>> getDetails = null)
    {
        var examples = Pick(rows);
        var repeated = examples.GroupBy(x => x.Product.Code, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1).Select(x => x.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < examples.Count; i++)
        {
            var row = examples[i];
            var (now, after) = describe(row);

            // Not by AddChange, which leaves out a change whose values are equal: a product may be named as what
            // happens to it, such as one named "hidden" that is hidden.
            var change = AbstractTypeFactory<McpFieldChange>.TryCreateInstance();
            change.Field = repeated.Contains(row.Product.Code) ? $"{row.Product.Code} ({row.Product.Id})" : row.Product.Code;
            change.From = now.ShortenText();
            change.To = after;
            preview.Changes.Add(change);

            foreach (var detail in getDetails?.Invoke(row, i) ?? [])
            {
                var line = AbstractTypeFactory<McpFieldChange>.TryCreateInstance();
                line.Field = $"{change.Field} {detail.Field}";
                line.From = detail.From;
                line.To = detail.To;
                preview.Changes.Add(line);
            }
        }

        if (examples.Count < rows.Count)
        {
            preview.Warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"The table shows {examples.Count:N0} examples of the {rows.Count:N0} products; every one is in the arguments, which an " +
                $"approver sees whole in Agent approvals."));
        }

        return examples;
    }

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
            if (rowsById.TryGetValue(row.Product.MainProductId, out var parentRow) && parentRow != row)
            {
                return GetPath(view, parentRow, rowsById, parents);
            }

            return parents.TryGetValue(row.Product.MainProductId, out var parent) ? categoryPaths.GetPath(parent, view.StoreCatalog?.Id, view.CategoryReadableCatalogIds) : null;
        }

        return categoryPaths.GetPath(row.Product, view.StoreCatalog?.Id, view.CategoryReadableCatalogIds);
    }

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
}
