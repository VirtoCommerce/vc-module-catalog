using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentValidation;
using ModelContextProtocol;
using VirtoCommerce.AssetsModule.Core.Assets;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Exceptions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Product images, uploaded one by one before save_products links them: checked by their content and kept in the asset
// store under catalog/uploads/{store}/{sku}/{file name}. save_products finds a file by the same names, so the naming lives
// here once.
public partial class ProductImageUploads(IBlobStorageProvider blobStorageProvider, AbstractValidator<CatalogProduct> productValidator)
{
    public const string UploadsFolder = "catalog/uploads";

    // The largest image taken, decoded: 10 MB.
    public const int MaxImageBytes = 10 * 1024 * 1024;

    // The longest file name kept.
    public const int MaxFileNameLength = 200;

    public const string Jpeg = "JPEG";
    public const string Png = "PNG";
    public const string Gif = "GIF";
    public const string WebP = "WebP";

    // The file name extensions each type may carry.
    private static readonly Dictionary<string, string[]> _extensions = new()
    {
        [Jpeg] = ["jpg", "jpeg"],
        [Png] = ["png"],
        [Gif] = ["gif"],
        [WebP] = ["webp"],
    };

    private static readonly byte[] _jpegStart = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] _pngStart = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    // Checks the image and keeps it. A file of the same name is replaced; with the same content it is left as it is.
    public virtual async Task<ProductImageUpload> UploadAsync(string storeId, string sku, string fileName, byte[] image)
    {
        await ValidateSkuAsync(sku);

        var name = GetFileName(fileName);
        EnsureImage(image);
        var type = GetCheckedType(image, name);
        var path = GetAssetPath(storeId, sku, name);

        var upload = AbstractTypeFactory<ProductImageUpload>.TryCreateInstance();
        upload.StoreId = storeId;
        upload.Sku = sku;
        upload.FileName = name;
        upload.AssetPath = path;
        upload.Type = type;
        upload.SizeBytes = image.Length;
        upload.Outcome = await SaveAsync(path, image);

        return upload;
    }

    // The name a file is kept under: the last part of the name sent, without a path's folders; each run of characters other
    // than Latin letters, digits, '-', '_' and '.' written as one '-'; no '-' or '.' at either end of the part before the
    // extension; at most 200 characters. save_products cleans the names its rows give the same way.
    public virtual string GetFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new McpException("file_name is required: the name to keep the image under, such as tee-black-front.jpg.");
        }

        var name = fileName.Split('/', '\\')[^1];
        var dot = name.LastIndexOf('.');
        var extension = dot < 0 ? string.Empty : $".{OtherCharacters().Replace(name[(dot + 1)..], "-")}";
        var stem = OtherCharacters().Replace(dot < 0 ? name : name[..dot], "-").Trim('-', '.');

        if (stem.Length > MaxFileNameLength - extension.Length)
        {
            stem = stem[..Math.Max(0, MaxFileNameLength - extension.Length)].Trim('-', '.');
        }

        if (stem.Length == 0)
        {
            throw new McpException($"file_name '{fileName}' has no Latin letter or digit before its extension: a name keeps Latin letters, " +
                "digits, '-', '_' and '.', such as tee-black-front.jpg.");
        }

        return stem + extension;
    }

    // The asset store path of an uploaded image.
    public virtual string GetAssetPath(string storeId, string sku, string fileName)
    {
        return $"{UploadsFolder}/{GetFolderName(storeId)}/{GetFolderName(sku)}/{fileName}";
    }

    // A folder named after a store id or a SKU, the same for the upload and for save_products, which finds the file: Latin
    // letters, digits, '-', '_' and a '.' inside the name stay; any other character is written as '~' and its UTF-8 bytes
    // in hex, '~' itself as ~7E. So no value leaves its folder ('/', '\', '..'), and two values never share one.
    public virtual string GetFolderName(string value)
    {
        var builder = new StringBuilder(value.Length);
        var position = 0;
        Span<byte> utf8 = stackalloc byte[4];

        foreach (var rune in value.EnumerateRunes())
        {
            var inside = position > 0 && position + rune.Utf16SequenceLength < value.Length;
            position += rune.Utf16SequenceLength;

            if (rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || rune.Value is '-' or '_' || (rune.Value == '.' && inside)))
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

    // JPEG, PNG, GIF or WebP by the file's first bytes; null for any other content.
    public virtual string GetImageType(byte[] bytes)
    {
        var span = bytes.AsSpan();

        if (span.StartsWith(_jpegStart))
        {
            return Jpeg;
        }

        if (span.StartsWith(_pngStart))
        {
            return Png;
        }

        if (span.StartsWith("GIF87a"u8) || span.StartsWith("GIF89a"u8))
        {
            return Gif;
        }

        if (span.Length >= 12 && span.StartsWith("RIFF"u8) && span[8..12].SequenceEqual("WEBP"u8))
        {
            return WebP;
        }

        return null;
    }

    // 12 bytes, 245.5 KB, 3.2 MB.
    public static string FormatSize(long bytes)
    {
        return bytes switch
        {
            1 => "1 byte",
            < 1024 => $"{bytes} bytes",
            < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
        };
    }

    // A SKU a product may have, by the check a product's save runs: an image of any other SKU could never be linked.
    protected virtual async Task ValidateSkuAsync(string sku)
    {
        if (string.IsNullOrWhiteSpace(sku))
        {
            throw new McpException("sku is required: the SKU of the product or variation the image is for.");
        }

        var product = AbstractTypeFactory<CatalogProduct>.TryCreateInstance();
        product.Code = sku;

        var result = await productValidator.ValidateAsync(product);
        var errors = result.Errors.Where(x => x.PropertyName == nameof(CatalogProduct.Code)).Select(x => x.ErrorMessage).ToList();

        if (errors.Count > 0)
        {
            throw new McpException($"SKU '{sku}' is not one a product may have: {string.Join(" ", errors)}");
        }
    }

    // The tool's argument arrives decoded: the SDK reads a byte[] argument from base64.
    protected virtual void EnsureImage(byte[] image)
    {
        if (image == null || image.Length == 0)
        {
            throw new McpException("image is empty: send the image's bytes in base64 as image, or its local path as image_file with the " +
                "client's hook (Catalog's README).");
        }
    }

    // The image's type by its first bytes, which its name's extension must match. SVG is never taken: it can carry scripts.
    protected virtual string GetCheckedType(byte[] bytes, string name)
    {
        if (bytes.Length > MaxImageBytes)
        {
            throw new McpException(string.Create(CultureInfo.InvariantCulture,
                $"The image has {bytes.Length:N0} bytes ({FormatSize(bytes.Length)}); upload_product_image takes at most {MaxImageBytes:N0} (10 MB)."));
        }

        var extension = Path.GetExtension(name).TrimStart('.');

        if (extension.EqualsIgnoreCase("svg"))
        {
            throw new McpException("SVG images are not taken: an SVG file can carry scripts. Send the image as PNG or WebP.");
        }

        var type = GetImageType(bytes)
            ?? throw new McpException($"'{name}' is not a JPEG, PNG, GIF or WebP image by its first bytes; only these types are taken.");

        if (!_extensions[type].ContainsIgnoreCase(extension))
        {
            throw new McpException($"'{name}' holds a {type} image by its first bytes: name it .{string.Join(" or .", _extensions[type])}.");
        }

        return type;
    }

    // added or replaced; unchanged when a file of the same name has the same content.
    protected virtual async Task<string> SaveAsync(string path, byte[] bytes)
    {
        var existing = await blobStorageProvider.GetBlobInfoAsync(path);

        if (existing != null && existing.Size == bytes.Length && await HasContentAsync(path, bytes))
        {
            return ProductImageUploadOutcomes.Unchanged;
        }

        try
        {
            await using var stream = await blobStorageProvider.OpenWriteAsync(path);
            await stream.WriteAsync(bytes);
        }
        catch (PlatformException ex)
        {
            // The platform's lists of file extensions (IFileExtensionService), which the asset store checks on write.
            throw new McpException($"The asset store refused the file: {ex.Message}", ex);
        }

        return existing == null ? ProductImageUploadOutcomes.Added : ProductImageUploadOutcomes.Replaced;
    }

    protected virtual async Task<bool> HasContentAsync(string path, byte[] bytes)
    {
        await using var stream = await blobStorageProvider.OpenReadAsync(path);
        using var content = new MemoryStream();
        await stream.CopyToAsync(content);

        return content.ToArray().AsSpan().SequenceEqual(bytes);
    }

    [GeneratedRegex("[^A-Za-z0-9_.-]+")]
    private static partial Regex OtherCharacters();
}
