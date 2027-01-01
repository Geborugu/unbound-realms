using SandboxMmo.Server.Data;
using SandboxMmo.Server.Simulation.Ecs;

namespace SandboxMmo.Server.Simulation.Economy;

/// <summary>
/// Unified crafting, equipment, and consumable service shared symmetrically by Players and Crafter Followers.
/// </summary>
public static class CraftingService
{
    public static bool TryCraft(Entity actor, string itemId, GameDataCatalog catalog, out string msg)
    {
        if (string.IsNullOrWhiteSpace(itemId) || !catalog.Items.TryGetValue(itemId.Trim(), out var def))
        {
            msg = $"Unknown item '{itemId}'.";
            return false;
        }
        if (def.Recipe is null || def.Recipe.Count == 0)
        {
            msg = $"{def.Name} cannot be crafted.";
            return false;
        }

        foreach (var (mat, need) in def.Recipe)
        {
            int have = actor.Inventory.GetCount(mat);
            if (have < need)
            {
                string matName = catalog.Items.TryGetValue(mat, out var mdef) ? mdef.Name : mat;
                msg = $"Need {need} {matName} to craft {def.Name} (have {have}).";
                return false;
            }
        }

        foreach (var (mat, need) in def.Recipe)
        {
            actor.Inventory.TryConsume(mat, need);
        }

        actor.Inventory.Add(def.Id, 1);
        if (actor.Follower is not null)
        {
            actor.Follower.WoodCarried = actor.Inventory.GetCount("wood");
            actor.Follower.AddLog($"Crafted {def.Name}");
        }

        msg = $"Crafted {def.Name}!";
        return true;
    }

    public static bool TryEquip(Entity actor, string itemId, GameDataCatalog catalog, out string msg)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            msg = "Missing item ID.";
            return false;
        }

        string norm = itemId.Trim().ToLowerInvariant();
        if (norm == "unequip_weapon")
        {
            if (string.IsNullOrEmpty(actor.Equipment.WeaponItemId))
            {
                msg = "No weapon equipped.";
                return false;
            }
            string prev = actor.Equipment.WeaponItemId;
            actor.Equipment.WeaponItemId = null;
            actor.Inventory.Add(prev, 1);
            msg = $"Unequipped {GetItemName(prev, catalog)}.";
            return true;
        }

        if (norm == "unequip_armor")
        {
            if (string.IsNullOrEmpty(actor.Equipment.ArmorItemId))
            {
                msg = "No armor equipped.";
                return false;
            }
            string prev = actor.Equipment.ArmorItemId;
            actor.Equipment.ArmorItemId = null;
            actor.Inventory.Add(prev, 1);
            msg = $"Unequipped {GetItemName(prev, catalog)}.";
            return true;
        }

        if (!catalog.Items.TryGetValue(norm, out var def))
        {
            msg = $"Unknown item '{itemId}'.";
            return false;
        }

        bool isWeapon = def.Category.Equals("weapon", StringComparison.OrdinalIgnoreCase);
        bool isArmor = def.Category.Equals("armor", StringComparison.OrdinalIgnoreCase);
        if (!isWeapon && !isArmor)
        {
            msg = $"{def.Name} cannot be equipped.";
            return false;
        }

        if (!actor.Inventory.TryConsume(def.Id, 1))
        {
            msg = $"You don't have {def.Name} in your inventory.";
            return false;
        }

        if (isWeapon)
        {
            if (!string.IsNullOrEmpty(actor.Equipment.WeaponItemId))
            {
                actor.Inventory.Add(actor.Equipment.WeaponItemId, 1);
            }
            actor.Equipment.WeaponItemId = def.Id;
        }
        else
        {
            if (!string.IsNullOrEmpty(actor.Equipment.ArmorItemId))
            {
                actor.Inventory.Add(actor.Equipment.ArmorItemId, 1);
            }
            actor.Equipment.ArmorItemId = def.Id;
        }

        if (actor.Follower is not null)
        {
            actor.Follower.AddLog($"Equipped {def.Name}");
        }

        msg = $"Equipped {def.Name}!";
        return true;
    }

    public static bool TryUseItem(
        Entity actor,
        string itemId,
        uint tick,
        int tickRateHz,
        GameDataCatalog catalog,
        out bool gainedBlood,
        out string msg)
    {
        gainedBlood = false;
        if (string.IsNullOrWhiteSpace(itemId) || !catalog.Items.TryGetValue(itemId.Trim(), out var def))
        {
            msg = $"Unknown item '{itemId}'.";
            return false;
        }

        bool isFood = def.Category.Equals("food", StringComparison.OrdinalIgnoreCase);
        bool isConsumable = def.Category.Equals("consumable", StringComparison.OrdinalIgnoreCase);
        if (!isFood && !isConsumable)
        {
            msg = $"{def.Name} cannot be consumed.";
            return false;
        }

        if (!actor.Inventory.TryConsume(def.Id, 1))
        {
            msg = $"You don't have {def.Name}.";
            return false;
        }

        if (def.HealHp > 0f)
        {
            actor.Stats.Hp = MathF.Min(actor.Stats.MaxHp, actor.Stats.Hp + def.HealHp);
        }
        if (def.RestoreMp > 0f)
        {
            actor.Stats.Mp = MathF.Min(actor.Stats.MaxMp, actor.Stats.Mp + def.RestoreMp);
        }

        if (def.BuffDurationSec > 0f)
        {
            uint durTicks = (uint)Math.Max(30, (int)MathF.Round(def.BuffDurationSec * tickRateHz));
            actor.Combat.FoodBuffName = def.Name;
            actor.Combat.FoodBuffUntilTick = tick + durTicks;
            actor.Combat.FoodBonusAttack = def.BuffAttack;
            actor.Combat.FoodSpeedMult = def.BuffSpeedMult > 0f ? def.BuffSpeedMult : 1f;
            actor.Combat.FoodHpRegen = def.BuffHpRegen;
            actor.Combat.FoodMpRegen = def.BuffMpRegen;
        }

        if (def.BloodGain > 0)
        {
            actor.Progression.BloodConsumed += def.BloodGain;
            gainedBlood = true;
        }

        if (actor.Follower is not null)
        {
            actor.Follower.AddLog($"Used {def.Name}");
        }

        msg = def.BloodGain > 0
            ? $"Drank {def.Name}! (+{def.BloodGain} Blood -> {actor.Progression.BloodConsumed})"
            : def.BuffDurationSec > 0f
                ? $"Ate {def.Name}! Buff active for {(int)def.BuffDurationSec}s."
                : $"Used {def.Name}!";
        return true;
    }

    public static string GetItemName(string itemId, GameDataCatalog catalog) =>
        catalog.Items.TryGetValue(itemId, out var def) ? def.Name : itemId;
}
