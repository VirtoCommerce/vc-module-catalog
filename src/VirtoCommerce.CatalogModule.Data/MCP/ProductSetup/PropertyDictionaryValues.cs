using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.CatalogModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// By alias, else by a localized value, ignoring case; of several matches, the first in the dictionary's order.
public class PropertyDictionaryValues
{
    private readonly Dictionary<string, PropertyDictionaryItem> _byAlias = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PropertyDictionaryItem> _byLocalizedValue = new(StringComparer.OrdinalIgnoreCase);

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

            foreach (var value in (item.LocalizedValues ?? []).Select(x => x.Value).Where(x => x != null))
            {
                _byLocalizedValue.TryAdd(value, item);
            }
        }

        return this;
    }

    public virtual PropertyDictionaryItem Find(string text)
    {
        if (text == null)
        {
            return null;
        }

        return _byAlias.GetValueOrDefault(text) ?? _byLocalizedValue.GetValueOrDefault(text);
    }
}
