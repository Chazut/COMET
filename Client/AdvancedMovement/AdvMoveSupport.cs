using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Comet.Core;
using UnityEngine;

namespace Comet.Client.AdvancedMovement;

// Small stand-ins for the SAIN helpers the move code was written against:
// counters, the per-move log and the settings. Kept local so the feature can be
// reviewed (and removed) as one folder.
internal static class AdvMoveCounters
{
    private static readonly Dictionary<string, int> counts = new();

    internal static void Count(string key)
    {
        counts.TryGetValue(key, out int n);
        counts[key] = n + 1;
    }

    internal static void CountRoll(string name, float chance, bool hit)
    {
        Count(name + (hit ? ".rollHit" : ".rollMiss"));
    }

    // Raid end: one line with every counter, then forget them.
    internal static void Flush()
    {
        if (counts.Count == 0)
            return;
        AdvMoveLog.Info(
            "[AdvMove] raid summary: "
                + string.Join(", ", counts.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"))
        );
        counts.Clear();
    }
}

internal static class AdvMoveLog
{
    internal static ManualLogSource? Source;

    // Per-move lines only when AdvancedMovement.Log is on.
    internal static bool IsOpen => Plugin.RaidConfig?.AdvancedMovement?.Log == true && Source != null;

    internal static void Line(string text)
    {
        if (IsOpen)
            Source!.LogInfo(text);
    }

    internal static void Info(string text) => Source?.LogInfo(text);

    internal static void LogWarning(string text) => Source?.LogWarning(text);

    internal static void LogError(string text) => Source?.LogError(text);

    internal static string Pos(Vector3 p) => $"({p.x:0},{p.y:0},{p.z:0})";
}
