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
using VirtoCommerce.Platform.Core.Security;
using CatalogPermissions = VirtoCommerce.CatalogModule.Core.ModuleConstants.Security.Permissions;
using StorePermissions = VirtoCommerce.StoreModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CatalogModule.MCP.Tools;

// Products added and updated by SKU, from rows of one format, for a store: always as a background job after approval, as
// a call may hold thousands of rows. The dry run plans every row; the approved run plans them again as the approver, and
// as the requester when another user approved the change, and queues the job, which saves them in batches and records
// what it did.
[McpServerToolType]
[McpScope(McpScopes.Admin)]
public class ProductSaveTools(
    CatalogAccess access,
    ProductSavePlanner planner,
    IMcpJobDispatcher jobDispatcher,
    CatalogReach reach,
    ProductIndexingTexts indexingTexts,
    ProductChangeExamples examples,
    JobUserPrincipals principals)
{
    // The most rows a call takes: the dry run plans all of them before the call answers.
    public const int MaxRows = 5000;

    // The examples whose field changes a preview shows in detail.
    public const int MaxRowsShown = 3;

    // The changed fields an example's "updated: ..." names, before it counts the others, so that the table stays as narrow
    // when rows set hundreds of fields.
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
        var user = context.User;
        var view = await access.GetStoreViewAsync(user, store_id);
        CheckArguments(expected_count, products, products_file);

        var rows = await planner.PlanAsync(user, view, products, isApprovedRun: !dryRun);
        // A change another user approved saves only what its requester may save too.
        var requesterId = context.GetPendingChangeRequesterId();
        var requester = await principals.CreateRequesterAsync(requesterId, user.GetUserId());
        if (requester != null)
        {
            rows = await planner.RefuseForRequesterAsync(requester, await access.GetStoreViewAsync(requester, view.Store.Id, view.StoreCatalogs), products, rows);
        }

        if (!rows.Any(x => !x.IsRefused && x.HasChanges))
        {
            throw new McpException(GetNothingToChangeMessage(rows));
        }

        // The dry run answers with the preview, which the submitted change keeps; the approved run with the job handle alone.
        if (dryRun)
        {
            return await CreatePreviewAsync(user, view, rows);
        }

        var payload = AbstractTypeFactory<ProductSaveJobPayload>.TryCreateInstance();
        payload.PendingChangeId = context.GetExecutedPendingChangeId();
        payload.StoreId = view.Store.Id;
        payload.UserId = user.GetUserId();
        payload.RequesterId = requesterId;
        // The approved change keeps the rows; a call without a change carries them in the job itself.
        payload.Products = payload.PendingChangeId == null ? products : null;

        var request = AbstractTypeFactory<McpJobRequest>.TryCreateInstance();
        request.Title = string.Create(CultureInfo.InvariantCulture, $"Save {products.Count:N0} products in store '{view.Store.Name}'");
        request.TotalCount = products.Count;

        return await jobDispatcher.EnqueueAsync<ProductSaveJob>(context, payload, request);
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

        if (expectedCount == null)
        {
            throw new McpException("expected_count is required: the number of rows the call holds, so rows lost on the way are found.");
        }

        if (expectedCount != products.Count)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"expected {expectedCount:N0} rows, received {products.Count:N0}: rows were lost on the way. Send the call again."));
        }

        if (products.Count > MaxRows)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"{products.Count:N0} rows were sent; a call takes at most {MaxRows:N0}. Send them in several calls."));
        }
    }

    protected virtual string GetNothingToChangeMessage(IList<ProductSetupRow> rows)
    {
        var refused = rows.Where(x => x.IsRefused).ToList();
        if (refused.Count == 0)
        {
            return "Nothing to change: the products already have what the rows give.";
        }

        var shown = McpShortening.ShortenList(refused);
        var named = string.Join(" ", shown.Select(ProductRowTexts.GetRefusalText));
        var more = refused.Count > shown.Count ? $" And {refused.Count - shown.Count} more refused rows." : string.Empty;

        return $"Nothing to change: {CountRows(refused.Count)} refused, the others change nothing. {named}{more}";
    }

    // The dry run's preview: what approval would save, as the requester may read it. The Agent approvals screen draws its
    // warnings and its table: the summary with the products by category comes first, the table shows examples of the
    // changed products, and the refused rows follow with their reasons.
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

        var shown = examples.AddExamples(preview, changed, x => (x.IsNewProduct ? null : GetNameBefore(x), GetAfter(x)));
        preview.Rows = shown.Take(MaxRowsShown).Select(CreateChanges).ToList();

        AddRefusedWarnings(preview, refused);
        AddPartWarnings(preview, saved);
        preview.SoldBy = await GetSoldByAsync(user, view, saved);
        preview.Storefront = await indexingTexts.GetIndexingSentenceAsync();
        preview.NextStep = "After approval a background job saves the rows in batches; get_job_status follows it. Its result counts and lists the refused " +
            "and failed rows and the images not found; get_job_status shows a long list shortened, its first 20 with the count.";

        return preview;
    }

    // The stores that sell the rows' products: the ones the user may read by name, the others counted.
    protected virtual Task<string> GetSoldByAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows)
    {
        var catalogIds = rows.Select(x => x.Product.CatalogId).Where(x => !string.IsNullOrEmpty(x)).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();

        return reach.DescribeProductStoresAsync(user, catalogIds, view);
    }

    // "3 rows refused: approval saves the others.", then each refused row with its reasons.
    protected virtual void AddRefusedWarnings(ProductSavePreview preview, IList<ProductSetupRow> refused)
    {
        if (refused.Count == 0)
        {
            return;
        }

        var shown = McpShortening.ShortenList(refused);
        var named = shown.Count < refused.Count
            ? $" The first {shown.Count} are named; the job's result counts and lists them all, and get_job_status shows a long list shortened, " +
                "its first 20 with the count."
            : string.Empty;
        preview.Warnings.Add($"{CountRows(refused.Count)} refused: approval saves the others.{named}");
        preview.Warnings.AddRange(shown.Select(ProductRowTexts.GetRefusalText));
    }

    // What the parts found worth a warning, once each: up to 30, else the first 20 and how many others.
    protected virtual void AddPartWarnings(ProductSavePreview preview, IList<ProductSetupRow> saved)
    {
        var warnings = saved.SelectMany(x => x.Plans.Values.SelectMany(p => p.Warnings)).Distinct().ToList();
        var shown = McpShortening.ShortenList(warnings);
        preview.Warnings.AddRange(shown);

        if (shown.Count < warnings.Count)
        {
            preview.Warnings.Add(string.Create(CultureInfo.InvariantCulture, $"And {warnings.Count - shown.Count:N0} more warnings."));
        }
    }

    // The name of an updated product before the change: its row may rename it.
    protected static string GetNameBefore(ProductSetupRow row)
    {
        var rename = row.Plans.TryGetValue(CatalogProductSetupPart.PartName, out var plan) ? plan.Changes.FirstOrDefault(x => x.Field == "name") : null;

        return rename != null ? rename.From as string : row.Product.Name;
    }

    // "created: Basecamp Jacket 004", or "updated: name, gtin, price.USD.list and 29 more": what the row does to the product,
    // its first changed fields named (MaxFieldsNamed, by McpShortening's list rule).
    protected static string GetAfter(ProductSetupRow row)
    {
        if (row.IsNewProduct)
        {
            return $"created: {McpShortening.ShortenText(row.Product.Name)}";
        }

        var fields = row.Plans.Values.SelectMany(x => x.Changes).Select(x => x.Field).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();
        var shown = McpShortening.ShortenList(fields, MaxFieldsNamed);

        return $"updated: {string.Join(", ", shown)}" + (shown.Count < fields.Count ? $" and {fields.Count - shown.Count} more" : string.Empty);
    }

    // The field changes of an example, by McpShortening's list rule, with long texts cut: a change records them whole.
    protected static ProductRowChanges CreateChanges(ProductSetupRow row)
    {
        var all = row.Plans.Values.SelectMany(x => x.Changes).ToList();
        var shown = McpShortening.ShortenList(all);
        var changes = AbstractTypeFactory<ProductRowChanges>.TryCreateInstance();
        changes.Row = row.Number;
        changes.Sku = row.Sku;
        changes.Action = row.IsNewProduct ? "create" : "update";
        changes.Changes = shown.Select(ShortenChange).ToList();
        changes.MoreChanges = shown.Count < all.Count ? all.Count - shown.Count : null;

        return changes;
    }

    protected static McpFieldChange ShortenChange(McpFieldChange change)
    {
        var shortened = AbstractTypeFactory<McpFieldChange>.TryCreateInstance();
        shortened.Field = change.Field;
        shortened.From = change.From is string from ? McpShortening.ShortenText(from) : change.From;
        shortened.To = change.To is string to ? McpShortening.ShortenText(to) : change.To;

        return shortened;
    }

    // "Creates 300 products. By category: Clothing > Jackets 84, Camping > Tents 24. Unchanged: 2 rows."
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
