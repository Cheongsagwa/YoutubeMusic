namespace OneMusic.Core;

internal static class WaveProfile
{
    // 3개의 진행파와 느린 진폭 변화. 폭을 바꿔도 기존 지점의 위상은 유지한다.
    internal static float Crest(float x, double time, int layer)
    {
        double a = x * (0.044 + layer * 0.016) - time * (2.3 + layer * 0.57) + 2.1 * layer;
        double b = x * 0.019 - time * 0.83 + layer;
        double s = 0.5 + 0.5 * Math.Sin(a + 0.72 * Math.Sin(b));
        return (float)((0.14 + 0.86 * s * s) * (0.72 + 0.28 * Math.Cos(b + time * 0.18)));
    }

}
