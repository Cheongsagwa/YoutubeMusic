namespace OneMusic.Core;

internal static class WaveProfile
{
    // 3개의 진행파와 느린 진폭 변화. 폭을 바꿔도 기존 지점의 위상은 유지한다.
    internal static float Crest(float x, double time, int layer)
    {
        double a = x * (0.044 + layer * 0.016) - time * (2.3 + layer * 0.57) + 2.1 * layer;
        double b = x * 0.019 - time * 0.83 + layer;
        double s = 0.5 + 0.5 * Math.Sin(a + 0.72 * Math.Sin(b));
        // 골을 제곱하면 낮은 구간이 길어져 세 겹이 동시에 평평해 보인다.
        return (float)((0.12 + 0.88 * s) * (0.80 + 0.20 * Math.Cos(b + time * 0.18)));
    }

    // 나중에 덧그리는 진행선의 윗변부터 높이를 계산한다.
    internal static float Height(float x, double time, int layer, float halfStroke, float peak)
        => halfStroke + (peak * (1 - layer * 0.19f) - halfStroke) * Crest(x, time, layer);

    // Exact damped oscillator step, independent of the display refresh rate.
    internal static float Spring(float value, ref float velocity, float target, float dt)
    {
        float x = value - target;
        float decay = MathF.Exp(-21 * dt);
        var (sin, cos) = MathF.SinCos(25 * dt);
        float b = (velocity + 21 * x) / 25;
        float delta = decay * (x * cos + b * sin);
        velocity = 25 * decay * (b * cos - x * sin) - 21 * delta;
        if (MathF.Abs(delta) < 0.001f && MathF.Abs(velocity) < 0.03f)
        {
            velocity = 0;
            return target;
        }
        return target + delta;
    }
}
