using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Jobs;

namespace VirtoCommerce.CatalogModule.MCP.Jobs;

// The job of an approved delete_products, take_products_off_sale or put_products_on_sale. It reads the products the
// approved change names, so they are kept once, and resolves them all as the approver, and as the requester when another
// user approved the change, so it changes only what both may change. Then it works through them in batches of 100: each
// batch is read again and planned on the data of that moment, then saved or deleted. A deletion takes the named
// variations first, so a variation named with its product is counted once, and it names every variation it deletes, so
// their prices, stock and search index documents go too. A batch that fails counts its products as failed and the next
// one goes on: the same call sent again finishes the job. The result counts the refused and failed products and lists
// them by their places in the call; get_job_status shows a long list shortened, its first 20 with the count.
public class ProductActionJob(
    IMcpPendingChangeService pendingChangeService,
    JobUserPrincipals principals,
    CatalogAccess access,
    ProductActionPlanner planner,
    IItemService itemService,
    ProductIndexingTexts indexingTexts,
    ILogger<ProductActionJob> logger)
    : IBackgroundJobHandler<ProductActionJobPayload>
{
    public const int BatchSize = 100;

    public virtual async Task Execute(ProductActionJobPayload payload, IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        var skus = await GetSkusAsync(payload);
        var user = await principals.CreateAsync(payload.UserId)
            ?? throw new InvalidOperationException("The user the change runs as no longer exists or is locked out.");
        var requester = await principals.CreateRequesterAsync(payload.RequesterId, payload.UserId);
        var view = await access.GetStoreViewAsync(user, payload.StoreId);
        var result = CreateResult(payload.Action, skus.Count);

        var rows = await planner.ResolveAsync(user, view, payload.Action, skus, isApprovedRun: true);
        if (requester != null)
        {
            // The store's catalogs are worked out once for the run: the requester's view and every batch take the user's.
            rows = await planner.RefuseForRequesterAsync(requester, await access.GetStoreViewAsync(requester, payload.StoreId, view.StoreCatalogs), payload.Action,
                skus, rows);
        }

        foreach (var row in rows.Where(x => x.IsRefused))
        {
            AddNote(result.Refused, row);
            result.RefusedCount++;
        }

        var processed = result.RefusedCount;

        foreach (var batch in Order(payload.Action, rows.Where(x => !x.IsRefused).ToList()).Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RunBatchAsync(user, view, payload, batch, result);
            processed += batch.Length;

            // The result first: a progress save writes the result recorded so far.
            await SetResultAsync(context, result, cancellationToken);
            await context.Progress.Report(new JobProgressInfo { ProcessedCount = processed, TotalCount = skus.Count, Message = GetProgressMessage(result, processed) }, cancellationToken);
        }

        result.Storefront = await indexingTexts.GetIndexingSentenceAsync();
        await SetResultAsync(context, result, cancellationToken);
    }

    protected virtual async Task RunBatchAsync(ClaimsPrincipal user, CatalogStoreView view, ProductActionJobPayload payload, ProductSetupRow[] batch,
        ProductActionResult result)
    {
        var recorded = new HashSet<int>();

        try
        {
            // The plan reads the batch's products again, as they are now.
            var plan = await planner.PlanAsync(user, view, payload.Action, payload.Mode, batch, isApprovedRun: true);

            foreach (var row in batch.Where(x => x.IsRefused))
            {
                AddNote(result.Refused, row);
                result.RefusedCount++;
                recorded.Add(row.Number);
            }

            var planned = batch.Where(x => !x.IsRefused).ToList();

            if (payload.Action == ProductActions.Delete)
            {
                await DeleteAsync(plan, planned, result);
            }
            else
            {
                await SaveAsync(planned, result);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "A batch of the action {Action} in store {StoreId} failed", payload.Action, view.Store.Id);

            foreach (var row in batch.Where(x => !recorded.Contains(x.Number)))
            {
                AddNote(result.Failed, row, "Its batch failed; send the same call again to finish the job.");
                result.FailedCount++;
            }
        }
    }

    // The products with their variations, each named: Pricing, Inventory and the search index take the products that the
    // deletion's event names, while the database deletes the variations of a deleted product unnamed.
    protected virtual async Task DeleteAsync(ProductActionPlan plan, IList<ProductSetupRow> planned, ProductActionResult result)
    {
        if (planned.Count == 0)
        {
            return;
        }

        var variationIds = planned.SelectMany(x => plan.Variations.TryGetValue(x.Product.Id, out var ids) ? ids : []).ToList();
        await itemService.DeleteAsync(planned.Select(x => x.Product.Id).Concat(variationIds).ToList());

        result.DeletedCount += planned.Count;
        result.VariationsDeletedCount += variationIds.Count;
    }

    protected virtual async Task SaveAsync(IList<ProductSetupRow> planned, ProductActionResult result)
    {
        var changed = planned.Where(x => x.HasChanges).ToList();

        if (changed.Count > 0)
        {
            await itemService.SaveChangesAsync(changed.Select(x => x.Product).ToList());
        }

        result.ChangedCount += changed.Count;
        result.UnchangedCount += planned.Count - changed.Count;
    }

    // A deletion takes the variations first: a variation named with its product is gone once its product is deleted.
    protected virtual IList<ProductSetupRow> Order(string action, IList<ProductSetupRow> rows)
    {
        return action == ProductActions.Delete
            ? rows.OrderBy(x => string.IsNullOrEmpty(x.Product.MainProductId) ? 1 : 0).ToList()
            : rows;
    }

    // The names of the approved change, or the names the payload carries when the tool ran without a change.
    protected virtual async Task<IList<string>> GetSkusAsync(ProductActionJobPayload payload)
    {
        if (payload.Skus != null)
        {
            return payload.Skus;
        }

        var change = await pendingChangeService.GetByIdAsync(payload.PendingChangeId)
            ?? throw new InvalidOperationException($"The approved change '{payload.PendingChangeId}' whose products the job changes was not found.");

        using var arguments = JsonDocument.Parse(change.Arguments);

        return arguments.RootElement.GetProperty("skus").EnumerateArray().Select(x => x.GetString()).ToList();
    }

    protected virtual ProductActionResult CreateResult(string action, int count)
    {
        var result = AbstractTypeFactory<ProductActionResult>.TryCreateInstance();
        result.ProductCount = count;

        if (action == ProductActions.Delete)
        {
            result.DeletedCount = 0;
            result.VariationsDeletedCount = 0;
        }
        else
        {
            result.ChangedCount = 0;
            result.UnchangedCount = 0;
        }

        return result;
    }

    protected static string GetProgressMessage(ProductActionResult result, int processed)
    {
        var done = result.DeletedCount != null
            ? string.Create(CultureInfo.InvariantCulture, $"{result.DeletedCount:N0} deleted with {result.VariationsDeletedCount:N0} variations")
            : string.Create(CultureInfo.InvariantCulture, $"{result.ChangedCount:N0} changed, {result.UnchangedCount:N0} unchanged");

        return string.Create(CultureInfo.InvariantCulture,
            $"{processed:N0} of {result.ProductCount:N0} products: {done}, {result.RefusedCount:N0} refused, {result.FailedCount:N0} failed.");
    }

    protected static async Task SetResultAsync(IJobExecutionContext context, ProductActionResult result, CancellationToken cancellationToken)
    {
        if (context is IMcpJobResultContext results)
        {
            await results.SetResultAsync(result, cancellationToken);
        }
    }

    protected static void AddNote(IList<ProductRowNote> notes, ProductSetupRow row, string reason = null)
    {
        var note = AbstractTypeFactory<ProductRowNote>.TryCreateInstance();
        note.Row = row.Number;
        note.Sku = row.Sku;
        note.Reason = reason ?? string.Join(" ", row.GetErrors());
        notes.Add(note);
    }
}
