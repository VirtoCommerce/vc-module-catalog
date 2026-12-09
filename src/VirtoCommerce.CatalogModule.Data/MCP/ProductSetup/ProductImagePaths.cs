using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;

// The upload and the product save, which links the image, must find the file by the same names.
public partial class ProductImagePaths
{
    public const string UploadsFolder = "catalog/uploads";

    public const int MaxFileNameLength = 200;

    private static readonly char[] _folderSeparators = ['/', '\\'];

    public virtual string GetAssetPath(string storeId, string sku, string fileName)
    {
        return $"{UploadsFolder}/{GetFolderName(storeId)}/{GetFolderName(sku)}/{fileName}";
    }

    // Null when the name keeps no Latin letter or digit before its extension.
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

    // Every other character, '~' too, is written as '~' and its UTF-8 bytes in hex, so no value leaves its folder ('/',
    // '\', '..') and two values never share one.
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
