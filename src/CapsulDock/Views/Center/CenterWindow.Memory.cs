namespace CapsulDock.Views;

/// <summary>
/// «Память и обучение». Разметка Капсулы даёт блок «Долгая память» (помнить, замечать самой, переспрашивать, папка),
/// здесь дописываются настройки дока. Сюда же потом добавятся привычки и выученные правила.
/// </summary>
public sealed partial class CenterWindow
{
    private void BuildMemoryPage(Blocks b)
    {
        AssistantSettings.FillMemory(b);
    }
}
