using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.ListEntry;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.CatalogModule.Data.Services;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Applies a plan in order, as the back office saves the same changes: categories through ICategoryService and the mover
// that REST's move uses, properties through IPropertyService, dictionary values through their service. Consecutive
// additions are saved together; a failure stops the rest, and nothing is rolled back.
public class CatalogChangeApplier(
    ICategoryService categoryService,
    IPropertyService propertyService,
    IPropertyDictionaryItemService dictionaryItemService,
    ListEntryMover<Category> categoryMover)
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
                // A batch is one save: it fails as a whole.
                result.Failed = batch[0];
                result.Error = batch.Count == 1 ? ex.Message : $"{ex.Message} The {batch.Count} changes saved with it were not applied either.";
                result.NotApplied = plan.Changes.Skip(start + 1).ToList();

                return result;
            }

            result.Applied.AddRange(batch);
            start += batch.Count;
        }

        return result;
    }

    // Consecutive additions of categories, each after its parent's save, or of properties; any other change alone.
    protected virtual IList<CatalogPlannedChange> TakeBatch(IList<CatalogPlannedChange> changes, int start)
    {
        var first = changes[start];
        var batch = new List<CatalogPlannedChange> { first };

        if (first.Operation is not (CatalogChangeOperations.AddCategory or CatalogChangeOperations.AddProperty))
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
            throw new InvalidOperationException($"{savedBefore}: {ex.Message}", ex);
        }
    }

    // The saved category again, whole, so a field the plan did not read is saved as it is.
    protected virtual async Task RenameCategoryAsync(CatalogPlannedChange change)
    {
        var category = (await categoryService.GetAsync([change.Category.Category.Id])).FirstOrDefault()
            ?? throw new InvalidOperationException($"{change.Label} was not found: it was removed meanwhile.");

        category.Name = change.Name;
        await categoryService.SaveChangesAsync([category]);
    }

    // As REST's move: the category's list entry with its outline, which the mover's check of a move under itself reads.
    protected virtual async Task MoveCategoryAsync(CatalogPlannedChange change)
    {
        var category = (await categoryService.GetAsync([change.Category.Category.Id], $"{CategoryResponseGroup.Info},{CategoryResponseGroup.WithOutlines}")).FirstOrDefault()
            ?? throw new InvalidOperationException($"{change.Label} was not found: it was removed meanwhile.");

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
                ?? throw new InvalidOperationException($"{change.Label} was not found: it was removed meanwhile.");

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
                throw new InvalidOperationException($"{savedBefore}: {ex.Message}", ex);
            }
        }
    }
}
