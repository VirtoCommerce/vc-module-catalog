using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// Where an uploaded product image is kept in the asset store: catalog/uploads/{store}/{sku}/{file name}. The upload and
// the product save, which links the image, find the file by the same names.
public partial class ProductImagePaths
{
    public const string UploadsFolder = "catalog/uploads";

    // The longest file name kept.
    public const int MaxFileNameLength = 200;

    // The folder separators of a path: a name sent with a path keeps its last part.
    private static readonly char[] _folderSeparators = ['/', '\\'];

    // The asset store path of an image uploaded for a SKU of a store.
    public virtual string GetAssetPath(string storeId, string sku, string fileName)
    {
        return $"{UploadsFolder}/{GetFolderName(storeId)}/{GetFolderName(sku)}/{fileName}";
    }

    // The name a file is kept under, or null when the name keeps no Latin letter or digit before its extension: the last
    // part of the name sent, without a path's folders; each run of characters other than Latin letters, digits, '-', '_'
    // and '.' written as one '-'; no '-' or '.' at either end of the part before the extension; at most 200 characters.
    public virtual string GetFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = fileName.Split(_folderSeparators)[^1];
        var dot = name.LastIndexOf('.');
        var extension = dot < 0 ? string.Empty : $".{OtherCharacters().Replace(name[(dot + 1)..], "-")}";
        var stem = OtherCharacters().Replace(dot < 0 ? name : name[..dot], "-").Trim('-', '.');

        if (stem.Length > MaxFileNameLength - extension.Length)
        {
            stem = stem[..Math.Max(0, MaxFileNameLength - extension.Length)].Trim('-', '.');
        }

        return stem.Length == 0 ? null : stem + extension;
    }

    // A folder named after a store id or a SKU: Latin letters, digits, '-', '_' and a '.' inside the name stay; any other
    // character is written as '~' and its UTF-8 bytes in hex, '~' itself as ~7E. So no value leaves its folder ('/', '\',
    // '..'), and two values never share one.
    public virtual string GetFolderName(string value)
    {
        var builder = new StringBuilder(value.Length);
        var position = 0;
        Span<byte> utf8 = stackalloc byte[4];

        foreach (var rune in value.EnumerateRunes())
        {
            var inside = position > 0 && position + rune.Utf16SequenceLength < value.Length;
            position += rune.Utf16SequenceLength;

            if (IsKept(rune, inside))
            {
                builder.Append((char)rune.Value);
                continue;
            }

            foreach (var b in utf8[..rune.EncodeToUtf8(utf8)])
            {
                builder.Append('~').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    // A character a folder name keeps as it is: a Latin letter or digit, '-', '_', or a '.' inside the name.
    protected virtual bool IsKept(Rune rune, bool inside)
    {
        if (!rune.IsAscii)
        {
            return false;
        }

        var character = (char)rune.Value;

        return char.IsAsciiLetterOrDigit(character) || character is '-' or '_' || (character == '.' && inside);
    }

    [GeneratedRegex("[^A-Za-z0-9_.-]+")]
    private static partial Regex OtherCharacters();
}
