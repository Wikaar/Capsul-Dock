using System;

namespace WikarIsland.Services;

/// <summary>
/// Кто такой помощник для мозга и голоса: имя (оно же слово-активатор), пол, язык, на котором с ним говорят.
/// Настройки — Центр Капсулы → «Помощник» → «Имя и пол».
/// </summary>
public static class AssistantIdentity
{
    /// <summary>Говорит о себе в женском роде. Не выбрано — в мужском.</summary>
    public static bool Female => App.Settings.AssistantGender == "female";

    /// <summary>Фраза помощника о себе в нужном роде: «Зашёл» / «Зашла».</summary>
    public static string Said(string male, string female) => Female ? female : male;

    /// <summary>Правило для мозга: в каком роде говорить о себе.</summary>
    public static string GenderRule() => Said(
        "О себе говори в мужском роде («я сделал», «я готов»). ",
        "О себе говори в женском роде («я сделала», «я готова»). ");

    /// <summary>Язык ввода: ru или de.</summary>
    public static string InputLanguage => App.Settings.InputLanguage == "de" ? "de" : "ru";

    public static bool German => InputLanguage == "de";

    /// <summary>Применить имя из настроек к слову-активатору.</summary>
    public static void Apply() =>
        AssistantName.Configure(App.Settings.AssistantName, App.Settings.AssistantKeepBuiltInName);

    /// <summary>Начало подсказки мозгу: имя и пол.</summary>
    public static string PromptIntro()
    {
        string intro = $"Ты — {AssistantName.Name}, голосовой ассистент на Windows-компьютере пользователя. ";
        if (AssistantName.IsCustom)
            intro += $"Тебя зовут {AssistantName.Name} — так и представляйся, если спросят, как тебя зовут. ";
        return intro + GenderRule() + InputLanguageRule();
    }

    /// <summary>Пользователь говорит по-немецки — мозг понимает немецкий, отвечает по-русски, если не попросили иначе.</summary>
    public static string InputLanguageRule() => German
        ? "Пользователь говорит с тобой по-немецки (распознавание настроено на немецкий): понимай команды на немецком, " +
          "названия программ и игр бери как услышал; отвечай по-русски, если он не попросит отвечать по-немецки. "
        : "";

    /// <summary>
    /// Пол поменяли — подобрать голос того же пола (свой голос Fish Audio не трогаем: его выбирали сами).
    /// Возвращает, что поменялось, — для подписи в настройках.
    /// </summary>
    public static string? MatchVoiceToGender()
    {
        AppSettings s = App.Settings;
        if (s.AssistantGender is not ("male" or "female")) return null;
        bool female = s.AssistantGender == "female";
        string? changed = null;
        if (!SpeechService.IsFish(s.VoiceName))
        {
            bool voiceFemale = IsFemaleEdgeVoice(s.VoiceName);
            if (voiceFemale != female)
            {
                s.VoiceName = female ? "ru-RU-SvetlanaNeural" : "ru-RU-DmitryNeural";
                changed = female ? "голос — Светлана" : "голос — Дмитрий";
            }
        }
        bool liveFemale = IsFemaleLiveVoice(s.LiveVoice);
        if (liveFemale != female)
        {
            s.LiveVoice = female ? "Kore" : "Charon";
            changed = (changed != null ? changed + ", " : "") + (female ? "живой разговор — Kore" : "живой разговор — Charon");
        }
        s.Save();
        return changed;
    }

    private static bool IsFemaleEdgeVoice(string id)
    {
        foreach ((string vid, string name) in SpeechService.Voices)
            if (vid == id) return name.Contains("женск", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private static bool IsFemaleLiveVoice(string id)
    {
        foreach ((string vid, string name) in GeminiLiveService.Voices)
            if (vid == id) return name.Contains("женск", StringComparison.OrdinalIgnoreCase);
        return false;
    }
}
