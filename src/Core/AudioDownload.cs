using System.Net;
using System.Net.Http.Headers;

namespace OneMusic.Core;

/// <summary>첫 응답의 헤더로 전체 크기를 알아낸 뒤, 동시에 최대 6곳에서 최종 버퍼에 직접 쓴다.</summary>
internal static class AudioDownload
{
    private const int Chunk = 2 << 20;

    public static async Task<byte[]> Read(HttpClient http, string url, string? agent, CancellationToken ct = default) =>
        await (await Receive(http, url, agent, ct, null)).Bytes();

    public static async Task<AudioFile> Receive(HttpClient http, string url, string? agent, CancellationToken ct,
        Action<ProgressiveBuffer>? onReady)
    {
        // Windows MediaSource가 MP4를 열면서 첫 262144바이트를 요청한다.
        int initial = onReady == null ? Chunk : 256 * 1024;
        using var firstTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        firstTimeout.CancelAfter(http.Timeout);
        using var first = await Open(http, url, agent, 0, initial - 1, firstTimeout.Token).ConfigureAwait(false);
        var headers = first.Content.Headers;
        if (first.StatusCode == HttpStatusCode.OK && headers.ContentLength == null)
        {
            var input = await first.Content.ReadAsStreamAsync(firstTimeout.Token).ConfigureAwait(false);
            return await AudioFile.ReceiveUnknown(input, firstTimeout.Token).ConfigureAwait(false);
        }

        // 일부 서버는 Range를 무시하고 처음부터 파일 전체(200)를 준다.
        var partial = first.StatusCode == HttpStatusCode.PartialContent;
        var length = partial ? headers.ContentRange?.Length : headers.ContentLength;
        if (length is not > 0 || length > Array.MaxLength) throw new InvalidDataException("오디오 전체 크기 이상");
        var total = (int)length;
        var firstSize = partial ? Math.Min(initial, total) : total;
        if (partial && headers.ContentRange?.To is long last && last >= 0 && last < firstSize)
            firstSize = (int)last + 1;
        Check(first, 0, firstSize, total);
        var bytes = new AudioFile(total);
        if (firstSize == total)
        {
            await Fill(first, bytes, 0, total, firstTimeout.Token).ConfigureAwait(false);
            return bytes;
        }

        // 분할 MP4는 Windows가 열면서 마지막 256 KiB 정렬 구간도 읽는다.
        // 앞뒤를 별도 요청으로 먼저 받고 중간 조각은 겹치지 않게 나눈다.
        var offsets = new List<int> { 0, firstSize };
        int tail = onReady == null ? total : Math.Max(firstSize, (total - 1) / initial * initial);
        if (onReady != null && tail - firstSize > 512 * 1024) offsets.Add(firstSize + 512 * 1024);
        while (tail - offsets[^1] > Chunk) offsets.Add(offsets[^1] + Chunk);
        if (tail > offsets[^1] && tail < total) offsets.Add(tail);
        offsets.Add(total);
        var count = offsets.Count - 1;
        var buffer = onReady == null ? null : new ProgressiveBuffer(bytes, offsets.ToArray());
        var options = new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, count), options, async (index, token) =>
        {
            if (index == 0)
            {
                using var stop = token.Register(firstTimeout.Cancel);
                var prefix = bytes.Memory ?? new byte[firstSize];
                await Fill(first, new AudioFile(prefix), 0, firstSize, firstTimeout.Token);
                bool ready = buffer != null && (Mp4Fix.PreparePrefix(prefix, firstSize) || WebM.PrefixReady(prefix, firstSize));
                if (bytes.Handle != null) await RandomAccess.WriteAsync(bytes.Handle, prefix, 0, token);
                if (ready && buffer != null)
                {
                    buffer.Publish(0);
                    onReady!(buffer);
                }
                return;
            }
            if (buffer != null) index = buffer.TakeNext();
            var offset = offsets[index];
            var size = offsets[index + 1] - offset;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(http.Timeout);
                    using var part = await Open(http, url, agent, offset, offset + size - 1, timeout.Token);
                    Check(part, offset, size, total);
                    await Fill(part, bytes, offset, size, timeout.Token);
                    buffer?.Publish(index);
                    return;
                }
                catch (Exception e) when (attempt < 2 && !token.IsCancellationRequested
                    && e is HttpRequestException or IOException or OperationCanceledException)
                {
                    await Task.Delay(300 * (attempt + 1), token);
                }
            }
        }).ConfigureAwait(false);
        return bytes;
    }

    private static async Task<HttpResponseMessage> Open(HttpClient http, string url, string? agent,
        int from, int to, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(from, to);
        if (agent != null) request.Headers.TryAddWithoutValidation("User-Agent", agent);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        using (response) return response.EnsureSuccessStatusCode();
    }

    private static void Check(HttpResponseMessage response, int offset, int size, int total)
    {
        var headers = response.Content.Headers;
        if (headers.ContentLength is long n && n != size) throw new InvalidDataException("오디오 조각 크기 이상");
        if (response.StatusCode == HttpStatusCode.OK && offset == 0 && size == total) return;
        var range = headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
            range.From != offset || range.To != offset + size - 1 || range.Length != total)
            throw new InvalidDataException("오디오 조각 위치 이상");
    }

    private static async Task Fill(HttpResponseMessage part, AudioFile file, int offset, int size, CancellationToken ct)
    {
        var stream = await part.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await file.Fill(stream, offset, size, ct).ConfigureAwait(false);
        if (part.Content.Headers.ContentLength == null && await stream.ReadAsync(new byte[1], ct).ConfigureAwait(false) != 0)
            throw new InvalidDataException("오디오 조각 데이터 초과");
    }
}
