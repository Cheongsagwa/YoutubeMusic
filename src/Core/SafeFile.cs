namespace OneMusic.Core;

/// <summary>
/// 작은 설정 · 목록 파일 저장 — 옆에 다 쓴 뒤 이름만 바꾼다.
/// 바로 덮어쓰면 저장 도중 앱이나 PC 가 꺼졌을 때 파일이 반만 남아 로그인 · 오프라인 목록 등이 통째로 사라진다
/// </summary>
internal static class SafeFile
{
    public static void Write(string path, string text) => Write(path, System.Text.Encoding.UTF8.GetBytes(text));

    public static void Write(string path, byte[] bytes)
    {
        // 같은 파일을 동시에 저장해도 서로의 임시 파일을 건드리지 않게 이름을 따로
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(tmp, path, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}
