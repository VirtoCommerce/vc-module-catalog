using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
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

// Products of a store deleted, taken off sale or put on sale, each named by its SKU: always as a background job after
// approval, as a call may name thousands. The dry run resolves and plans every product; the approved run plans them again
// as the approver, and as the requester when another user approved the change, and queues the job, which works through
// them in batches and records what it did.
[McpServerToolType]
[McpScope(McpScopes.Admin)]
public class ProductActionTools(
    CatalogAccess access,
    ProductActionPlanner planner,
    IMcpJobDispatcher jobDispatcher,
    CatalogReach reach,
    ProductIndexingTexts indexingTexts,
    ProductChangeExamples examples,
    JobUserPrincipals principals)
{
    public const string DeleteToolName = "delete_products";
    public const string TakeOffSaleToolName = "take_products_off_sale";
    public const string PutOnSaleToolName = "put_products_on_sale";

    // The most products a call names: the dry run plans all of them before the call answers.
    public const int MaxProducts = 5000;

    [McpServerTool(Name = DeleteToolName, ReadOnly = false, Destructive = true, Idempotent = true)]
    [McpPermission(CatalogPermissions.Delete, StorePermissions.Read)]
    [McpRequiresApproval]
    [Description("Delete products of a store, each named by its SKU. A product goes with its variations, its prices and its stock, and " +
        "it cannot be undone. skus may also name a variation, or a product by its id when two catalogs of the store hold its SKU. " +
        "expected_count is the number of products the call names: a call whose list differs is refused. At most 5,000 a call. Call " +
        "it with dryRun first: the preview counts the products and their variations. The change is submitted for approval: tell the " +
        "user an approver must approve it; after approval a background job deletes the products, and get_job_status follows it.")]
    public Task<object> DeleteProducts(
        RequestContext<CallToolRequestParams> context,
        [Description("Store id, as get_catalog_overview lists it: the products are found in the catalogs it sells from.")] string store_id,
        [Description("The products: each one's SKU, or its id when two catalogs of the store hold the SKU.")] string[] skus = null,
        [Description("The number of products the call names, so products lost on the way are found.")] int? expected_count = null,
        bool dryRun = false)
    {
        return RunAsync(context, ProductActions.Delete, mode: null, store_id, skus, expected_count, dryRun);
    }

    [McpServerTool(Name = TakeOffSaleToolName, ReadOnly = false, Destructive = true, Idempotent = true)]
    [McpPermission(CatalogPermissions.Update, StorePermissions.Read)]
    [McpRequiresApproval]
    [Description("Take products of a store off sale, each named by its SKU; nothing is deleted. mode hidden makes a product inactive: " +
        "the storefront does not list it and the cart refuses it. mode not_buyable leaves it listed, but customers cannot buy it. " +
        "A product's variations keep their own state, so customers can still buy them: name their SKUs too. skus may name a " +
        "product by its id when two catalogs of the store hold its SKU. expected_count is the number of products the call names: a " +
        "call whose list differs is refused. At most 5,000 a call. Call it with dryRun first. The change is submitted for approval: " +
        "tell the user an approver must approve it; after approval a background job changes the products, and get_job_status follows it.")]
    public Task<object> TakeProductsOffSale(
        RequestContext<CallToolRequestParams> context,
        [Description("Store id, as get_catalog_overview lists it: the products are found in the catalogs it sells from.")] string store_id,
        [Description("hidden (inactive: not listed, not buyable) or not_buyable (listed, not buyable).")] string mode = null,
        [Description("The products: each one's SKU, or its id when two catalogs of the store hold the SKU.")] string[] skus = null,
        [Description("The number of products the call names, so products lost on the way are found.")] int? expected_count = null,
        bool dryRun = false)
    {
        return RunAsync(context, ProductActions.TakeOffSale, mode, store_id, skus, expected_count, dryRun);
    }

    [McpServerTool(Name = PutOnSaleToolName, ReadOnly = false, Destructive = false, Idempotent = true)]
    [McpPermission(CatalogPermissions.Update, StorePermissions.Read)]
    [McpRequiresApproval]
    [Description("Put products of a store on sale, each named by its SKU: a product becomes active and buyable, and it is checked as the " +
        "storefront sells it. A product that something else keeps from being bought, such as a missing price or an inactive " +
        "category, is refused and named with the reasons; find_products_not_for_sale finds them. A product's variations keep their " +
        "own state: name their SKUs too. skus may name a product by its id when two catalogs of the store hold its SKU. " +
        "expected_count is the number of products the call names: a call whose list differs is refused. At most 5,000 a call. Call " +
        "it with dryRun first. The change is submitted for approval: tell the user an approver must approve it; after approval a " +
        "background job changes the products, and get_job_status follows it.")]
    public Task<object> PutProductsOnSale(
        RequestContext<CallToolRequestParams> context,
        [Description("Store id, as get_catalog_overview lists it: the products are found in the catalogs it sells from.")] string store_id,
        [Description("The products: each one's SKU, or its id when two catalogs of the store hold the SKU.")] string[] skus = null,
        [Description("The number of products the call names, so products lost on the way are found.")] int? expected_count = null,
        bool dryRun = false)
    {
        return RunAsync(context, ProductActions.PutOnSale, mode: null, store_id, skus, expected_count, dryRun);
    }

    protected virtual async Task<object> RunAsync(RequestContext<CallToolRequestParams> context, string action, string mode, string storeId,
        string[] skus, int? expectedCount, bool dryRun)
    {
        var user = context.User;
        var view = await access.GetStoreViewAsync(user, storeId);
        mode = CheckArguments(action, mode, skus, expectedCount);

        var rows = await planner.ResolveAsync(user, view, action, skus, isApprovedRun: !dryRun);
        // A change another user approved does only what its requester may do too.
        var requesterId = context.GetPendingChangeRequesterId();
        var requester = await principals.CreateRequesterAsync(requesterId, user.GetUserId());
        if (requester != null)
        {
            rows = await planner.RefuseForRequesterAsync(requester, await access.GetStoreViewAsync(requester, view.Store.Id, view.StoreCatalogs), action, skus, rows);
        }

        var plan = await planner.PlanAsync(user, view, action, mode, rows, isApprovedRun: !dryRun);

        if (!rows.Any(x => !x.IsRefused && x.HasChanges))
        {
            throw new McpException(GetNothingToChangeMessage(rows));
        }

        // The dry run answers with the preview, which the submitted change keeps; the approved run with the job handle alone.
        if (dryRun)
        {
            return await CreatePreviewAsync(user, view, action, mode, plan);
        }

        var payload = AbstractTypeFactory<ProductActionJobPayload>.TryCreateInstance();
        payload.PendingChangeId = context.GetExecutedPendingChangeId();
        payload.StoreId = view.Store.Id;
        payload.UserId = user.GetUserId();
        payload.RequesterId = requesterId;
        payload.Action = action;
        payload.Mode = mode;
        // The approved change keeps the names; a call without a change carries them in the job itself.
        payload.Skus = payload.PendingChangeId == null ? skus : null;

        var request = AbstractTypeFactory<McpJobRequest>.TryCreateInstance();
        request.Title = GetTitle(action, mode, skus.Length, view.Store.Name);
        request.TotalCount = skus.Length;

        return await jobDispatcher.EnqueueAsync<ProductActionJob>(context, payload, request);
    }

    // The arguments, checked after the store and before any product is read; the mode in lower case.
    protected virtual string CheckArguments(string action, string mode, string[] skus, int? expectedCount)
    {
        if (action == ProductActions.TakeOffSale)
        {
            mode = mode?.Trim().ToLowerInvariant();

            if (mode is not (ProductActions.Hidden or ProductActions.NotBuyable))
            {
                throw new McpException((string.IsNullOrEmpty(mode) ? "mode is required" : $"mode '{mode}' is not known") +
                    ": hidden (inactive: the storefront does not list the products) or not_buyable (listed, but not buyable).");
            }
        }

        if (skus.IsNullOrEmpty())
        {
            throw new McpException("skus is empty: name the products, each by its SKU, and their number as expected_count.");
        }

        if (expectedCount == null)
        {
            throw new McpException("expected_count is required: the number of products the call names, so products lost on the way are found.");
        }

        if (expectedCount != skus.Length)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"expected {expectedCount:N0} products, received {skus.Length:N0}: products were lost on the way. Send the call again."));
        }

        if (skus.Length > MaxProducts)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"{skus.Length:N0} products were named; a call takes at most {MaxProducts:N0}. Send them in several calls."));
        }

        return mode;
    }

    protected virtual string GetNothingToChangeMessage(IList<ProductSetupRow> rows)
    {
        var refused = rows.Where(x => x.IsRefused).ToList();
        if (refused.Count == 0)
        {
            return "Nothing to change: the products are so already.";
        }

        var shown = McpShortening.ShortenList(refused);
        var named = string.Join(" ", shown.Select(ProductRowTexts.GetRefusalText));
        var more = refused.Count > shown.Count ? $" And {refused.Count - shown.Count} more refused products." : string.Empty;
        var others = refused.Count < rows.Count ? ", the others are so already" : string.Empty;

        return $"Nothing to change: {ProductRowTexts.CountProducts(refused.Count)} refused{others}. {named}{more}";
    }

    // The dry run's preview: what approval would change, as the requester may read it. The Agent approvals screen draws its
    // warnings and its table: the summary with the products by category comes first, the table shows examples of the
    // changed products, and the refused products follow with their reasons.
    protected virtual async Task<ProductActionPreview> CreatePreviewAsync(ClaimsPrincipal user, CatalogStoreView view, string action, string mode,
        ProductActionPlan plan)
    {
        var preview = AbstractTypeFactory<ProductActionPreview>.TryCreateInstance();
        preview.Action = action;
        preview.ObjectType = "Store";
        preview.ObjectId = view.Store.Id;
        preview.ObjectName = view.Store.Name;
        preview.DryRun = true;

        var refused = plan.Rows.Where(x => x.IsRefused).ToList();
        var changed = plan.Rows.Where(x => !x.IsRefused && x.HasChanges).ToList();
        var isDelete = action == ProductActions.Delete;
        preview.ProductCount = plan.Rows.Count;
        preview.RefusedCount = refused.Count;
        preview.DeleteCount = isDelete ? changed.Count : null;
        preview.VariationCount = isDelete ? changed.Sum(x => GetVariationCount(plan, x)) : null;
        preview.ChangeCount = isDelete ? null : changed.Count;
        preview.UnchangedCount = isDelete ? null : plan.Rows.Count(x => !x.IsRefused && !x.HasChanges);
        preview.Summary = GetSummary(action, mode, preview, await examples.CountByCategoryAsync(view, changed, x => isDelete ? GetVariationCount(plan, x) : 0));
        preview.Warnings.Add(preview.Summary);

        if (isDelete)
        {
            preview.Warnings.Add("Deleting cannot be undone: the products go with their variations, prices and stock.");
        }

        examples.AddExamples(preview, changed, x => (x.Product.Name, GetAfter(action, mode, plan, x)));
        AddRefusedWarnings(preview, refused, isDelete);

        if (!isDelete)
        {
            preview.AddWarning(GetVariationsWarning(action, plan, changed));
        }

        var catalogIds = changed.Select(x => x.Product.CatalogId).Where(x => !string.IsNullOrEmpty(x)).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();
        preview.SoldBy = await reach.DescribeProductStoresAsync(user, catalogIds, view);
        preview.Storefront = await indexingTexts.GetIndexingSentenceAsync();
        preview.NextStep = "After approval a background job works through the products in batches; get_job_status follows it. Its result counts and lists " +
            "the refused and failed products; get_job_status shows a long list shortened, its first 20 with the count.";

        return preview;
    }

    // The refused products, each with its reasons: the first ones named when there are many, as the job's result counts and
    // lists them all.
    protected virtual void AddRefusedWarnings(ProductActionPreview preview, IList<ProductSetupRow> refused, bool isDelete)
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
        preview.Warnings.Add($"{ProductRowTexts.CountProducts(refused.Count)} refused: approval {(isDelete ? "deletes" : "changes")} the others.{named}");
        preview.Warnings.AddRange(shown.Select(ProductRowTexts.GetRefusalText));
    }

    // The changed products whose variations the call does not name: those keep their own state.
    protected virtual string GetVariationsWarning(string action, ProductActionPlan plan, IList<ProductSetupRow> changed)
    {
        var withVariations = changed.Where(x => GetVariationCount(plan, x) > 0).ToList();
        if (withVariations.Count == 0)
        {
            return null;
        }

        var shown = McpShortening.ShortenList(withVariations);
        var named = string.Join(", ", shown.Select(x => $"{x.Sku} ({CountVariations(GetVariationCount(plan, x))})"));
        var more = withVariations.Count > shown.Count ? $" and {withVariations.Count - shown.Count} more" : string.Empty;
        var effect = action == ProductActions.TakeOffSale ? "so customers can still buy them" : "so the hidden ones stay hidden";

        return $"Products with variations the call does not name: {named}{more}. Each variation keeps its own state, {effect}: name their SKUs " +
            "too (get_product lists them).";
    }

    // "Deletes 165 products and their 135 variations. By category: Clothing > Jackets 84, Camping > Tents 24."
    protected virtual string GetSummary(string action, string mode, ProductActionPreview preview, string categories)
    {
        var count = ProductRowTexts.CountProducts(preview.DeleteCount ?? preview.ChangeCount ?? 0);
        var summary = action switch
        {
            ProductActions.Delete when preview.VariationCount > 0 => $"Deletes {count} and their {CountVariations(preview.VariationCount.Value)}.",
            ProductActions.Delete => $"Deletes {count}.",
            ProductActions.TakeOffSale when mode == ProductActions.Hidden => $"Hides {count}: the storefront does not list them.",
            ProductActions.TakeOffSale => $"Makes {count} not buyable: the storefront lists them.",
            _ => $"Puts {count} on sale.",
        };
        summary += $" By category: {categories}.";

        if (preview.UnchangedCount > 0)
        {
            summary += $" Unchanged: {ProductRowTexts.CountProducts(preview.UnchangedCount.Value)}.";
        }

        if (preview.RefusedCount > 0)
        {
            summary += $" Refused: {ProductRowTexts.CountProducts(preview.RefusedCount)}.";
        }

        return summary;
    }

    protected virtual string GetTitle(string action, string mode, int count, string storeName)
    {
        var products = ProductRowTexts.CountProducts(count);

        return action switch
        {
            ProductActions.Delete => $"Delete {products} of store '{storeName}'",
            ProductActions.TakeOffSale when mode == ProductActions.Hidden => $"Hide {products} of store '{storeName}'",
            ProductActions.TakeOffSale => $"Make {products} of store '{storeName}' not buyable",
            _ => $"Put {products} of store '{storeName}' on sale",
        };
    }

    // What happens to an example: "deleted, with 3 variations", "hidden", "not buyable" or "on sale".
    protected virtual string GetAfter(string action, string mode, ProductActionPlan plan, ProductSetupRow row)
    {
        var variationCount = GetVariationCount(plan, row);

        return action switch
        {
            ProductActions.Delete when variationCount > 0 => $"deleted, with {CountVariations(variationCount)}",
            ProductActions.Delete => "deleted",
            ProductActions.TakeOffSale when mode == ProductActions.Hidden => "hidden",
            ProductActions.TakeOffSale => "not buyable",
            _ => "on sale",
        };
    }

    protected static int GetVariationCount(ProductActionPlan plan, ProductSetupRow row)
    {
        return plan.Variations.TryGetValue(row.Product.Id, out var ids) ? ids.Count : 0;
    }

    protected static string CountVariations(int count)
    {
        return count == 1 ? "1 variation" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} variations");
    }
}
