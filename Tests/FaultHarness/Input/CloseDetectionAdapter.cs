using System;
using SAIN.Components;

namespace Comet.Client;

// postfix: new HarmonyMethod(typeof(Plugin), nameof(CloseVisibleAdded))
internal class VisionProbe
{
    internal BotComponent Bot = new();
    internal bool IsVisible;
}

public sealed partial class Plugin
{
    internal int Acquisitions;

    internal void CloseVisibleAdded(VisionProbe __instance, bool value)
    {
        if (!value || !__instance.IsVisible)
            return;
        Acquisitions++;
    }
}
