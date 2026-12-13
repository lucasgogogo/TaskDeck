using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace TaskDeck;

// 只往临时文件里写。服务器的下载地址可能过期，每次续传都从原始地址请求。
// 只有长度和发布方的 SHA-256 都对，调用方才可以解压或把临时文件改名。
static class WhisperTransfer
{
    public static async Task ReceiveAsync(HttpClient http, string url, string part, long size, string sha256,
        string label, Action<string> progress, CancellationToken cancel, bool offline = false)
    {
        if (size <= 0 || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("发布页没有提供有效的文件大小或校验值。");
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        long saved = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (offline && saved != size) throw new IOException("本地模型文件不完整。");
        if (saved > size) { File.Delete(part); saved = 0; }
        if (saved < size)
        {
            progress(saved > 0 ? $"正在继续下载{label}（{saved * 100 / size}%）" : $"正在连接，准备下载{label}…");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var token = timeout.Token;
            void ResetTimer() => timeout.CancelAfter(TimeSpan.FromSeconds(90));
            ResetTimer();
            async Task<HttpResponseMessage> Get(long start)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (start > 0) request.Headers.Range = new RangeHeaderValue(start, null);
                return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            }
            var reply = await Get(saved);
            if (saved > 0 && reply.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                reply.Dispose();
                reply = await Get(0);
            }
            using var response = reply;
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            var range = headers.ContentRange;
            bool partial = response.StatusCode == HttpStatusCode.PartialContent;
            if (partial ? range == null || range.Unit != "bytes" || range.From != saved || range.Length != size || range.To != size - 1
                        : response.StatusCode != HttpStatusCode.OK || range != null)
                throw new InvalidDataException("服务器返回的续传位置不对，已保留进度。");
            if (headers.ContentLength is long count && count != size - (partial ? saved : 0))
                throw new InvalidDataException("服务器返回的文件大小不对，已保留进度。");

            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 65536, true);
            if (output.Length != saved) throw new IOException("下载文件被改动，请重试。");
            // 不支持 Range 就从头覆盖，不截短文件。即使旧前缀损坏也能利用这次完整响应修复。
            long received = partial ? saved : 0;
            output.Position = received;
            var buffer = new byte[256 * 1024];
            long lastPercent = -1;
            int n;
            while ((n = await input.ReadAsync(buffer, token)) > 0)
            {
                ResetTimer();
                if (received + n > size) throw new InvalidDataException("收到的数据比预期多，请重试。");
                await output.WriteAsync(buffer.AsMemory(0, n), token);
                received += n;
                var percent = Math.Min(99, received * 100 / size);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress(received < saved ? $"服务器不支持续传，正在重新接收{label}（{percent}%）"
                                              : $"正在下载{label}（{percent}%）");
                }
            }
            if (received != size) throw new IOException("连接中断，已保留进度。");
        }

        progress($"正在校验{label}…");
        await using var file = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, true);
        string digest = Convert.ToHexString(await SHA256.HashDataAsync(file, cancel));
        if (file.Length != size || !digest.Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            file.Close();
            File.Delete(part);
            throw new InvalidDataException($"{label}校验失败，已丢弃损坏的临时文件。请重新下载。");
        }
    }
}
