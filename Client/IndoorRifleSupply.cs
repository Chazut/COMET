using System;
using Comet.Core;
using EFT.InventoryLogic;

namespace Comet.Client;

internal static class IndoorRifleSupply
{
    internal static bool Enough(Weapon rifle, InventoryController inventory, ReturnInventoryRead resources)
    {
        int rounds = 0;
        foreach (var chamber in rifle.Chambers)
            if (chamber.ContainedItem is Ammo { IsUsed: false } round && chamber.CanAccept(round)) rounds++;
        var current = rifle.GetCurrentMagazine();
        if (current != null) rounds += ReloadMagazineGain.Feedable(rifle, current);
        if (rounds >= WeaponRangePolicy.IndoorRifleRounds) return true;
        if (inventory == null || rifle.GetMagazineSlot() is not { } slot || rifle.Chambers.Length == 0) return false;

        var spares = resources.Magazines(inventory);
        ReloadInventory.AppendBeltMagazines(inventory, spares);
        bool canPack = false;
        foreach (var mag in spares)
        {
            if (ReferenceEquals(mag, current) || !slot.CanAccept(mag)) continue;
            int feed = ReloadMagazineGain.Feedable(rifle, mag);
            rounds += feed;
            if (rounds >= WeaponRangePolicy.IndoorRifleRounds) return true;
            canPack |= feed == mag.Count && mag.Count < mag.MaxCount;
        }
        bool topLoad = rifle.ReloadMode == Weapon.EReloadMode.ExternalMagazineWithInternalReloadSupport;
        if (!canPack && !(topLoad && current != null)) return false;
        foreach (var stack in resources.AmmoStacks(inventory))
        {
            if (stack.StackObjectsCount <= 0 || !rifle.Chambers[0].CanAccept(stack)) continue;
            if (!(topLoad && current != null && current.CheckCompatibility(stack)))
            {
                bool fits = false;
                foreach (var mag in spares)
                    if (!ReferenceEquals(mag, current) && mag.Count < mag.MaxCount && slot.CanAccept(mag)
                        && mag.CheckCompatibility(stack) && ReloadMagazineGain.Feedable(rifle, mag) == mag.Count)
                    { fits = true; break; }
                if (!fits) continue;
            }
            rounds += stack.StackObjectsCount;
            if (rounds >= WeaponRangePolicy.IndoorRifleRounds) return true;
        }
        return false;
    }
}
