using System;
using System.Linq;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class CoreSphereTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(6)]
    public void Build_ClosedMeshOnUnitSphere(int parts)
    {
        CoreSphere s = CoreSphere.Build(parts);
        Assert.Equal(10 * parts * parts + 2, s.Points.Length);
        Assert.Equal(30 * parts * parts, s.Edges.Length);
        Assert.All(s.Points, p => Assert.Equal(1, Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z), 9));
        // у каждой точки пять или шесть соседей — дыр и двойных точек нет
        var degree = new int[s.Points.Length];
        foreach ((int a, int b) in s.Edges) { degree[a]++; degree[b]++; }
        Assert.Equal(12, degree.Count(d => d == 5));
        Assert.True(degree.All(d => d is 5 or 6));
    }

    [Fact]
    public void Build_RejectsZero() => Assert.Throws<ArgumentOutOfRangeException>(() => CoreSphere.Build(0));
}
