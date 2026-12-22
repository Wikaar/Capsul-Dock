// Фильтр ролика ядра-мозга: чёрный фон становится прозрачным (прозрачность = самый яркий канал),
// Tint — перекраска в красный при сбое, Whiten — уход в белое при «слушаю», Gain — общая яркость.
// Компилируется при сборке (fxc, ps_2_0) в Capsul.BrainVideo.ps — см. CapsulDock.csproj.
sampler2D input : register(s0);
float Tint : register(c0);
float Gain : register(c1);
float Whiten : register(c2);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);
    float3 rgb = c.rgb;
    float lum = dot(rgb, float3(0.3, 0.59, 0.11));
    rgb = lerp(rgb, saturate(lum * float3(1.6, 0.35, 0.45)), Tint);
    rgb = lerp(rgb, saturate(float3(lum, lum, lum) * 1.7), Whiten);
    rgb = saturate(rgb * Gain);
    float a = max(rgb.r, max(rgb.g, rgb.b));
    // порог — по исходной яркости: усиление и белое сияние не должны проявлять шум чёрного фона.
    // К краям кадра картинка сходит на нет, иначе вокруг мозга виден прямоугольник ролика.
    float2 d = uv * 2 - 1;
    float k = saturate(max(c.r, max(c.g, c.b)) * 20 - 0.6) * saturate((1 - dot(d, d)) * 6);
    return float4(rgb * k, a * k);
}
