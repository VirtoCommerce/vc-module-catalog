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
// a call may hold thousands of rows. The dry run plans every row; the approved run plans them again as the approver and
// queues the job, which saves them in batches and records what it did.
[McpServerToolType]
[McpScope(McpScopes.Admin)]
public class ProductSaveTools(
    CatalogAccess access,
    ProductSavePlanner planner,
    IMcpJobDispatcher jobDispatcher,
    CatalogReach reach,
    ProductIndexingTexts indexingTexts)
{
    // The most rows a call takes: the dry run plans all of them before the call answers.
    public const int MaxRows = 5000;

    // The refused rows and the changed rows a preview names.
    public const int MaxRefusedShown = 20;
    public const int MaxRowsShown = 10;

    [McpServerTool(Name = "save_products", ReadOnly = false, Destructive = false, Idempotent = true)]
    [McpPermission(CatalogPermissions.Update, StorePermissions.Read)]
    [McpRequiresApproval]
    [Description("Add and update products of a store by SKU, from rows of one format: a new SKU creates a product (it needs name and " +
        "category), an existing one changes only the fields its row names, so the same rows sent again change nothing. A row is " +
        "{ sku, name?, category?, parent_sku?, description?, descriptions?, properties?, active?, buyable?, track_inventory?, gtin?, " +
        "vendor?, manufacturer_part_number?, images? }, and another installed part's section sits under its name, such as price or " +
        "stock. category is a path as get_catalog_structure shows it, or an id; parent_sku makes the row a variation of that product; " +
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
        if (!rows.Any(x => !x.IsRefused && x.HasChanges))
        {
            throw new McpException(GetNothingToChangeMessage(rows));
        }

        var preview = await CreatePreviewAsync(user, view, rows, dryRun);
        if (dryRun)
        {
            return preview;
        }

        var payload = AbstractTypeFactory<ProductSaveJobPayload>.TryCreateInstance();
        payload.PendingChangeId = context.GetExecutedPendingChangeId();
        payload.StoreId = view.Store.Id;
        payload.UserId = user.GetUserId();
        // The approved change keeps the rows; a call without a change carries them in the job itself.
        payload.Products = payload.PendingChangeId == null ? products : null;

        var request = AbstractTypeFactory<McpJobRequest>.TryCreateInstance();
        request.Title = string.Create(CultureInfo.InvariantCulture, $"Save {products.Count:N0} products in store '{view.Store.Name}'");
        request.TotalCount = products.Count;
        request.Preview = preview;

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

        var named = string.Join(" ", refused.Take(MaxRefusedShown).Select(x => $"Row {x.Number}{GetSkuText(x)}: {string.Join(" ", x.GetErrors())}"));
        var more = refused.Count > MaxRefusedShown ? $" And {refused.Count - MaxRefusedShown} more refused rows." : string.Empty;

        return $"Nothing to change: {CountRows(refused.Count)} refused, the others change nothing. {named}{more}";
    }

    protected virtual async Task<ProductSavePreview> CreatePreviewAsync(ClaimsPrincipal user, CatalogStoreView view, IList<ProductSetupRow> rows, bool dryRun)
    {
        var preview = AbstractTypeFactory<ProductSavePreview>.TryCreateInstance();
        preview.Action = "save";
        preview.ObjectType = "Store";
        preview.ObjectId = view.Store.Id;
        preview.ObjectName = view.Store.Name;
        preview.DryRun = dryRun;

        var refused = rows.Where(x => x.IsRefused).ToList();
        var saved = rows.Where(x => !x.IsRefused).ToList();
        preview.RowCount = rows.Count;
        preview.CreateCount = saved.Count(x => x.IsNewProduct);
        preview.UpdateCount = saved.Count(x => !x.IsNewProduct && x.HasChanges);
        preview.UnchangedCount = saved.Count(x => !x.HasChanges);
        preview.RefusedCount = refused.Count;
        preview.ImageCount = saved.Sum(x => (x.GetSection(CatalogProductSetupPart.PartName) as CatalogProductSection)?.Images?.Count ?? 0);
        preview.Refused = refused.Take(MaxRefusedShown).Select(CreateNote).ToList();
        preview.Rows = saved.Where(x => x.HasChanges).Take(MaxRowsShown).Select(CreateChanges).ToList();
        preview.Summary = GetSummary(preview);

        if (refused.Count > 0)
        {
            preview.Warnings.Add($"{CountRows(refused.Count)} refused: approval saves the others." +
                (refused.Count > MaxRefusedShown ? $" The first {MaxRefusedShown} are named; the job's result names every one." : string.Empty));
        }

        preview.Warnings.AddRange(saved.SelectMany(x => x.Plans.Values.SelectMany(p => p.Warnings)).Distinct().Take(MaxRefusedShown));
        preview.SoldBy = await GetSoldByAsync(user, saved, dryRun);
        preview.Storefront = await indexingTexts.GetIndexingSentenceAsync();
        preview.NextStep = dryRun
            ? "After approval a background job saves the rows in batches; get_job_status follows it, and its result names every refused row and every image not found."
            : "The rows are saved by a background job; get_job_status follows it.";

        return preview;
    }

    protected virtual async Task<string> GetSoldByAsync(ClaimsPrincipal user, IList<ProductSetupRow> rows, bool dryRun)
    {
        var storesByCatalog = await reach.GetStoresByCatalogAsync();
        var catalogIds = rows.Select(x => x.Product.CatalogId).Where(x => !string.IsNullOrEmpty(x)).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();

        if (!dryRun)
        {
            // The approved run's answer is kept for the requester: stores are counted, never named.
            var count = catalogIds.SelectMany(x => storesByCatalog.TryGetValue(x, out var stores) ? stores : []).Select(x => x.Id).Distinct().Count();
            return count == 1 ? "The products are sold by 1 store." : $"The products are sold by {count} stores.";
        }

        return string.Join(" ", catalogIds.Select(x => reach.Describe(user, storesByCatalog, x)));
    }

    protected static ProductRowNote CreateNote(ProductSetupRow row)
    {
        var note = AbstractTypeFactory<ProductRowNote>.TryCreateInstance();
        note.Row = row.Number;
        note.Sku = row.Sku;
        note.Reason = string.Join(" ", row.GetErrors());

        return note;
    }

    protected static ProductRowChanges CreateChanges(ProductSetupRow row)
    {
        var changes = AbstractTypeFactory<ProductRowChanges>.TryCreateInstance();
        changes.Row = row.Number;
        changes.Sku = row.Sku;
        changes.Action = row.IsNewProduct ? "create" : "update";
        changes.Changes = row.Plans.Values.SelectMany(x => x.Changes).ToList();

        return changes;
    }

    protected static string GetSummary(ProductSavePreview preview)
    {
        var parts = new List<string>();
        if (preview.CreateCount > 0)
        {
            parts.Add($"creates {CountProducts(preview.CreateCount)}");
        }

        if (preview.UpdateCount > 0)
        {
            parts.Add($"updates {CountProducts(preview.UpdateCount)}");
        }

        var summary = string.Join(" and ", parts);
        summary = $"{char.ToUpperInvariant(summary[0])}{summary[1..]}.";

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

    protected static string CountProducts(int count)
    {
        return count == 1 ? "1 product" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} products");
    }

    protected static string GetSkuText(ProductSetupRow row)
    {
        return string.IsNullOrEmpty(row.Sku) ? string.Empty : $" ({row.Sku})";
    }
}
