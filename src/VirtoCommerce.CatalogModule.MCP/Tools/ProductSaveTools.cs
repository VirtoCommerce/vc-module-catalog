using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Jobs;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Attributes;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;
using StorePermissions = VirtoCommerce.StoreModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Tools;

// Always a background job after approval, as a call may hold thousands of rows.
[McpServerToolType]
[McpScope(McpScopes.Admin)]
[McpRequiresBackgroundJobs]
public class ProductSaveTools(
    CatalogAccess access,
    ProductSavePlanner planner,
    IMcpJobDispatcher jobDispatcher,
    CatalogReach reach,
    ProductIndexingTexts indexingTexts,
    ProductChangeExamples examples,
    IMcpUserPrincipalFactory principals)
    : ProductBulkTools(access, jobDispatcher, principals)
{
    // The most rows a call takes: the dry run plans all of them before the call answers.
    public const int MaxRows = 5000;

    public const int MaxRowsShown = 3;

    // Keeps the table narrow when rows set hundreds of fields.
    public const int MaxFieldsNamed = 3;

    [McpServerTool(Name = "save_products", ReadOnly = false, Destructive = false, Idempotent = true)]
    [McpPermission(CatalogPermissions.Update, StorePermissions.Read)]
    [McpRequiresApproval]
    [Description("Add and update products of a store by SKU, from rows of one format: a new SKU creates a product (it needs name and " +
        "category), an existing one changes only the fields its row names, so the same rows sent again change nothing. A row is " +
        "{ sku, name?, category?, parent_sku?, description?, descriptions?, properties?, active?, buyable?, track_inventory?, gtin?, " +
        "vendor?, manufacturer_part_number?, images? }; another installed part's section sits under its name: price is { list, sale?, " +
        "tiers?: [ { quantity, list, sale? } ] } in the store's default currency (currency and price_list_id may be added; several " +
        "currencies are a list of such objects), and stock is [ { quantity, fulfillment_center_id? } ], the store's main center when " +
        "an entry names none. category is a path as get_catalog_structure shows it, or an id; parent_sku makes the row a variation of that product; " +
        "properties go by name; images name the files uploaded for the SKU with upload_product_image, in order; an empty text clears a " +
        "text field. expected_count is the number of rows the call holds: a call whose rows differ is refused. At most 5,000 rows a " +
        "call. With the client's hook installed (Catalog's README), give a JSON file of rows as products_file; otherwise send the rows " +
        "as products. Call it with dryRun first. The change is submitted for approval: tell the user an approver must approve it; " +
        "after approval a background job saves the rows, and get_job_status follows it.")]
    public async Task<object> SaveProducts(
        RequestContext<CallToolRequestParams> context,
        [Description("Store id, as get_catalog_overview lists it: the products are saved in the catalogs it sells from.")] string store_id,
        [Description("The number of rows the call holds, so rows lost on the way are found.")] int? expected_count = null,
        [Description("The product rows. Left out when products_file is given.")] List<JsonElement> products = null,
        [Description("The path of a JSON file of product rows on the user's computer, for the client's hook, which sends the rows " +
            "as products and their count as expected_count. Without the hook, send products instead.")] string products_file = null,
        bool dryRun = false)
    {
        var (user, view) = await GetViewAsync(context, store_id);
        CheckArguments(expected_count, products, products_file);

        var rows = await planner.PlanAsync(user, view, products, isApprovedRun: !dryRun);
        // A change another user approved saves only what its requester may save too.
        var (requesterId, requester, requesterView) = await GetRequesterAsync(context, view);
        if (requester != null)
        {
            rows = await planner.RefuseForRequesterAsync(requester, requesterView, products, rows);
        }

        EnsureChanges(rows);

        if (dryRun)
        {
            return await CreatePreviewAsync(user, view, rows);
        }

        var payload = CreatePayload<ProductSaveJobPayload>(context, view, requesterId);
        payload.Products = payload.PendingChangeId == null ? products : null;

        return await EnqueueAsync<ProductSaveJob>(context, payload, $"Save {ProductRowTexts.CountProducts(products.Count)} in store '{view.Store.Name}'",
            products.Count);
    }

    protected virtual void CheckArguments(int? expectedCount, List<JsonElement> products, string productsFile)
    {
        if (productsFile != null)
        {
            throw new McpException("products_file reached the server, so the client's hook that sends the file is not installed: install it " +
                "(Catalog's README), or send the rows as products.");
        }

        if (products.IsNullOrEmpty())
        {
            throw new McpException("products is empty: send the rows, each { \"sku\": ..., ... }, and their number as expected_count.");
        }

        CheckCount(expectedCount, products.Count, MaxRows, "row", "rows", "holds", "sent");
    }

    protected override string GetNothingToChangeMessage(IList<ProductSetupRow> rows)
    {
        var refused = rows.Where(x => x.IsRefused).ToList();
        if (refused.Count == 0)
        {
            return "Nothing to change: the products already have what the rows give.";
        }

        var shown = refused.ShortenList();
        var named = string.Join(" ", shown.Select(ProductRowTexts.GetRefusalText));
        var more = refused.Count > shown.Count ? $" And {refused.Count - shown.Count} more refused rows." : string.Empty;

        return $"Nothing to change: {CountRows(refused.Count)} refused, the others change nothing. {named}{more}";
    }

    // The approvals screen draws the warnings in order: the summary with the products by category comes first.
    protected virtual async Task<ProductSavePreview> CreatePreviewAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows)
    {
        var preview = AbstractTypeFactory<ProductSavePreview>.TryCreateInstance();
        preview.Action = "save";
        preview.ObjectType = "Store";
        preview.ObjectId = view.Store.Id;
        preview.ObjectName = view.Store.Name;
        preview.DryRun = true;

        var refused = rows.Where(x => x.IsRefused).ToList();
        var saved = rows.Where(x => !x.IsRefused).ToList();
        var changed = saved.Where(x => x.HasChanges).ToList();
        preview.RowCount = rows.Count;
        preview.CreateCount = saved.Count(x => x.IsNewProduct);
        preview.UpdateCount = saved.Count(x => !x.IsNewProduct && x.HasChanges);
        preview.UnchangedCount = saved.Count(x => !x.HasChanges);
        preview.RefusedCount = refused.Count;
        preview.ImageCount = saved.Sum(x => (x.GetSection(CatalogProductSetupPart.PartName) as CatalogProductSection)?.Images?.Count ?? 0);
        preview.Summary = GetSummary(preview, await examples.CountByCategoryAsync(view, changed, _ => 0));
        preview.Warnings.Add(preview.Summary);

        // The first examples list their field changes too, so the approver sees the values the agent sees.
        examples.AddExamples(preview, changed, x => (x.IsNewProduct ? null : GetNameBefore(x), GetAfter(x)),
            (row, index) => index < MaxRowsShown ? GetRowChanges(preview, row) : null);

        AddRefusedWarnings(preview, refused);
        AddPartWarnings(preview, saved);
        preview.SoldBy = await GetSoldByAsync(user, view, saved);
        preview.Storefront = await indexingTexts.GetIndexingSentenceAsync();
        preview.NextStep = "After approval a background job saves the rows in batches; get_job_status follows it. Its result counts and lists the refused " +
            "and failed rows and the images not found; get_job_status shows a long list shortened, its first 20 with the count.";

        return preview;
    }

    protected virtual Task<string> GetSoldByAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows)
    {
        var catalogIds = rows.Select(x => x.Product.CatalogId).Where(x => !string.IsNullOrEmpty(x)).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();

        return reach.DescribeProductStoresAsync(user, catalogIds, view);
    }

    protected virtual void AddRefusedWarnings(ProductSavePreview preview, IList<ProductSetupRow> refused)
    {
        if (refused.Count == 0)
        {
            return;
        }

        var shown = refused.ShortenList();
        var named = shown.Count < refused.Count
            ? $" The first {shown.Count} are named; the job's result counts and lists them all, and get_job_status shows a long list shortened, " +
                "its first 20 with the count."
            : string.Empty;
        preview.Warnings.Add($"{CountRows(refused.Count)} refused: approval saves the others.{named}");
        preview.Warnings.AddRange(shown.Select(ProductRowTexts.GetRefusalText));
    }

    protected virtual void AddPartWarnings(ProductSavePreview preview, IList<ProductSetupRow> saved)
    {
        var warnings = saved.SelectMany(x => x.Plans.Values.SelectMany(p => p.Warnings)).Distinct().ToList();
        var shown = warnings.ShortenList();
        preview.Warnings.AddRange(shown);

        if (shown.Count < warnings.Count)
        {
            preview.Warnings.Add(string.Create(CultureInfo.InvariantCulture, $"And {warnings.Count - shown.Count:N0} more warnings."));
        }
    }

    // The row may have renamed the product's copy already.
    protected static string GetNameBefore(ProductSetupRow row)
    {
        var rename = row.Plans.TryGetValue(CatalogProductSetupPart.PartName, out var plan) ? plan.Changes.FirstOrDefault(x => x.Field == "name") : null;

        return rename != null ? rename.From as string : row.Product.Name;
    }

    protected static string GetAfter(ProductSetupRow row)
    {
        if (row.IsNewProduct)
        {
            return $"created: {row.Product.Name.ShortenText()}";
        }

        var fields = row.Plans.Values.SelectMany(x => x.Changes).Select(x => x.Field).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();

        return $"updated: {fields.JoinShortened(MaxFieldsNamed)}";
    }

    // Up to 30 changes of a row, else its first 20 and a note that counts them all. Long texts cut here: a change
    // records them whole.
    protected virtual IList<McpFieldChange> GetRowChanges(ProductSavePreview preview, ProductSetupRow row)
    {
        var all = row.Plans.Values.SelectMany(x => x.Changes).ToList();
        var shown = all.ShortenList();

        if (shown.Count < all.Count)
        {
            preview.Warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"The table shows {shown.Count:N0} of the {all.Count:N0} changes of {row.Sku}; every one is in the arguments, which an " +
                $"approver sees whole in Agent approvals."));
        }

        return shown.Select(ShortenChange).ToList();
    }

    protected static McpFieldChange ShortenChange(McpFieldChange change)
    {
        var shortened = AbstractTypeFactory<McpFieldChange>.TryCreateInstance();
        shortened.Field = change.Field;
        shortened.From = change.From is string from ? from.ShortenText() : change.From;
        shortened.To = change.To is string to ? to.ShortenText() : change.To;

        return shortened;
    }

    protected static string GetSummary(ProductSavePreview preview, string categories)
    {
        var parts = new List<string>();
        if (preview.CreateCount > 0)
        {
            parts.Add($"creates {ProductRowTexts.CountProducts(preview.CreateCount)}");
        }

        if (preview.UpdateCount > 0)
        {
            parts.Add($"updates {ProductRowTexts.CountProducts(preview.UpdateCount)}");
        }

        var summary = string.Join(" and ", parts);
        summary = $"{char.ToUpperInvariant(summary[0])}{summary[1..]}. By category: {categories}.";

        if (preview.UnchangedCount > 0)
        {
            summary += $" Unchanged: {CountRows(preview.UnchangedCount)}.";
        }

        if (preview.RefusedCount > 0)
        {
            summary += $" Refused: {CountRows(preview.RefusedCount)}.";
        }

        return summary;
    }

    protected static string CountRows(int count)
    {
        return count == 1 ? "1 row" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} rows");
    }
}
