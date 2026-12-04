using System.Text.RegularExpressions;

namespace WikarIsland.Services;

/// <summary>
/// «Засыпай» — Капс засыпает сам (ждёт слово-активатор); компьютер — только по явной команде.
/// Текст уже нормализован, как в AssistantService.Local (нижний регистр, без знаков).
/// </summary>
public static class SleepPhrases
{
    private static readonly Regex Assistant = new(
        @"^(?:(?:можешь|можно) )?(?:засыпай|засыпать|засни|спи|спать|иди спать|ложись спать|баиньки)(?: (?:капс|капсуль|капсула|капсулка))?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Computer = new(
        @"^(?:спящий режим|усни|в сон|(?:усыпи|переведи|отправь) (?:компьютер|комп|пк)(?: в (?:сон|спящий режим))?)$",
        RegexOptions.CultureInvariant);

    public static bool IsAssistantSleep(string t) => Assistant.IsMatch(t.Trim());

    public static bool IsComputerSleep(string t) => Computer.IsMatch(t.Trim());
}
