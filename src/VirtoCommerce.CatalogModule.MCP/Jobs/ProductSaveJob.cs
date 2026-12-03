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
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.CatalogModule.MCP.Services;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;

namespace VirtoCommerce.CatalogModule.MCP.Jobs;

// The job of an approved save_products. It reads the rows from the approved change, so they are kept once, and saves them
// in batches of 100 in the call's order, a product before its variations. Each batch is planned on the data of that
// moment, as the approver, and as the requester when another user approved the change, so it saves only what both may
// save; then it is applied part by part. A batch that fails counts its rows as failed and the next one goes on: the same
// call sent again finishes the job, as rows are matched by SKU. The result names every refused and failed row and every
// image not found, by the rows of the call.
public class ProductSaveJob(
    IMcpPendingChangeService pendingChangeService,
    JobUserPrincipals principals,
    CatalogAccess access,
    ProductSavePlanner planner,
    IProductSetupService setupService,
    ISearchProvider searchProvider,
    ProductIndexingTexts indexingTexts,
    ILogger<ProductSaveJob> logger)
    : IBackgroundJobHandler<ProductSaveJobPayload>
{
    public const int BatchSize = 100;

    // The ids a search index count asks for at once.
    public const int IndexCountBatchSize = 1000;

    public virtual async Task Execute(ProductSaveJobPayload payload, IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);

        var products = await GetProductsAsync(payload);
        var user = await principals.CreateAsync(payload.UserId)
            ?? throw new InvalidOperationException("The user the change runs as no longer exists or is locked out.");
        var requester = await principals.CreateRequesterAsync(payload.RequesterId, payload.UserId);
        var view = await access.GetStoreViewAsync(user, payload.StoreId);
        // The store's catalogs are worked out once for the run: the requester's view and every batch take the user's.
        var requesterView = requester == null ? null : await access.GetStoreViewAsync(requester, payload.StoreId, view.StoreCatalogs);
        var result = AbstractTypeFactory<ProductSaveResult>.TryCreateInstance();
        result.RowCount = products.Count;
        var refusedSkus = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var changedIds = new List<string>();
        var processed = 0;

        foreach (var batch in OrderParentsFirst(products).Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SaveBatchAsync(user, view, requester, requesterView, batch, result, refusedSkus, changedIds);
            processed += batch.Length;

            // The result first: a progress save writes the result recorded so far.
            await SetResultAsync(context, result, cancellationToken);
            await context.Progress.Report(new JobProgressInfo { ProcessedCount = processed, TotalCount = products.Count, Message = GetProgressMessage(result, processed) }, cancellationToken);
        }

        result.Index = await GetIndexTextAsync(changedIds);
        result.Storefront = await indexingTexts.GetIndexingSentenceAsync();
        await SetResultAsync(context, result, cancellationToken);
    }

    // requester: the requester of a change another user approved, with the store as the requester sees it (requesterView);
    // null otherwise.
    protected virtual async Task SaveBatchAsync(ClaimsPrincipal user, CatalogStoreView view, ClaimsPrincipal requester, CatalogStoreView requesterView,
        (int Number, JsonElement Row)[] batch, ProductSaveResult result, IDictionary<string, int> refusedSkus, IList<string> changedIds)
    {
        // The rows counted as refused: a batch that fails then counts only its other rows as failed.
        var recorded = new HashSet<int>();

        try
        {
            var products = batch.Select(x => x.Row).ToList();
            var numbers = batch.Select(x => x.Number).ToList();
            var rows = await planner.PlanAsync(user, view, products, isApprovedRun: true, refusedSkus, numbers);
            if (requester != null)
            {
                rows = await planner.RefuseForRequesterAsync(requester, requesterView, products, rows, refusedSkus, numbers);
            }

            foreach (var row in rows.Where(x => x.IsRefused))
            {
                result.Refused.Add(CreateNote(row.Number, row.Sku, string.Join(" ", row.GetErrors())));
                result.RefusedCount++;
                AddRefusedSku(refusedSkus, row.Sku, row.Number);
                recorded.Add(row.Number);
            }

            var saved = rows.Where(x => !x.IsRefused).ToList();
            await setupService.ApplyAsync(view.Store, saved, view.StoreCatalogs);

            foreach (var row in saved)
            {
                Count(result, row, changedIds);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "A batch of save_products in store {StoreId} failed", view.Store.Id);

            foreach (var (number, row) in batch.Where(x => !recorded.Contains(x.Number)))
            {
                var sku = GetText(row, "sku");
                result.Failed.Add(CreateNote(number, sku, "Its batch of rows could not be saved; send the same call again to finish the job."));
                result.FailedCount++;
                AddRefusedSku(refusedSkus, sku, number);
            }
        }
    }

    protected virtual void Count(ProductSaveResult result, ProductSetupRow row, IList<string> changedIds)
    {
        if (!row.HasChanges)
        {
            result.UnchangedCount++;
            return;
        }

        if (row.IsNewProduct)
        {
            result.CreatedCount++;
        }
        else
        {
            result.UpdatedCount++;
        }

        changedIds.Add(row.Product.Id);

        if (row.GetSection(CatalogProductSetupPart.PartName) is CatalogProductSection { Images: not null })
        {
            result.ImagesLinkedCount += row.Product.Images?.Count ?? 0;
        }

        foreach (var warning in row.Warnings)
        {
            result.ImagesMissing.Add(CreateNote(row.Number, row.Sku, warning));
            result.ImagesMissingCount++;
        }
    }

    // The rows of the approved change, or the rows the payload carries when the tool ran without a change.
    protected virtual async Task<IList<JsonElement>> GetProductsAsync(ProductSaveJobPayload payload)
    {
        if (payload.Products != null)
        {
            return payload.Products;
        }

        var change = await pendingChangeService.GetByIdAsync(payload.PendingChangeId)
            ?? throw new InvalidOperationException($"The approved change '{payload.PendingChangeId}' whose rows the job saves was not found.");

        using var arguments = JsonDocument.Parse(change.Arguments);

        return arguments.RootElement.GetProperty("products").EnumerateArray().Select(x => x.Clone()).ToList();
    }

    // The rows with their places in the call: products first, then variations, each in the call's order, so a variation's
    // parent is saved before it.
    protected virtual IList<(int Number, JsonElement Row)> OrderParentsFirst(IList<JsonElement> products)
    {
        return products
            .Select((row, i) => (Number: i + 1, Row: row))
            .OrderBy(x => string.IsNullOrWhiteSpace(GetText(x.Row, "parent_sku")) ? 0 : 1)
            .ToList();
    }

    // How many of the products changed are in the search index now, counted by their ids; null when the index cannot be
    // read: the rows are saved, and a count that fails does not fail the finished job.
    protected virtual async Task<string> GetIndexTextAsync(IList<string> ids)
    {
        if (ids.Count == 0)
        {
            return null;
        }

        long indexed = 0;

        try
        {
            foreach (var batch in ids.Chunk(IndexCountBatchSize))
            {
                var request = AbstractTypeFactory<SearchRequest>.TryCreateInstance();
                request.Filter = new IdsFilter { Values = batch };
                // The provider of Elasticsearch through NEST counts exactly only when one document is asked for.
                request.Take = 1;
                indexed += (await searchProvider.SearchAsync(KnownDocumentTypes.Product, request)).TotalCount;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The answer never carries an exception's text: it may hold a third party's trace or a secret.
            logger.LogError(ex, "The search index could not count the products that save_products created or updated");

            return null;
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"{indexed:N0} of the {ids.Count:N0} products created or updated are in the search index now; the rest follow as the index catches up.");
    }

    protected static string GetProgressMessage(ProductSaveResult result, int processed)
    {
        return string.Create(CultureInfo.InvariantCulture,
            $"{processed:N0} of {result.RowCount:N0} rows: {result.CreatedCount:N0} created, {result.UpdatedCount:N0} updated, " +
            $"{result.UnchangedCount:N0} unchanged, {result.RefusedCount:N0} refused, {result.FailedCount:N0} failed.");
    }

    protected static async Task SetResultAsync(IJobExecutionContext context, ProductSaveResult result, CancellationToken cancellationToken)
    {
        if (context is IMcpJobResultContext results)
        {
            await results.SetResultAsync(result, cancellationToken);
        }
    }

    protected static ProductRowNote CreateNote(int number, string sku, string reason)
    {
        var note = AbstractTypeFactory<ProductRowNote>.TryCreateInstance();
        note.Row = number;
        note.Sku = sku;
        note.Reason = reason;

        return note;
    }

    protected static void AddRefusedSku(IDictionary<string, int> refusedSkus, string sku, int number)
    {
        if (!string.IsNullOrWhiteSpace(sku))
        {
            refusedSkus.TryAdd(sku.Trim(), number);
        }
    }

    protected static string GetText(JsonElement row, string field)
    {
        return row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
