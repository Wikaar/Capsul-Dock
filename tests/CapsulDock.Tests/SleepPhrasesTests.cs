using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

public class SleepPhrasesTests
{
    [Theory]
    [InlineData("засыпай")]
    [InlineData("спи")]
    [InlineData("иди спать")]
    [InlineData("засыпай капс")]
    [InlineData("можешь засыпать")]
    public void AssistantSleep_Recognized(string t) => Assert.True(SleepPhrases.IsAssistantSleep(t));

    [Theory]
    [InlineData("усыпи компьютер")]
    [InlineData("спящий режим")]
    [InlineData("включи музыку")]
    public void AssistantSleep_NotForOtherPhrases(string t) => Assert.False(SleepPhrases.IsAssistantSleep(t));

    [Theory]
    [InlineData("спящий режим")]
    [InlineData("усни")]
    [InlineData("усыпи компьютер")]
    [InlineData("в сон")]
    [InlineData("усыпи пк")]
    [InlineData("переведи компьютер в сон")]
    public void ComputerSleep_Recognized(string t) => Assert.True(SleepPhrases.IsComputerSleep(t));

    [Theory]
    [InlineData("засыпай")]
    [InlineData("спи")]
    [InlineData("иди спать")]
    public void ComputerSleep_NotForAssistantPhrases(string t) => Assert.False(SleepPhrases.IsComputerSleep(t));
}
