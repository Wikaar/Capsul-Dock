using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using CapsulDock.Services;

namespace CapsulDock.Glass;

/// <summary>Шейдер стекла (Glass.hlsl) как эффект WPF.</summary>
internal sealed class GlassEffect : ShaderEffect
{
    private static readonly PixelShader? Shader = Load();

    /// <summary>Шейдер собран в программу и видеокарта его тянет (программная отрисовка WPF ps_3_0 не умеет).</summary>
    public static bool Supported => Shader != null && !Broken && RenderCapability.Tier >> 16 >= 2 && RenderCapability.IsPixelShaderVersionSupported(3, 0);

    /// <summary>Драйвер отверг шейдер — до перезапуска больше не пробуем.</summary>
    public static bool Broken { get; private set; }

    public static event Action? SupportChanged;

    static GlassEffect()
    {
        PixelShader.InvalidPixelShaderEncountered += (_, _) =>
        {
            if (Broken) return;
            Broken = true;
            Log.Write("стекло: видеокарта не приняла шейдер, показан простой вид");
            SupportChanged?.Invoke();
        };
        RenderCapability.TierChanged += (_, _) => SupportChanged?.Invoke();
    }

    private static PixelShader? Load()
    {
        using Stream? code = Assembly.GetExecutingAssembly().GetManifestResourceStream("Capsul.Glass.ps");
        if (code == null) return null; // сборка без Windows SDK
        var shader = new PixelShader { ShaderRenderMode = ShaderRenderMode.HardwareOnly };
        shader.SetStreamSource(code);
        shader.Freeze();
        return shader;
    }

    public static readonly DependencyProperty BackdropProperty = RegisterPixelShaderSamplerProperty(nameof(Backdrop), typeof(GlassEffect), 0);
    public static readonly DependencyProperty SizeProperty = Constant(nameof(Size), new Point(1, 1), 0);
    public static readonly DependencyProperty RadiusProperty = Constant(nameof(Radius), 0.0, 1);
    public static readonly DependencyProperty RimProperty = Constant(nameof(Rim), 1.0, 2);
    public static readonly DependencyProperty BendProperty = Constant(nameof(Bend), 0.0, 3);
    public static readonly DependencyProperty FrostProperty = Constant(nameof(Frost), 0.0, 4);
    public static readonly DependencyProperty TintProperty = Constant(nameof(Tint), new Point4D(), 5);
    public static readonly DependencyProperty GlareProperty = Constant(nameof(Glare), 0.0, 6);
    public static readonly DependencyProperty LightProperty = Constant(nameof(Light), new Point(-0.55, -0.835), 7);

    private static DependencyProperty Constant<T>(string name, T value, int register) =>
        DependencyProperty.Register(name, typeof(T), typeof(GlassEffect), new UIPropertyMetadata(value, PixelShaderConstantCallback(register)));

    public Brush Backdrop { get => (Brush)GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public Point Size { get => (Point)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public double Rim { get => (double)GetValue(RimProperty); set => SetValue(RimProperty, value); }
    public double Bend { get => (double)GetValue(BendProperty); set => SetValue(BendProperty, value); }
    public double Frost { get => (double)GetValue(FrostProperty); set => SetValue(FrostProperty, value); }
    public Point4D Tint { get => (Point4D)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public double Glare { get => (double)GetValue(GlareProperty); set => SetValue(GlareProperty, value); }
    public Point Light { get => (Point)GetValue(LightProperty); set => SetValue(LightProperty, value); }

    public GlassEffect()
    {
        PixelShader = Shader;
        foreach (DependencyProperty p in new[] { BackdropProperty, SizeProperty, RadiusProperty, RimProperty, BendProperty, FrostProperty, TintProperty, GlareProperty, LightProperty })
            UpdateShaderValue(p);
    }
}
