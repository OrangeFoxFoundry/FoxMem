using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace FoxMem.ModelManagement;

internal static class ModelTransfer
{
    internal static async Task FetchAsync(HttpClient client, ModelDownload model, string path, CancellationToken ct)
    {
        var file = new FileInfo(path);
        var offset = file.Exists ? file.Length : 0;
        if (offset < model.Bytes)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
            if (offset > 0)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                offset = 0;
            }
            else if (response.StatusCode != HttpStatusCode.PartialContent ||
                response.Content.Headers.ContentRange?.From != offset ||
                response.Content.Headers.ContentRange.Length != model.Bytes)
            {
                throw new InvalidDataException("Unexpected download range. Cancel and restart the download.");
            }

            await using var input = await response.Content.ReadAsStreamAsync(ct);
            var mode = offset == 0 ? FileMode.Create : FileMode.Append;
            await using var output = new FileStream(path, mode, FileAccess.Write, FileShare.Read, 81920, true);
            var buffer = new byte[81920];
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromMinutes(2));
                var count = await input.ReadAsync(buffer, idle.Token);
                if (count == 0)
                {
                    break;
                }

                if (output.Position + count > model.Bytes)
                {
                    throw new InvalidDataException("The download exceeds its published size.");
                }

                await output.WriteAsync(buffer.AsMemory(0, count), ct);
            }
        }

        await using var source = File.OpenRead(path);
        if (source.Length != model.Bytes)
        {
            throw new IOException("Incomplete download.");
        }

        var hash = await SHA256.HashDataAsync(source, ct);
        if (!hash.AsSpan().SequenceEqual(Convert.FromHexString(model.Sha256)))
        {
            throw new InvalidDataException("Checksum mismatch. Cancel and restart the download.");
        }

        ModelLibrary.CheckFile(path);
    }
}
