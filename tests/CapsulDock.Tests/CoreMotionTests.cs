using System;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class CoreMotionTests
{
    private const double Frame = 0.016;

    private static void Run(CoreMotion m, double seconds, CorePhase phase, double audio = 0, double bass = 0, double high = 0)
    {
        for (double t = 0; t < seconds; t += Frame) m.Step(Frame, phase, audio, bass, high);
    }

    [Fact]
    public void Listening_FreezesWithinFourTenths()
    {
        var m = new CoreMotion();
        Run(m, 1, CorePhase.Idle);
        Run(m, 0.4, CorePhase.Listening);
        Assert.True(m.Mobility <= 0.05, $"mobility {m.Mobility}");
        double before = m.Time;
        Run(m, 0.2, CorePhase.Listening);
        Assert.True(m.Time - before < 0.002, $"time moved {m.Time - before}");
    }

    [Fact]
    public void Thinking_MovesSmoothly()
    {
        var m = new CoreMotion();
        Run(m, 2, CorePhase.Idle);
        double idleSpeed = m.Speed;
        Run(m, 1, CorePhase.Thinking);
        Assert.True(m.Mobility > 0.9);
        Assert.InRange(m.Speed, idleSpeed * 2, 1.5);
        Assert.True(m.Whiteness > 0.9, $"white {m.Whiteness}");
        Run(m, 1.5, CorePhase.Idle);
        Assert.True(m.Whiteness < 0.01);
    }

    [Fact]
    public void White_IsOnlyForThinking()
    {
        foreach (CorePhase p in new[] { CorePhase.Idle, CorePhase.Listening, CorePhase.Speaking, CorePhase.Error })
        {
            var m = new CoreMotion();
            Run(m, 1, p, 1, 1, 1);
            Assert.True(m.Whiteness < 0.01, $"{p}: {m.Whiteness}");
        }
    }

    [Fact]
    public void Speaking_LouderMeansWiderAndFaster()
    {
        var loud = new CoreMotion();
        var quiet = new CoreMotion();
        Run(loud, 1, CorePhase.Speaking, audio: 1);
        Run(quiet, 1, CorePhase.Speaking, audio: 0);
        Assert.True(loud.Amplitude > quiet.Amplitude * 3, $"{loud.Amplitude} vs {quiet.Amplitude}");
        Assert.True(loud.Speed > 2 && quiet.Speed > 2);
    }

    [Fact]
    public void Speaking_SilenceStillMoves()
    {
        var m = new CoreMotion();
        Run(m, 1, CorePhase.Speaking, audio: 0);
        Assert.True(m.Amplitude >= 0.025);
        Assert.True(m.Mobility > 0.9);
    }

    [Fact]
    public void Idle_IsSlow()
    {
        var m = new CoreMotion();
        Run(m, 2, CorePhase.Idle);
        Assert.True(m.Speed < 0.4);
        Assert.True(m.Amplitude < 0.08);
    }

    [Fact]
    public void Step_ClampsHugeDt()
    {
        var m = new CoreMotion();
        m.Step(600, CorePhase.Idle, 0, 0, 0);
        Assert.True(m.Time < 0.1);
        Assert.False(double.IsNaN(m.Amplitude) || double.IsNaN(m.Glow) || double.IsNaN(m.Time));
    }

    [Fact]
    public void PhaseSwitch_IsSmooth()
    {
        var m = new CoreMotion();
        Run(m, 2, CorePhase.Idle);
        double before = m.Amplitude;
        m.Step(Frame, CorePhase.Speaking, 1, 1, 1);
        Assert.True(Math.Abs(m.Amplitude - before) <= 0.02);
    }

    [Fact]
    public void Offset_StaysInRangeAndIsContinuous()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            var prev = CoreMotion.Offset(seed, 0);
            for (double t = 0.01; t <= 50; t += 0.01)
            {
                var o = CoreMotion.Offset(seed, t);
                Assert.InRange(o.X, -1, 1);
                Assert.InRange(o.Y, -1, 1);
                Assert.True(Math.Abs(o.X - prev.X) < 0.05 && Math.Abs(o.Y - prev.Y) < 0.05);
                prev = o;
            }
        }
    }

    [Fact]
    public void CometDelay_Between20And60()
    {
        var rng = new Random(1);
        for (int i = 0; i < 1000; i++) Assert.InRange(CoreMotion.NextCometDelay(rng), 20, 60);
    }

    [Fact]
    public void Flashes_OnlyWhileSpeaking()
    {
        var f = new CoreFlashes(150, new Random(3));
        for (int i = 0; i < 120; i++) f.Step(Frame, speaking: false, audio: 1);
        for (int i = 0; i < 150; i++) Assert.Equal(0, f[i]);
        // звук ещё не разобран или ответ текстом в чате — красные точки всё равно видны, но их немного
        int quiet = 0;
        for (int i = 0; i < 120; i++) f.Step(Frame, speaking: true, audio: 0);
        for (int i = 0; i < 150; i++) if (f[i] > 0.1) quiet++;
        Assert.InRange(quiet, 3, 60);
        int lit = 0;
        for (int i = 0; i < 60; i++) f.Step(Frame, speaking: true, audio: 1);
        for (int i = 0; i < 150; i++) if (f[i] > 0.1) lit++;
        Assert.InRange(lit, 5, 140);
    }

    [Fact]
    public void Flashes_FadeWithinHalfSecond()
    {
        var f = new CoreFlashes(150, new Random(3));
        for (int i = 0; i < 60; i++) f.Step(Frame, speaking: true, audio: 1);
        for (int i = 0; i < 40; i++) f.Step(Frame, speaking: false, audio: 0);
        for (int i = 0; i < 150; i++) Assert.True(f[i] < 0.1, $"{i}: {f[i]}");
    }
}
