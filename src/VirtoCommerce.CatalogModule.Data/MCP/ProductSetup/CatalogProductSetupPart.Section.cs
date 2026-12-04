using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.Core.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Core.Model.ListEntry;
using VirtoCommerce.CatalogModule.Core.Model.Search;
using VirtoCommerce.CatalogModule.Core.Services;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// Catalog's section of a product row: the row's own fields. The rows come resolved by the tools: an existing product's
// copy, or a new product with its id, code, catalog, category and parent set, and the category an existing product moves
// to, with the paths the user may read. A field the row leaves out changes nothing; an empty text clears a text field.
public partial class CatalogProductSetupPart
{
    // The image group an uploaded image is linked in.
    public const string ImageGroup = "images";

    // The dictionary values one search of the plan reads at a time.
    public const int DictionaryItemPageSize = 1000;

    public virtual Type SectionType => typeof(CatalogProductSection);

    public virtual async Task<IList<McpSetupPartPlan>> PlanAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        var dictionaryItems = await GetDictionaryItemsAsync(rows);
        var newReviewType = await GetNewReviewTypeAsync();
        var result = new List<McpSetupPartPlan>();

        foreach (var row in rows)
        {
            var plan = AbstractTypeFactory<McpSetupPartPlan>.TryCreateInstance();
            // The tools check the row's product permission, create or update on its catalog, before the parts plan.
            plan.RequiredPermissions = [];

            if (row.GetSection(Name) is CatalogProductSection section)
            {
                PlanProduct(context, row, section, plan, dictionaryItems, newReviewType);
            }

            // The part saves a new product and one the row changes (ApplyAsync), and no refused row: only those meet the
            // save's checks.
            if (plan.Errors.Count == 0 && (row.IsNewProduct || plan.Changes.Count > 0))
            {
                await AddValidationErrorsAsync(row, plan);
            }

            result.Add(plan);
        }

        return result;
    }

    // Saves the rows' products in one save, with their uploaded images linked; then moves the products whose category
    // changes, with their variations, as the REST move does.
    public virtual async Task ApplyAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        var catalogs = await GetCatalogsAsync(context, rows);

        foreach (var row in rows)
        {
            if (row.GetSection(Name) is CatalogProductSection { Images: not null } section)
            {
                await LinkImagesAsync(context, row, section.Images);
            }

            catalogs.TryGetValue(row.Product.CatalogId, out var catalog);
            AbstractTypeFactory<CatalogSeoInfoDefaults>.TryCreateInstance().PrepareProduct(row.Product, catalog, row.IsNewProduct);
        }

        // One save: a new variation and its new parent go together, the database orders their inserts.
        await itemService.SaveChangesAsync(rows.Select(x => x.Product).ToList());

        foreach (var group in rows.Where(IsMoved).GroupBy(x => x.Category.Id, StringComparer.OrdinalIgnoreCase))
        {
            var request = AbstractTypeFactory<ListEntriesMoveRequest>.TryCreateInstance();
            request.Catalog = group.First().Category.CatalogId;
            request.Category = group.Key;
            request.ListEntries = group.Select(x =>
            {
                var entry = AbstractTypeFactory<ProductListEntry>.TryCreateInstance();
                entry.Id = x.Product.Id;
                entry.Type = ProductListEntry.TypeName;

                return (ListEntryBase)entry;
            }).ToList();

            await productMover.ConfirmMoveAsync(await productMover.PrepareMoveAsync(request));
        }
    }

    // newReviewType: the review type of a new description (GetNewReviewTypeAsync).
    protected virtual void PlanProduct(ProductSetupContext context, ProductSetupRow row, CatalogProductSection section, McpSetupPartPlan plan,
        IDictionary<string, PropertyDictionaryValues> dictionaryItems, string newReviewType)
    {
        var product = row.Product;

        if (row.IsNewProduct)
        {
            plan.AddChange("category", null, row.CategoryPath);
            plan.AddChange("parent_sku", null, section.ParentSku);
        }
        else if (IsMoved(row))
        {
            // The move itself happens on save, through the product mover; the product's copy keeps its category. Both
            // paths are the tools', as the user may read them.
            plan.AddChange("category", row.CurrentCategoryPath, row.CategoryPath);
        }

        PlanName(row, section, plan);
        PlanText(plan, "gtin", product.Gtin, section.Gtin, x => product.Gtin = x);
        PlanText(plan, "vendor", product.Vendor, section.Vendor, x => product.Vendor = x);
        PlanText(plan, "manufacturer_part_number", product.ManufacturerPartNumber, section.ManufacturerPartNumber, x => product.ManufacturerPartNumber = x);
        PlanFlag(plan, "active", product.IsActive, section.Active, x => product.IsActive = x);
        PlanFlag(plan, "buyable", product.IsBuyable, section.Buyable, x => product.IsBuyable = x);
        PlanFlag(plan, "track_inventory", product.TrackInventory, section.TrackInventory, x => product.TrackInventory = x);
        PlanDescriptions(context, row, section, plan, newReviewType);
        PlanProperties(context, row, section, plan, dictionaryItems);
        PlanImages(row, section, plan);
    }

    // The checks ItemService runs when it saves a product (ValidateProductsAsync), on the product as the row leaves it: a
    // row the save would refuse is refused here, before the approval, instead of failing its whole batch in the job. The
    // refusal gives the validators' messages.
    protected virtual async Task AddValidationErrorsAsync(ProductSetupRow row, McpSetupPartPlan plan)
    {
        var results = new[] { await productValidator.ValidateAsync(row.Product), await propertiesValidator.ValidateAsync(row.Product) };
        var messages = results
            .SelectMany(x => x.Errors)
            .Select(x => x.ErrorMessage?.Trim())
            .Where(x => !string.IsNullOrEmpty(x))
            .Select(x => x.EndsWith('.') ? x : $"{x}.")
            .Distinct()
            .ToList();

        if (messages.Count > 0)
        {
            plan.Errors.Add($"SKU '{row.Sku}' cannot be saved: {string.Join(" ", messages)}");
        }
    }

    protected virtual void PlanName(ProductSetupRow row, CatalogProductSection section, McpSetupPartPlan plan)
    {
        if (section.Name == null)
        {
            return;
        }

        var name = section.Name.Trim();
        if (name.Length == 0)
        {
            plan.Errors.Add("name is empty: a product needs a name.");
            return;
        }

        plan.AddChange("name", row.IsNewProduct ? null : row.Product.Name, name);
        row.Product.Name = name;
    }

    // A text field: left out keeps it, an empty text clears it.
    protected virtual void PlanText(McpSetupPartPlan plan, string field, string current, string value, Action<string> set)
    {
        if (value == null)
        {
            return;
        }

        var text = value.Trim().Length == 0 ? null : value.Trim();
        plan.AddChange(field, current, text);
        set(text);
    }

    protected virtual void PlanFlag(McpSetupPartPlan plan, string field, bool? current, bool? value, Action<bool?> set)
    {
        if (value == null)
        {
            return;
        }

        plan.AddChange(field, current, value);
        set(value);
    }

    // description: the store's default language; descriptions: the languages they name. A text changes the description of
    // its language that the storefront shows (GetLanguageReview), or adds one of the type newReviewType; an empty text
    // removes it. When the storefront would then show another description in the language, the plan warns.
    protected virtual void PlanDescriptions(ProductSetupContext context, ProductSetupRow row, CatalogProductSection section, McpSetupPartPlan plan,
        string newReviewType)
    {
        var texts = new List<(string Language, string Text)>();
        var defaultLanguage = context.Store?.DefaultLanguage;

        if (section.Description != null)
        {
            texts.Add((defaultLanguage, section.Description));
        }

        texts.AddRange((section.Descriptions ?? new Dictionary<string, string>()).Select(x => (x.Key, x.Value ?? string.Empty)));

        foreach (var (language, text) in texts)
        {
            if (string.IsNullOrEmpty(language))
            {
                plan.Errors.Add("description needs the store's default language, which the store does not have: give the text by language in descriptions.");
                continue;
            }

            var from = GetLanguageReview(row.Product, language)?.Content;
            var to = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            // Whole texts: two descriptions that differ after their first characters are a change. A preview cuts them.
            plan.AddChange($"description ({language})", from, to);
            SetDescription(row.Product, language, to, newReviewType);
            AddShownDescriptionWarning(row, language, to, plan);
        }
    }

    // The language's description (GetLanguageReview) changed in place, or a new one of the type newReviewType; null removes
    // it.
    protected virtual void SetDescription(CatalogProduct product, string language, string text, string newReviewType)
    {
        product.Reviews ??= [];
        var review = GetLanguageReview(product, language);

        if (text == null)
        {
            if (review != null)
            {
                // By reference: a review without an id equals any other review without one (Entity.Equals).
                product.Reviews = product.Reviews.Where(x => !ReferenceEquals(x, review)).ToList();
            }

            return;
        }

        if (review == null)
        {
            review = AbstractTypeFactory<EditorialReview>.TryCreateInstance();
            review.LanguageCode = language;
            review.ReviewType = newReviewType;
            product.Reviews.Add(review);
        }

        review.Content = text;
    }

    // The description of the language that a row changes: the one the storefront shows among the product's descriptions in
    // the language (GetStorefrontReview), so a row changes what customers see there; null when none is in the language. A
    // description without a language is left as it is: it serves every language.
    protected virtual EditorialReview GetLanguageReview(CatalogProduct product, string language)
    {
        return GetStorefrontReview((product.Reviews ?? []).Where(x => x.LanguageCode.EqualsIgnoreCase(language)).ToList(), language);
    }

    // Warns when the storefront would show another description in the language than the row leaves there: one without a
    // language of the type it shows first, or another one of the language that a removal leaves.
    protected virtual void AddShownDescriptionWarning(ProductSetupRow row, string language, string text, McpSetupPartPlan plan)
    {
        var shown = GetStorefrontReview(row.Product.Reviews ?? [], language);

        if (shown == null || shown.Content.EmptyToNull() == text)
        {
            return;
        }

        var kind = (string.IsNullOrEmpty(shown.ReviewType) ? "description" : $"{shown.ReviewType} description") +
            (shown.LanguageCode == null ? " without a language" : string.Empty);

        plan.Warnings.Add(text == null
            ? $"SKU '{row.Sku}': in {language} the storefront goes on showing its {kind} after this row removes one; the back office removes that one."
            : $"SKU '{row.Sku}': in {language} the storefront shows its {kind} instead of the one this row sets; the back office changes that one.");
    }

    // Properties by name among the product's own ones (a variation's variation ones too): each value converted to the
    // property's type; a dictionary value matched by its alias or one of its values; null removes the values; a property
    // with several values takes its complete list.
    protected virtual void PlanProperties(ProductSetupContext context, ProductSetupRow row, CatalogProductSection section, McpSetupPartPlan plan,
        IDictionary<string, PropertyDictionaryValues> dictionaryItems)
    {
        if (section.Properties == null)
        {
            return;
        }

        var language = context.Store?.DefaultLanguage;
        var properties = GetOwnProperties(row.Product).ToList();

        foreach (var (name, value) in section.Properties)
        {
            var property = properties.FirstOrDefault(x => x.Name.EqualsIgnoreCase(name));
            if (property == null)
            {
                plan.Errors.Add($"Property '{name}' is not one of this product's: its category has no such property. setup_catalog or " +
                    "apply_catalog_changes adds one.");
                continue;
            }

            dictionaryItems.TryGetValue(property.Id ?? string.Empty, out var items);
            var values = ConvertValues(property, value, items ?? AbstractTypeFactory<PropertyDictionaryValues>.TryCreateInstance(), language, out var error);
            if (error != null)
            {
                plan.Errors.Add(error);
                continue;
            }

            var from = GetValue(property, language);
            SetValues(property, values, language);
            var to = GetValue(property, language);

            if (!IsSameValue(from, to))
            {
                plan.AddChange($"properties.{property.Name}", FormatValue(from), FormatValue(to));
            }
        }
    }

    // Whether a property keeps its value: the values as a change records them, a number by its value, so the 10.5 a row
    // sends equals the 10.5000 the database keeps.
    protected virtual bool IsSameValue(object from, object to)
    {
        return Format(from) == Format(to);

        // A number without the trailing zeros of its scale.
        static string Format(object value)
        {
            return value switch
            {
                decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
                IEnumerable<object> list => string.Join(", ", list.Select(Format)),
                _ => FormatValue(value),
            };
        }
    }

    protected virtual IList<PropertyValue> ConvertValues(Property property, object value, PropertyDictionaryValues items, string language, out string error)
    {
        error = null;
        var element = value is JsonElement json ? json : JsonSerializer.SerializeToElement(value);
        var result = new List<PropertyValue>();

        if (element.ValueKind == JsonValueKind.Null)
        {
            return result;
        }

        var elements = element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToList() : [element];
        if (elements.Count > 1 && !property.Multivalue)
        {
            error = $"Property '{property.Name}' takes one value; {elements.Count} were given.";
            return result;
        }

        foreach (var item in elements)
        {
            var propertyValue = property.Dictionary ? GetDictionaryValue(property, item, items, out error) : GetValue(property, item, out error);
            if (error != null)
            {
                return result;
            }

            // Linked to its property, as ItemService links the values it loads: the property's rules check a value through
            // it (HasPropertiesValidator), in the plan and in the save.
            propertyValue.Property = property;
            propertyValue.PropertyId = property.Id;
            propertyValue.PropertyName = property.Name;
            propertyValue.ValueType = property.ValueType;
            propertyValue.LanguageCode = property.Multilanguage ? language : null;
            result.Add(propertyValue);
        }

        return result;
    }

    protected virtual PropertyValue GetValue(Property property, JsonElement element, out string error)
    {
        error = null;
        var value = AbstractTypeFactory<PropertyValue>.TryCreateInstance();
        var converted = ConvertElement(property.ValueType, element);

        if (converted == null)
        {
            error = property.ValueType is PropertyValueType.GeoPoint or PropertyValueType.Measure or PropertyValueType.Color
                ? $"Property '{property.Name}' is of type {property.ValueType}, which save_products does not set: the back office sets it."
                : $"'{GetText(element)}' is not a value of property '{property.Name}', which takes {GetTypeText(property.ValueType)}.";
            return value;
        }

        value.Value = converted;

        return value;
    }

    // A value of a row as a value of the property's type, or null when it is none of them. save_products sets no other type.
    protected virtual object ConvertElement(PropertyValueType valueType, JsonElement element)
    {
        return valueType switch
        {
            PropertyValueType.ShortText or PropertyValueType.LongText or PropertyValueType.Html => ConvertText(element),
            PropertyValueType.Number => ConvertNumber(element),
            PropertyValueType.Integer => ConvertInteger(element),
            PropertyValueType.Boolean => ConvertBoolean(element),
            PropertyValueType.DateTime => ConvertDateTime(element),
            _ => null,
        };
    }

    // A text takes a string, a number or a boolean as it is written.
    protected virtual object ConvertText(JsonElement element)
    {
        return element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ? GetText(element) : null;
    }

    // A JSON number, or a string that parses as one. A number a decimal cannot hold, such as 1e30, is no value of the property.
    protected virtual object ConvertNumber(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDecimal(out var number) ? number : null;
        }

        return element.ValueKind == JsonValueKind.String && decimal.TryParse(element.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    // A JSON number that an int holds, or a string that parses as one.
    protected virtual object ConvertInteger(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetInt32(out var integer) ? integer : null;
        }

        return element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    // true or false, or a string that parses as one.
    protected virtual object ConvertBoolean(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return element.GetBoolean();
        }

        return element.ValueKind == JsonValueKind.String && bool.TryParse(element.GetString(), out var flag) ? flag : null;
    }

    // A string that parses as a date, in UTC: one without an offset is taken as UTC.
    protected virtual object ConvertDateTime(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
    }

    protected virtual PropertyValue GetDictionaryValue(Property property, JsonElement element, PropertyDictionaryValues items, out string error)
    {
        error = null;
        var text = GetText(element);
        var item = items.Find(text);
        var value = AbstractTypeFactory<PropertyValue>.TryCreateInstance();

        if (item == null)
        {
            var listed = McpShortening.ShortenList(items.Items).Select(x => x.Alias).ToList();
            var more = items.Items.Count > listed.Count ? $" and {items.Items.Count - listed.Count} more" : string.Empty;
            error = $"'{text}' is not a value of property '{property.Name}'. Its values: {string.Join(", ", listed)}{more}.";
            return value;
        }

        value.ValueId = item.Id;
        value.Alias = item.Alias;
        value.Value = item.Alias;

        return value;
    }

    // The property's values in the language: a property in several languages keeps its values in the other languages.
    protected virtual void SetValues(Property property, IList<PropertyValue> values, string language)
    {
        var kept = property.Multilanguage
            ? (property.Values ?? []).Where(x => !x.LanguageCode.EqualsIgnoreCase(language))
            : [];

        property.Values = kept.Concat(values).ToList();
    }

    // images: the images the row names, compared by name with the ones the product links; the files of the names it does
    // not link yet are looked up when the row is saved.
    protected virtual void PlanImages(ProductSetupRow row, CatalogProductSection section, McpSetupPartPlan plan)
    {
        if (section.Images == null)
        {
            return;
        }

        var names = new List<string>();
        foreach (var image in section.Images)
        {
            var name = imagePaths.GetFileName(image);
            if (name == null)
            {
                plan.Errors.Add($"Image '{image}' has no Latin letter or digit before its extension: name it as it was uploaded.");
                return;
            }

            names.Add(name);
        }

        section.Images = names;
        var current = (row.Product.Images ?? []).OrderBy(x => x.SortOrder).Select(x => x.Name).ToList();
        if (!current.SequenceEqual(names, StringComparer.OrdinalIgnoreCase))
        {
            plan.AddChange("images", string.Join(", ", current), string.Join(", ", names));
        }
    }

    // The images the row names, in its order, as the plan compared them: an image the product links already under the name
    // stays as it is, wherever its file is, such as one linked in the back office or uploaded through another store; a name
    // the product does not link yet takes the file uploaded for the SKU. A file that was not uploaded is left out, and the
    // row names it among its missing images.
    protected virtual async Task LinkImagesAsync(ProductSetupContext context, ProductSetupRow row, IList<string> names)
    {
        var current = (row.Product.Images ?? []).ToList();
        var images = new List<Image>();

        for (var i = 0; i < names.Count; i++)
        {
            var image = current.FirstOrDefault(x => x.Name.EqualsIgnoreCase(names[i])) ?? await GetUploadedImageAsync(context, row, names[i], current);
            if (image == null)
            {
                continue;
            }

            // By reference: an image without an id equals any other image without one (Entity.Equals).
            current.RemoveAll(x => ReferenceEquals(x, image));
            image.SortOrder = i;
            images.Add(image);
        }

        row.Product.Images = images;
    }

    // The image of the file uploaded for the SKU under the name, or null when it was not uploaded, which the row records
    // apart from its other warnings. An image the product links from that file already is kept, with its id and its texts.
    protected virtual async Task<Image> GetUploadedImageAsync(ProductSetupContext context, ProductSetupRow row, string name, IList<Image> current)
    {
        var path = imagePaths.GetAssetPath(context.Store.Id, row.Sku, name);
        if (await blobStorageProvider.GetBlobInfoAsync(path) == null)
        {
            row.MissingImages.Add(name);
            return null;
        }

        // A linked image is matched by the path the save stores: ItemService gives Url as an absolute address and keeps the
        // path in RelativeUrl.
        var image = current.FirstOrDefault(x => (string.IsNullOrEmpty(x.RelativeUrl) ? x.Url : x.RelativeUrl).EqualsIgnoreCase(path)) ??
            AbstractTypeFactory<Image>.TryCreateInstance();
        image.Url = path;
        image.RelativeUrl = path;
        image.Name = name;
        image.Group = ImageGroup;

        return image;
    }

    protected virtual bool IsMoved(ProductSetupRow row)
    {
        return !row.IsNewProduct && row.Category != null && !row.Category.Id.EqualsIgnoreCase(row.Product.CategoryId);
    }

    // The dictionary values of the dictionary properties the rows set, in one search, by property id: each property's values
    // loaded once for the plan, which finds every row's value in them (PropertyDictionaryValues).
    protected virtual async Task<IDictionary<string, PropertyDictionaryValues>> GetDictionaryItemsAsync(IList<ProductSetupRow> rows)
    {
        var propertyIds = rows
            .Where(x => x.GetSection(Name) is CatalogProductSection { Properties: not null })
            .SelectMany(x => GetOwnProperties(x.Product).Where(p => p.Dictionary && ((CatalogProductSection)x.GetSection(Name)).Properties.Keys.ContainsIgnoreCase(p.Name)))
            .Select(x => x.Id)
            .Where(x => !string.IsNullOrEmpty(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (propertyIds.Count == 0)
        {
            return new Dictionary<string, PropertyDictionaryValues>();
        }

        var criteria = AbstractTypeFactory<PropertyDictionaryItemSearchCriteria>.TryCreateInstance();
        criteria.PropertyIds = propertyIds;
        // Every value, in pages of 1,000, without copies: the values are matched, never changed.
        criteria.Take = DictionaryItemPageSize;
        var items = await dictionaryItemSearchService.SearchAllNoCloneAsync(criteria);

        return items
            .GroupBy(x => x.PropertyId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => AbstractTypeFactory<PropertyDictionaryValues>.TryCreateInstance().Load(x.ToList()), StringComparer.OrdinalIgnoreCase);
    }

    protected virtual async Task<IDictionary<string, Catalog>> GetCatalogsAsync(ProductSetupContext context, IList<ProductSetupRow> rows)
    {
        var result = context.Catalogs.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var missing = rows.Select(x => x.Product.CatalogId).Where(x => !string.IsNullOrEmpty(x) && !result.ContainsKey(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (missing.Count > 0)
        {
            foreach (var catalog in await catalogService.GetAsync(missing))
            {
                result[catalog.Id] = catalog;
            }
        }

        return result;
    }

    protected static string GetText(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
    }

    protected static string GetTypeText(PropertyValueType type)
    {
        return type switch
        {
            PropertyValueType.Number => "a number",
            PropertyValueType.Integer => "a whole number",
            PropertyValueType.Boolean => "true or false",
            PropertyValueType.DateTime => "a date",
            _ => "a text",
        };
    }

    // A value as a change records it: a list joined, a date in ISO 8601, a text whole, so that two values that differ after
    // their first characters are a change. A preview cuts long texts.
    protected static string FormatValue(object value)
    {
        return value switch
        {
            null => null,
            IEnumerable<object> list => string.Join(", ", list.Select(FormatValue)),
            DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }
}
