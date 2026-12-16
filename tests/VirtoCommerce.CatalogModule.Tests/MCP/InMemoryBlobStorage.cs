using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using VirtoCommerce.AssetsModule.Core.Assets;
using VirtoCommerce.Platform.Core.Exceptions;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The asset store of the tests: files by their relative URL, and every write logged. Like the platform's providers, it
// refuses to write a file of an extension the platform's lists refuse (RefusedExtensions here).
public class InMemoryBlobStorage : IBlobStorageProvider
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public List<string> Writes { get; } = [];

    public HashSet<string> RefusedExtensions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<BlobInfo> GetBlobInfoAsync(string blobUrl)
    {
        var info = Files.TryGetValue(blobUrl, out var bytes)
            ? new BlobInfo { Url = blobUrl, RelativeUrl = blobUrl, Name = Path.GetFileName(blobUrl), Size = bytes.Length }
            : null;

        return Task.FromResult(info);
    }

    public Stream OpenRead(string blobUrl)
    {
        return new MemoryStream(Files[blobUrl], writable: false);
    }

    public Task<Stream> OpenReadAsync(string blobUrl)
    {
        return Task.FromResult(OpenRead(blobUrl));
    }

    public Stream OpenWrite(string blobUrl)
    {
        return OpenWriteAsync(blobUrl).GetAwaiter().GetResult();
    }

    public Task<Stream> OpenWriteAsync(string blobUrl)
    {
        var extension = Path.GetExtension(blobUrl);

        if (RefusedExtensions.Contains(extension))
        {
            throw new PlatformException($"File extension {extension} is not allowed. Please contact administrator.");
        }

        Writes.Add(blobUrl);

        return Task.FromResult<Stream>(new WriteStream(bytes => Files[blobUrl] = bytes));
    }

    public Task<BlobEntrySearchResult> SearchAsync(string folderUrl, string keyword)
    {
        throw new NotSupportedException();
    }

    public Task CreateFolderAsync(BlobFolder folder)
    {
        throw new NotSupportedException();
    }

    public Task RemoveAsync(string[] urls)
    {
        throw new NotSupportedException();
    }

    public void Move(string srcUrl, string destUrl)
    {
        throw new NotSupportedException();
    }

    public Task MoveAsyncPublic(string srcUrl, string destUrl)
    {
        throw new NotSupportedException();
    }

    public void Copy(string srcUrl, string destUrl)
    {
        throw new NotSupportedException();
    }

    public Task CopyAsync(string srcUrl, string destUrl)
    {
        throw new NotSupportedException();
    }

    // Keeps what was written when it is closed, as a file is complete only then.
    private sealed class WriteStream(Action<byte[]> keep) : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                keep(ToArray());
            }

            base.Dispose(disposing);
        }
    }
}
