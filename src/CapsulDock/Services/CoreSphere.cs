using System;
using System.Collections.Generic;

namespace CapsulDock.Services;

/// <summary>
/// Сетка нейроядра — шар из почти одинаковых треугольников: грани икосаэдра разбиты на части
/// и вытянуты на сферу радиуса 1. Чистая геометрия без WPF, считается один раз.
/// </summary>
public sealed class CoreSphere
{
    public (double X, double Y, double Z)[] Points { get; }
    public (int A, int B)[] Edges { get; }

    private CoreSphere((double, double, double)[] points, (int, int)[] edges)
    {
        Points = points;
        Edges = edges;
    }

    /// <summary>Каждое ребро икосаэдра делится на <paramref name="parts"/>: 10·n²+2 точек и 30·n² линий.</summary>
    public static CoreSphere Build(int parts)
    {
        if (parts < 1) throw new ArgumentOutOfRangeException(nameof(parts));
        double t = (1 + Math.Sqrt(5)) / 2;
        (double X, double Y, double Z)[] v =
        {
            (-1, t, 0), (1, t, 0), (-1, -t, 0), (1, -t, 0),
            (0, -1, t), (0, 1, t), (0, -1, -t), (0, 1, -t),
            (t, 0, -1), (t, 0, 1), (-t, 0, -1), (-t, 0, 1),
        };
        (int A, int B, int C)[] faces =
        {
            (0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11),
            (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8),
            (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9),
            (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1),
        };

        var points = new List<(double, double, double)>();
        var index = new Dictionary<(long, long, long), int>(); // общие рёбра граней дают одни и те же точки
        var edges = new HashSet<(int, int)>();

        foreach ((int a, int b, int c) in faces)
        {
            int At(int i, int j)
            {
                double wb = (double)i / parts, wc = (double)j / parts, wa = 1 - wb - wc;
                double x = v[a].X * wa + v[b].X * wb + v[c].X * wc;
                double y = v[a].Y * wa + v[b].Y * wb + v[c].Y * wc;
                double z = v[a].Z * wa + v[b].Z * wb + v[c].Z * wc;
                double len = Math.Sqrt(x * x + y * y + z * z);
                (x, y, z) = (x / len, y / len, z / len);
                var key = ((long)Math.Round(x * 1e6), (long)Math.Round(y * 1e6), (long)Math.Round(z * 1e6));
                if (index.TryGetValue(key, out int known)) return known;
                points.Add((x, y, z));
                return index[key] = points.Count - 1;
            }

            for (int i = 0; i < parts; i++)
                for (int j = 0; j < parts - i; j++)
                {
                    int p = At(i, j), q = At(i + 1, j), r = At(i, j + 1);
                    edges.Add((Math.Min(p, q), Math.Max(p, q)));
                    edges.Add((Math.Min(q, r), Math.Max(q, r)));
                    edges.Add((Math.Min(p, r), Math.Max(p, r)));
                }
        }
        var list = new (int, int)[edges.Count];
        edges.CopyTo(list);
        return new CoreSphere(points.ToArray(), list);
    }
}
