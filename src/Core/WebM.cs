namespace OneMusic.Core;

/// <summary>YouTube 의 Opus 오디오(itag 774 · 251)를 담는 WebM. 여는 건 Windows 기본 재생기가 하고, 여기선 알아보기만 한다</summary>
internal static class WebM
{
    /// <summary>파일 첫 4바이트(EBML 표시)로 구분 — 주소가 없는 캐시 · 오프라인 파일도 알아본다</summary>
    public static bool Is(ReadOnlySpan<byte> head) => head.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]);

    /// <summary>
    /// 첫 조각만으로 재생을 시작해도 되나 — 트랙 정보와 탐색 색인(Cues)이 첫 소리 묶음(Cluster) 앞에 다 있을 때만.
    /// 색인이 뒤에 있으면 재생기가 파일 끝까지 기다리므로 다 받고 연다
    /// </summary>
    public static bool PrefixReady(byte[] bytes, int length)
    {
        if (!Is(bytes.AsSpan(0, length))) return false;
        bool tracks = false, cues = false;
        var pos = 0;
        while (Number(bytes, length, ref pos, true, out var id) && Number(bytes, length, ref pos, false, out var size))
        {
            if (id == 0x18538067) continue; // Segment: 안으로 들어간다
            if (id == 0x1F43B675) return tracks && cues; // Cluster
            if (size > length - pos) return false;
            tracks |= id == 0x1654AE6B;
            cues |= id == 0x1C53BB6B;
            pos += (int)size;
        }
        return false;
    }

    /// <summary>EBML 가변 길이 숫자 — ID 는 길이 표시 비트까지 값이고, 크기는 그 비트를 뺀다</summary>
    private static bool Number(byte[] bytes, int length, ref int pos, bool id, out long value)
    {
        value = 0;
        if (pos >= length || bytes[pos] == 0) return false;
        var count = System.Numerics.BitOperations.LeadingZeroCount((uint)bytes[pos]) - 23;
        if (count > length - pos) return false;
        value = id ? bytes[pos] : bytes[pos] & (0xFF >> count);
        for (var i = 1; i < count; i++) value = value << 8 | bytes[pos + i];
        pos += count;
        return true;
    }
}
