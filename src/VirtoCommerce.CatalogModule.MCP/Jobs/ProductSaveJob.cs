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
// save; then it is applied part by part. A batch whose products cannot be saved counts its rows as failed and the next
// one goes on: the same call sent again finishes the job, as rows are matched by SKU. A part after Catalog's that fails,
// such as the price, leaves the batch's products saved: a row of which something was saved counts as created or updated
// and saved only in part, one of which nothing was saved as failed, each with what was not saved. The result counts the
// refused, failed and partly saved rows, the images not found and the warnings, and lists them by the rows of the call;
// get_job_status shows a long list shortened, its first 20 with the count.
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
            var parts = setupService.GetParts();

            foreach (var row in saved)
            {
                Count(result, row, parts, changedIds);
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

    // parts: the product setup's parts, in their order.
    protected virtual void Count(ProductSaveResult result, ProductSetupRow row, IList<IProductSetupPart> parts, IList<string> changedIds)
    {
        if (!row.HasChanges)
        {
            result.UnchangedCount++;
            return;
        }

        var changedParts = GetChangedParts(row, parts);
        var notSaved = changedParts.Where(x => row.PartsNotSaved.ContainsIgnoreCase(x.Name)).ToList();
        var saved = changedParts.Except(notSaved).ToList();

        // A part after Catalog's failed, and nothing of the row was saved, such as a row that changes only its price.
        if (saved.Count == 0 && notSaved.Count > 0)
        {
            result.Failed.Add(CreateNote(row.Number, row.Sku, GetNotSavedText(saved, notSaved)));
            result.FailedCount++;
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

        if (notSaved.Count > 0)
        {
            result.PartlySaved.Add(CreateNote(row.Number, row.Sku, GetNotSavedText(saved, notSaved)));
            result.PartlySavedCount++;
        }

        if (row.GetSection(CatalogProductSetupPart.PartName) is CatalogProductSection { Images: not null })
        {
            result.ImagesLinkedCount += row.Product.Images?.Count ?? 0;
        }

        foreach (var image in row.MissingImages)
        {
            result.ImagesMissing.Add(CreateNote(row.Number, row.Sku,
                $"Image '{image}' was not uploaded for SKU '{row.Sku}': upload it with upload_product_image, then save the row again."));
            result.ImagesMissingCount++;
        }

        foreach (var warning in row.Warnings)
        {
            result.Warnings.Add(CreateNote(row.Number, row.Sku, warning));
            result.WarningsCount++;
        }
    }

    // The parts that change the row, in their order, as ProductSetupService applies them: Catalog's for a new product or
    // one its plan changes, each other part whose plan changes it.
    protected virtual IList<IProductSetupPart> GetChangedParts(ProductSetupRow row, IList<IProductSetupPart> parts)
    {
        return parts
            .Where(x => row.Plans.TryGetValue(x.Name, out var plan) &&
                (plan.Changes.Count > 0 || (row.IsNewProduct && x.Name.EqualsIgnoreCase(CatalogProductSetupPart.PartName))))
            .ToList();
    }

    // "Its product is saved, but its price could not be saved; send the same rows again to finish.", or without the first
    // words when nothing of the row was saved.
    protected virtual string GetNotSavedText(IList<IProductSetupPart> saved, IList<IProductSetupPart> notSaved)
    {
        var text = $"{JoinTitles(notSaved)} could not be saved; send the same rows again to finish.";

        return saved.Count == 0
            ? $"Its {text}"
            : $"Its {JoinTitles(saved)} {(saved.Count == 1 ? "is" : "are")} saved, but its {text}";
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
        var message = string.Create(CultureInfo.InvariantCulture,
            $"{processed:N0} of {result.RowCount:N0} rows: {result.CreatedCount:N0} created, {result.UpdatedCount:N0} updated, " +
            $"{result.UnchangedCount:N0} unchanged, {result.RefusedCount:N0} refused, {result.FailedCount:N0} failed.");

        return result.PartlySavedCount == 0
            ? message
            : message + string.Create(CultureInfo.InvariantCulture,
                $" Saved only in part: {result.PartlySavedCount:N0} of the created and updated rows; the result names what each one misses.");
    }

    // "price", "price and stock", "product, price and stock".
    protected static string JoinTitles(IList<IProductSetupPart> parts)
    {
        var titles = parts.Select(x => x.Title.ToLowerInvariant()).ToList();

        return titles.Count == 1 ? titles[0] : $"{string.Join(", ", titles.Take(titles.Count - 1))} and {titles[^1]}";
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
