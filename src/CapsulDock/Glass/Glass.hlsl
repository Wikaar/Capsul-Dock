// «Жидкое стекло»: толстая пластина со скруглённым краем поверх обоев.
// На вход приходит кусок обоев под элементом. В середине стекло плоское, у края оно закругляется,
// поэтому картинка там сжимается и чуть расслаивается по цветам, а на ребре лежит блик.
// Собирается fxc: /T ps_3_0 /E main (см. CapsulDock.csproj).

sampler2D Backdrop : register(s0);

float2 Size : register(c0);     // размер элемента, точки
float Radius : register(c1);    // скругление угла
float Rim : register(c2);       // ширина закруглённого края
float Bend : register(c3);      // на сколько точек край сдвигает картинку
float Frost : register(c4);     // матовость: радиус размытия, точки
float4 Tint : register(c5);     // цвет стекла и его густота в a
float Glare : register(c6);     // сила блика
float2 Light : register(c7);    // откуда светит (единичный вектор, y вниз)

// расстояние до края скруглённого прямоугольника: внутри отрицательное
float Edge(float2 p)
{
    float2 q = abs(p) - (Size * 0.5 - Radius);
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - Radius;
}

float3 Look(float2 uv)
{
    return tex2Dlod(Backdrop, float4(saturate(uv), 0, 0)).rgb;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 p = (uv - 0.5) * Size;
    float d = Edge(p);

    // куда смотрит край в этом месте
    float2 n = float2(Edge(p + float2(0.5, 0)) - Edge(p - float2(0.5, 0)),
                      Edge(p + float2(0, 0.5)) - Edge(p - float2(0, 0.5)));
    n /= max(length(n), 0.001);

    // профиль четверти круга: 0 в плоской середине, 1 на самом ребре
    float slope = saturate(1 + d / Rim);
    float curve = 1 - sqrt(saturate(1 - slope * slope));

    float2 shift = -n * curve * Bend;
    float3 color = 0;
    // восемь точек по кругу; красный гнётся чуть слабее синего
    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float a = i * 0.7853982 + 0.39;
        float2 blur = float2(cos(a), sin(a)) * Frost * (i % 2 == 0 ? 1.0 : 0.55);
        color.r += Look(uv + (shift * 0.92 + blur) / Size).r;
        color.g += Look(uv + (shift + blur) / Size).g;
        color.b += Look(uv + (shift * 1.08 + blur) / Size).b;
    }
    color /= 8;

    color = lerp(color, Tint.rgb, Tint.a);

    // блик: тонкая линия по ребру со стороны света и слабее — с противоположной, как у настоящей линзы
    float facing = dot(n, Light);
    float lit = pow(saturate(facing), 2) + 0.45 * pow(saturate(-facing), 3) + 0.10;
    float ridge = saturate(1 - abs(d + 1.1) / 1.3);
    float glow = curve * saturate(facing) * 0.22;
    // чем выше, тем светлее: стекло освещено сверху
    float sheen = (1 - uv.y) * (1 - uv.y) * 0.05;
    color += Glare * (ridge * lit * 0.95 + glow + sheen);

    float alpha = saturate(0.5 - d);
    return float4(saturate(color) * alpha, alpha);
}
