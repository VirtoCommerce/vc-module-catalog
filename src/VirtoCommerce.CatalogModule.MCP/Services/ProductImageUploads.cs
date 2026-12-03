using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using ModelContextProtocol;
using VirtoCommerce.AssetsModule.Core.Assets;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CatalogModule.Data.MCP.ProductSetup;
using VirtoCommerce.CatalogModule.MCP.Models;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Exceptions;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// Product images, uploaded one by one before save_products links them: checked by their content and kept in the asset
// store under catalog/uploads/{store}/{sku}/{file name} (ProductImagePaths, by which save_products finds them).
public class ProductImageUploads(IBlobStorageProvider blobStorageProvider, AbstractValidator<CatalogProduct> productValidator, ProductImagePaths paths)
{
    private const int BytesPerKilobyte = 1024;
    private const int BytesPerMegabyte = BytesPerKilobyte * BytesPerKilobyte;

    // The largest image taken, decoded: 10 MB.
    public const int MaxImageMegabytes = 10;
    public const int MaxImageBytes = MaxImageMegabytes * BytesPerMegabyte;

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

    // A WebP file starts "RIFF", the file's size in 4 bytes, then "WEBP".
    private const int WebPMarkStart = 8;
    private const int WebPHeaderLength = 12;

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

    // The name a file is kept under (ProductImagePaths, which save_products cleans the names of its rows with too).
    public virtual string GetFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new McpException("file_name is required: the name to keep the image under, such as tee-black-front.jpg.");
        }

        return paths.GetFileName(fileName)
            ?? throw new McpException($"file_name '{fileName}' has no Latin letter or digit before its extension: a name keeps Latin letters, " +
                "digits, '-', '_' and '.', such as tee-black-front.jpg.");
    }

    public virtual string GetAssetPath(string storeId, string sku, string fileName)
    {
        return paths.GetAssetPath(storeId, sku, fileName);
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

        if (span.Length >= WebPHeaderLength && span.StartsWith("RIFF"u8) && span[WebPMarkStart..WebPHeaderLength].SequenceEqual("WEBP"u8))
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
            < BytesPerKilobyte => $"{bytes} bytes",
            < BytesPerMegabyte => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)BytesPerKilobyte:0.#} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)BytesPerMegabyte:0.#} MB"),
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
                $"The image has {bytes.Length:N0} bytes ({FormatSize(bytes.Length)}); upload_product_image takes at most {MaxImageBytes:N0} ({MaxImageMegabytes} MB)."));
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
}
