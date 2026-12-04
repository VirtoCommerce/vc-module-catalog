using System;
using System.Collections.Generic;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// The values of a dictionary property, as a product row names one: by its alias, else by one of its localized values,
// ignoring case; of several values that match, the first in the dictionary's order. Loaded once for a plan, so each row's
// value is found without reading the whole dictionary again.
public class PropertyDictionaryValues
{
    private readonly Dictionary<string, PropertyDictionaryItem> _byAlias = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PropertyDictionaryItem> _byLocalizedValue = new(StringComparer.OrdinalIgnoreCase);

    // The values in the dictionary's order.
    public IList<PropertyDictionaryItem> Items { get; private set; } = [];

    public virtual PropertyDictionaryValues Load(IList<PropertyDictionaryItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        Items = items;
        _byAlias.Clear();
        _byLocalizedValue.Clear();

        foreach (var item in items)
        {
            if (item.Alias != null)
            {
                _byAlias.TryAdd(item.Alias, item);
            }

            foreach (var localizedValue in item.LocalizedValues ?? [])
            {
                if (localizedValue.Value != null)
                {
                    _byLocalizedValue.TryAdd(localizedValue.Value, item);
                }
            }
        }

        return this;
    }

    // The value a row's text names; null when none does.
    public virtual PropertyDictionaryItem Find(string text)
    {
        if (text == null)
        {
            return null;
        }

        return _byAlias.GetValueOrDefault(text) ?? _byLocalizedValue.GetValueOrDefault(text);
    }
}
