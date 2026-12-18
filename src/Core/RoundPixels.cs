namespace OneMusic.Core;

// 물리 픽셀의 중심에서 실제 원호까지의 거리를 사용한다.
// 중심부는 불투명하게 유지하고 가장자리만 약 한 픽셀에 걸쳐 섞는다.
internal static class RoundPixels
{
    internal static byte[] Capsule(int width, int height, Color color, double stroke = 0)
    {
        var pixels = new byte[checked(width * height * 4)];
        double r = Math.Min(width, height) / 2.0;
        for (int y = 0; y < (height + 1) / 2; y++)
        {
            double dy = Math.Max(0, r - y - 0.5);
            for (int x = 0; x < (width + 1) / 2; x++)
            {
                double dx = Math.Max(0, r - x - 0.5);
                double inside = r - Math.Sqrt(dx * dx + dy * dy);
                double opacity = Coverage(inside);
                if (stroke > 0) opacity -= Coverage(inside - stroke);
                int a = (int)Math.Round(color.A * opacity);
                if (a == 0) continue;
                int i = (y * width + x) * 4;
                pixels[i] = (byte)((color.B * a + 127) / 255);
                pixels[i + 1] = (byte)((color.G * a + 127) / 255);
                pixels[i + 2] = (byte)((color.R * a + 127) / 255);
                pixels[i + 3] = (byte)a;
                pixels.AsSpan(i, 4).CopyTo(pixels.AsSpan((y * width + width - 1 - x) * 4));
            }
            pixels.AsSpan(y * width * 4, width * 4).CopyTo(pixels.AsSpan((height - y - 1) * width * 4));
        }
        return pixels;
    }

    private static double Coverage(double inside) => Math.Clamp(0.5 + inside / 1.35, 0, 1);
}
