using Microsoft.Graphics.Canvas.Effects;

namespace OneMusic.UI;

/// <summary>
/// 진한 유리 — 뒤 내용을 크게 흐리고(가우시안) 채도를 올린 뒤 색을 한 겹 덮는다.
/// CSS 의 <c>backdrop-filter: blur(..) saturate(1.4)</c> + 반투명 배경과 같은 순서 (pear 메뉴: blur 24 · saturate 1.4).
/// 윈도우 기본 AcrylicBrush 는 블러 세기를 못 바꾸고, 창이 뒤로 가면 불투명해지며 회색 막이 끼어서 직접 그린다
/// </summary>
public sealed class BlurBrush : XamlCompositionBrushBase
{
    private static CompositionEffectFactory? _factory, _maskedFactory;
    private static Compositor? _factoryOwner;

    public float Blur { get; init; } = 30;
    public Color Tint { get; init; } = Theme.GlassTint;
    /// <summary>모양을 그림(Shape)으로 오려 낸다 — CornerRadius 로 자르면 작은 버튼의 가장자리가 계단져 보인다</summary>
    public bool Masked { get; init; }
    private CompositionSurfaceBrush? _shape;

    internal void Shape(CompositionSurfaceBrush shape)
    {
        var old = _shape;
        _shape = shape;
        if (Masked && CompositionBrush is CompositionEffectBrush brush) brush.SetSourceParameter("shape", shape);
        old?.Dispose();
    }

    /// <summary>CSS saturate(1.4) 행렬 (밝기 가중치 0.213 · 0.715 · 0.072)</summary>
    private static Matrix5x4 Saturate(float s) => new()
    {
        M11 = 0.213f + 0.787f * s, M21 = 0.715f - 0.715f * s, M31 = 0.072f - 0.072f * s,
        M12 = 0.213f - 0.213f * s, M22 = 0.715f + 0.285f * s, M32 = 0.072f - 0.072f * s,
        M13 = 0.213f - 0.213f * s, M23 = 0.715f - 0.715f * s, M33 = 0.072f + 0.928f * s,
        M44 = 1,
    };

    protected override void OnConnected()
    {
        if (CompositionBrush != null) return;
        var c = CompositionTarget.GetCompositorForCurrentThread();
        if (_factoryOwner != c)
        {
            _factory = _maskedFactory = null;
            _factoryOwner = c;
        }
        if ((Masked ? _maskedFactory : _factory) == null)
        {
            var graph = new CompositeEffect
            {
                Mode = Microsoft.Graphics.Canvas.CanvasComposite.SourceOver,
                Sources =
                {
                    new ColorMatrixEffect
                    {
                        ColorMatrix = Saturate(1.4f),
                        ClampOutput = true,
                        Source = new GaussianBlurEffect
                        {
                            Name = "Blur",
                            BlurAmount = 30,
                            BorderMode = EffectBorderMode.Hard,
                            Optimization = EffectOptimization.Balanced,
                            Source = new CompositionEffectSourceParameter("backdrop"),
                        },
                    },
                    new ColorSourceEffect { Name = "Tint", Color = Theme.GlassTint },
                },
            };
            string[] animated = ["Blur.BlurAmount", "Tint.Color"];
            if (Masked)
                _maskedFactory = c.CreateEffectFactory(new CompositeEffect
                {
                    Mode = Microsoft.Graphics.Canvas.CanvasComposite.DestinationIn,
                    Sources = { graph, new CompositionEffectSourceParameter("shape") },
                }, animated);
            else _factory = c.CreateEffectFactory(graph, animated);
        }
        var brush = (Masked ? _maskedFactory : _factory)!.CreateBrush();
        if (_shape != null) brush.SetSourceParameter("shape", _shape);
        brush.SetSourceParameter("backdrop", c.CreateBackdropBrush());
        brush.Properties.InsertScalar("Blur.BlurAmount", Blur);
        brush.Properties.InsertColor("Tint.Color", Tint);
        CompositionBrush = brush;
    }

    protected override void OnDisconnected()
    {
        CompositionBrush?.Dispose();
        CompositionBrush = null;
    }
}
