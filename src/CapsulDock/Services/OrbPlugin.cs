using System.Collections.Generic;
using System.Threading.Tasks;
using CapsulDock.Plugins;
using CapsulDock.Views;

namespace CapsulDock.Services;

/// <summary>
/// Встроенный плагин «Шарик Капсулы»: инструмент, которым любой мозг меняет размер и место шарика. Сами просьбы голосом
/// («уменьшись», «перейди в угол») разбирает <see cref="OrbRules.Parse"/> раньше мозга. Своего значка на панели у него нет.
/// </summary>
public sealed class OrbPlugin : ICapsulPlugin
{
    public const string PluginId = "dock-orb";

    public string Id => PluginId;
    public string Name => "Шарик Капсулы";
    public string Description => "Просьбы к шарику: «уменьшись», «увеличься», «обычный размер», «в угол», «в левый угол», «в центр».";

    public void Start(IPluginHost host) => host.AddBrainTool("orb",
        "Изменить размер или место шарика помощника на экране. Вызывай, когда просят тебя саму уменьшиться, увеличиться, " +
        "вернуть обычный размер, перейти в угол или в центр. Угол без уточнения — corner.",
        new Dictionary<string, string>
        {
            ["action"] = "smaller | larger | normal | corner | bottom_right | bottom_left | top_right | top_left | center",
        },
        args =>
        {
            args.TryGetValue("action", out string? action);
            if (OrbRules.FromTool(action) is not { } ask) return Task.FromResult("Не понял действие: передай action из списка.");
            string answer = OrbWindow.Ask(ask);
            return Task.FromResult(answer.Length > 0 ? answer : "Готово");
        });

    public void Stop() { }
}
