using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.ListEntry;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Services;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Applies a plan in order, as the back office saves the same changes: a catalog through ICatalogService, categories through
// ICategoryService and the mover that REST's move uses, properties through IPropertyService, dictionary values through their
// service, links with the linked categories and products, as the links API saves them. Consecutive additions are saved
// together; a failure stops the rest, and nothing is rolled back. A failure is logged; the answer says what failed in the
// applier's own words (McpException), never in an exception's text.
public class CatalogChangeApplier(
    ICatalogService catalogService,
    ICategoryService categoryService,
    IItemService itemService,
    IPropertyService propertyService,
    IPropertyDictionaryItemService dictionaryItemService,
    ListEntryMover<Category> categoryMover,
    ILogger<CatalogChangeApplier> logger)
{
    public virtual async Task<CatalogChangeApplyResult> ApplyAsync(CatalogChangePlan plan)
    {
        var result = AbstractTypeFactory<CatalogChangeApplyResult>.TryCreateInstance();
        var start = 0;

        while (start < plan.Changes.Count)
        {
            var batch = TakeBatch(plan.Changes, start);

            try
            {
                await ApplyBatchAsync(batch);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "A change of the catalog {CatalogId} failed: {Change}", plan.Draft.Catalog.Id, batch[0].Label);

                // A batch is one save: it fails as a whole.
                result.Failed = batch[0];
                result.Error = GetError(ex, batch);
                result.NotApplied = plan.Changes.Skip(start + 1).ToList();

                return result;
            }

            result.Applied.AddRange(batch);
            start += batch.Count;
        }

        return result;
    }

    // The answer never carries an exception's text: it may hold a third party's trace or a secret. The applier's own
    // refusals (McpException) say what was not found, or what was saved before the failure. The other changes of the batch
    // were not saved either.
    protected virtual string GetError(Exception ex, IList<CatalogPlannedChange> batch)
    {
        var error = ex is McpException ? ex.Message : "It could not be applied; the platform log has the details.";

        return (batch.Count - 1) switch
        {
            0 => error,
            1 => $"{error} The change saved with it was not applied either.",
            var others => $"{error} The {others} changes saved with it were not applied either.",
        };
    }

    // Consecutive additions of categories, each after its parent's save, of properties, or consecutive changes of links; any
    // other change alone.
    protected virtual IList<CatalogPlannedChange> TakeBatch(IList<CatalogPlannedChange> changes, int start)
    {
        var first = changes[start];
        var batch = new List<CatalogPlannedChange> { first };

        if (first.Operation is not (CatalogChangeOperations.AddCategory or CatalogChangeOperations.AddProperty or CatalogChangeOperations.AddLink or
            CatalogChangeOperations.RemoveLink))
        {
            return batch;
        }

        for (var i = start + 1; i < changes.Count && changes[i].Operation == first.Operation; i++)
        {
            if (first.Operation == CatalogChangeOperations.AddCategory && batch.Any(x => x.Category == changes[i].Category.Parent))
            {
                break;
            }

            batch.Add(changes[i]);
        }

        return batch;
    }

    protected virtual Task ApplyBatchAsync(IList<CatalogPlannedChange> batch)
    {
        return batch[0].Operation switch
        {
            CatalogChangeOperations.CreateCatalog => catalogService.SaveChangesAsync([batch[0].Catalog]),
            CatalogChangeOperations.AddLink => SaveLinksAsync(batch, add: true),
            CatalogChangeOperations.RemoveLink => SaveLinksAsync(batch, add: false),
            CatalogChangeOperations.AddCategory => AddCategoriesAsync(batch),
            CatalogChangeOperations.AddProperty => AddPropertiesAsync(batch),
            CatalogChangeOperations.RenameCategory => RenameCategoryAsync(batch[0]),
            CatalogChangeOperations.MoveCategory => MoveCategoryAsync(batch[0]),
            CatalogChangeOperations.RemoveCategory => categoryService.DeleteAsync([batch[0].Category.Category.Id]),
            CatalogChangeOperations.ChangeProperty => ChangePropertyAsync(batch[0]),
            CatalogChangeOperations.RemoveProperty => propertyService.DeleteAsync([batch[0].Property.Id], doDeleteValues: true),
            _ => throw new InvalidOperationException($"A catalog change has no operation the applier knows: {batch[0].Operation}."),
        };
    }

    // The new categories as planned; a parent added by the call has its id from its own save before.
    protected virtual async Task AddCategoriesAsync(IList<CatalogPlannedChange> batch)
    {
        var categories = batch.Select(x =>
        {
            var category = x.Category.Category;
            category.ParentId = x.Category.Parent.IsRoot ? null : x.Category.Parent.Category.Id;

            return category;
        }).ToList();

        // The save gives each category its id.
        await categoryService.SaveChangesAsync(categories);
    }

    // As the links API: the linked categories and products read with their links, each link added or removed, then one save
    // of the categories and one of the products. A link into a category the call added names its id from that save.
    protected virtual async Task SaveLinksAsync(IList<CatalogPlannedChange> batch, bool add)
    {
        var categoryIds = batch.Where(x => x.LinkedCategory != null).Select(x => x.LinkedCategory.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var productIds = batch.Where(x => x.LinkedProduct != null).Select(x => x.LinkedProduct.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var categories = categoryIds.Count == 0 ? [] : await categoryService.GetAsync(categoryIds, CategoryResponseGroup.WithLinks.ToString());
        var products = productIds.Count == 0 ? [] : await itemService.GetAsync(productIds, (ItemResponseGroup.Links | ItemResponseGroup.ItemProperties).ToString());

        foreach (var change in batch)
        {
            ApplyLink(change, categories, products, add);
        }

        if (products.Count > 0)
        {
            await itemService.SaveChangesAsync(products);
        }

        if (categories.Count > 0)
        {
            await categoryService.SaveChangesAsync(categories);
        }
    }

    // One change's link, added to or removed from the links of what it links, among the categories and products read.
    protected virtual void ApplyLink(CatalogPlannedChange change, IList<Category> categories, IList<CatalogProduct> products, bool add)
    {
        IHasLinks entry = change.LinkedCategory != null
            ? categories.FirstOrDefault(x => x.Id.EqualsIgnoreCase(change.LinkedCategory.Id))
            : products.FirstOrDefault(x => x.Id.EqualsIgnoreCase(change.LinkedProduct.Id));

        if (entry == null)
        {
            throw new McpException($"{change.Label}: what it links was not found: it was removed meanwhile.");
        }

        var link = AbstractTypeFactory<CategoryLink>.TryCreateInstance();
        link.ListEntryId = entry.Id;
        link.CatalogId = change.Catalog.Id;
        link.CategoryId = change.Category.IsRoot ? null : change.Category.Category.Id;

        if (add && !entry.Links.Contains(link))
        {
            entry.Links.Add(link);
        }
        else if (!add && !entry.Links.Remove(link))
        {
            // Not among the links as the change names it: removed meanwhile, or saved through the API without its
            // catalog's id. Nothing is saved, so no removal is answered as applied.
            throw new McpException($"{change.Label}: the link was not found, so it was not removed.");
        }
    }

    protected virtual async Task AddPropertiesAsync(IList<CatalogPlannedChange> batch)
    {
        var properties = batch.Select(x =>
        {
            var property = x.Property;
            property.CategoryId = x.Category.IsRoot ? null : x.Category.Category.Id;

            return property;
        }).ToList();

        // The save gives each property its id, which its dictionary values take.
        await propertyService.SaveChangesAsync(properties);

        var items = batch.SelectMany(x => x.AddedValues.Select(item =>
        {
            item.PropertyId = x.Property.Id;

            return item;
        })).ToList();

        if (items.Count > 0)
        {
            await SaveValuesAsync(items, "The properties were added, but not their dictionary values");
        }
    }

    // Dictionary values saved after their property: a failure says what was saved before it.
    protected virtual async Task SaveValuesAsync(IList<PropertyDictionaryItem> items, string savedBefore)
    {
        try
        {
            await dictionaryItemService.SaveChangesAsync(items);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new McpException($"{savedBefore}; the platform log has the details.", ex);
        }
    }

    // The saved category again, whole, so a field the plan did not read is saved as it is.
    protected virtual async Task RenameCategoryAsync(CatalogPlannedChange change)
    {
        var category = (await categoryService.GetAsync([change.Category.Category.Id])).FirstOrDefault()
            ?? throw new McpException($"{change.Label} was not found: it was removed meanwhile.");

        category.Name = change.Name;
        await categoryService.SaveChangesAsync([category]);
    }

    // As REST's move: the category's list entry with its outline, which the mover's check of a move under itself reads.
    protected virtual async Task MoveCategoryAsync(CatalogPlannedChange change)
    {
        var category = (await categoryService.GetAsync([change.Category.Category.Id], $"{CategoryResponseGroup.Info},{CategoryResponseGroup.WithOutlines}")).FirstOrDefault()
            ?? throw new McpException($"{change.Label} was not found: it was removed meanwhile.");

        var entry = AbstractTypeFactory<CategoryListEntry>.TryCreateInstance();
        entry.FromModel(category);

        var request = AbstractTypeFactory<ListEntriesMoveRequest>.TryCreateInstance();
        request.Catalog = category.CatalogId;
        request.Category = change.ToParent.IsRoot ? null : change.ToParent.Category.Id;
        request.ListEntries = [entry];

        var moved = await categoryMover.PrepareMoveAsync(request);
        await categoryMover.ConfirmMoveAsync(moved);
    }

    // The saved property again, with the planned display names and required; then the dictionary values.
    protected virtual async Task ChangePropertyAsync(CatalogPlannedChange change)
    {
        if (change.PropertyChanged)
        {
            var property = (await propertyService.GetByIdsAsync([change.Property.Id])).FirstOrDefault()
                ?? throw new McpException($"{change.Label} was not found: it was removed meanwhile.");

            property.DisplayNames = change.Property.DisplayNames;
            property.Required = change.Property.Required;
            await propertyService.SaveChangesAsync([property]);
        }

        var savedBefore = change.PropertyChanged ? "The property's display name and required were saved, but not its values" : "No value was changed";

        if (change.AddedValues.Count > 0)
        {
            foreach (var item in change.AddedValues)
            {
                item.PropertyId = change.Property.Id;
            }

            await SaveValuesAsync(change.AddedValues, savedBefore);
            savedBefore = "The values were added, but not removed";
        }

        if (change.RemovedValues.Count > 0)
        {
            try
            {
                await dictionaryItemService.DeleteAsync(change.RemovedValues.Select(x => x.Id).ToList());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new McpException($"{savedBefore}; the platform log has the details.", ex);
            }
        }
    }
}
