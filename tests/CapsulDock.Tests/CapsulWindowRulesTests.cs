using System.Text.Json;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class CapsulWindowRulesTests
{
    [Fact]
    public void Toggle_OpensSwitchesAndCollapses()
    {
        Assert.Equal("chat", CapsulWindowRules.Toggle("", "chat"));
        Assert.Equal("weather", CapsulWindowRules.Toggle("chat", "weather"));
        Assert.Equal("", CapsulWindowRules.Toggle("weather", "weather"));
    }

    [Theory]
    [InlineData(CapsulWindowRules.MinWidth)]
    [InlineData(900)]
    [InlineData(1040)]
    [InlineData(2500)]
    public void Fit_AlwaysLeavesRoomForCore(double total)
    {
        var (s, m) = CapsulWindowRules.Fit(total, 560, 340, true, true);
        Assert.InRange(s, CapsulWindowRules.SideMin, CapsulWindowRules.SideMax);
        Assert.InRange(m, CapsulWindowRules.MetricsMin, CapsulWindowRules.MetricsMax);
        double core = total - CapsulWindowRules.RailWidth - s - m - 2 * CapsulWindowRules.SplitterWidth;
        Assert.True(core >= CapsulWindowRules.CoreMin, $"core {core}");
    }

    [Fact]
    public void Fit_HiddenPanelsTakeNothing() =>
        Assert.Equal((0d, 0d), CapsulWindowRules.Fit(1000, 340, 220, false, false));

    [Fact]
    public void Fit_KeepsUserWidthsWhenThereIsRoom() =>
        Assert.Equal((400d, 250d), CapsulWindowRules.Fit(1400, 400, 250, true, true));

    [Fact]
    public void Fit_BrokenValues_FallBackToDefaults() =>
        Assert.Equal((CapsulWindowRules.SideDefault, CapsulWindowRules.MetricsDefault),
            CapsulWindowRules.Fit(1400, double.NaN, 0, true, true));

    [Theory]
    [InlineData(true, BrainPhase.Speaking, true, ChatActivity.Answering, BrainPhase.Error)]
    [InlineData(false, BrainPhase.Listening, false, ChatActivity.Thinking, BrainPhase.Listening)]
    [InlineData(false, BrainPhase.Idle, true, ChatActivity.Thinking, BrainPhase.Speaking)]
    [InlineData(false, BrainPhase.Idle, false, ChatActivity.Thinking, BrainPhase.Thinking)]
    [InlineData(false, BrainPhase.Idle, false, ChatActivity.Answering, BrainPhase.Speaking)]
    [InlineData(false, BrainPhase.Idle, false, ChatActivity.None, BrainPhase.Idle)]
    public void Phase_Priority(bool error, BrainPhase voice, bool speaking, ChatActivity chat, BrainPhase expected) =>
        Assert.Equal(expected, CapsulWindowRules.Phase(error, voice, speaking, chat));

    [Fact]
    public void FrameInterval_IdleIsRareOrOff()
    {
        Assert.Equal(33, CapsulWindowRules.FrameInterval(BrainPhase.Speaking, false, true));
        Assert.Equal(33, CapsulWindowRules.FrameInterval(BrainPhase.Idle, false, false));
        Assert.Equal(100, CapsulWindowRules.FrameInterval(BrainPhase.Idle, true, true));
        Assert.Equal(0, CapsulWindowRules.FrameInterval(BrainPhase.Idle, true, false));
    }

    [Fact]
    public void Text_UnknownValuesAreDashes()
    {
        Assert.Equal("—", CapsulWindowRules.Percent(null));
        Assert.Equal("—", CapsulWindowRules.Degrees(null));
        Assert.Equal("—", CapsulWindowRules.Degrees(0));
        Assert.Equal("", CapsulWindowRules.Memory(1, null));
        Assert.Equal("45%", CapsulWindowRules.Percent(45.2));
        Assert.Equal("61°", CapsulWindowRules.Degrees(60.6));
        Assert.Equal("9,8 из 15,6 ГБ", CapsulWindowRules.Memory(9.8, 15.6));
    }

    [Fact]
    public void LegacyCapsScreen_ReadsOldConfig()
    {
        var old = JsonSerializer.Deserialize<LegacyCapsScreen>("{\"Enabled\":true,\"Device\":\"x\",\"Widgets\":[{\"Kind\":\"weather\"}],\"LayoutVersion\":1}");
        Assert.True(old!.Enabled);
    }
}
