using System;
using System.Collections.Generic;

namespace ScavLib.event_bus.events
{
    /// <summary>A game action observed in this process, with the body that performed it.</summary>
    public abstract class BodyActionEvent : BusEvent
    {
        public Body Body { get; }
        public bool IsLocalPlayer { get; }

        protected BodyActionEvent(Body body)
        {
            Body = body;
            IsLocalPlayer = body != null && PlayerCamera.main?.body == body;
        }
    }

    /// <summary>An action involving an item, which can be absent for direct or world effects.</summary>
    public abstract class ItemActionEvent : BodyActionEvent
    {
        public Item Item { get; }

        /// <summary>The item ID captured for this action, even when the item is consumed.</summary>
        public string ItemId { get; }

        protected ItemActionEvent(Body body, Item item, string itemId) : base(body)
        {
            Item = item;
            ItemId = itemId;
        }
    }

    /// <summary>The item's ordinary use action returned, including use from the active hand.</summary>
    public sealed class ItemUsedEvent : ItemActionEvent
    {
        internal ItemUsedEvent(Body body, Item item, string id) : base(body, item, id) { }
    }

    /// <summary>The body ate food, with the amount of satiety actually gained.</summary>
    public sealed class FoodEatenEvent : ItemActionEvent
    {
        public float SatietyGained { get; }

        internal FoodEatenEvent(Body body, Item item, string id, float satietyGained) : base(body, item, id) =>
            SatietyGained = satietyGained;
    }

    /// <summary>A drink was consumed from a container, the world, or an item's use action.</summary>
    public sealed class LiquidDrunkEvent : ItemActionEvent
    {
        /// <summary>Measured liquid volume, when the source reports milliliters.</summary>
        public float? Milliliters { get; }
        public float ThirstGain { get; }

        internal LiquidDrunkEvent(Body body, Item item, string id, float? milliliters, float thirstGain)
            : base(body, item, id)
        {
            Milliliters = milliliters;
            ThirstGain = thirstGain;
        }
    }

    /// <summary>The item was newly attached to the body's wear slot.</summary>
    public sealed class WearableEquippedEvent : ItemActionEvent
    {
        public string SlotId { get; }

        internal WearableEquippedEvent(Body body, Item item, string id, string slotId) : base(body, item, id) =>
            SlotId = slotId;
    }

    /// <summary>The item was detached from the body's wear slot.</summary>
    public sealed class WearableRemovedEvent : ItemActionEvent
    {
        public string SlotId { get; }

        internal WearableRemovedEvent(Body body, Item item, string id, string slotId) : base(body, item, id) =>
            SlotId = slotId;
    }

    /// <summary>The local pointer entered an item in the world or inventory.</summary>
    public sealed class ItemHoveredEvent : ItemActionEvent
    {
        public bool InInventory { get; }

        internal ItemHoveredEvent(Body body, Item item, bool inInventory) : base(body, item, item.id) =>
            InInventory = inInventory;
    }

    /// <summary>A native drag release targeted a different item in the inventory or world.</summary>
    public sealed class ItemDroppedOnItemEvent : ItemActionEvent
    {
        public Item Target { get; }
        public string TargetId { get; }

        internal ItemDroppedOnItemEvent(Body body, Item item, Item target) : base(body, item, item.id)
        {
            Target = target;
            TargetId = target.id;
        }
    }

    /// <summary>A recipe produced a result. In Together, this is posted by the host after the craft commits.</summary>
    public sealed class RecipeCraftedEvent : BodyActionEvent
    {
        public Recipe Recipe { get; }
        public string ResultId { get; }
        public IReadOnlyList<Item> Results { get; }
        public float LiquidMilliliters { get; }

        internal RecipeCraftedEvent(Body body, Recipe recipe, Item[] items, float liquidMilliliters) : base(body)
        {
            Recipe = recipe;
            ResultId = recipe.result.id;
            Results = Array.AsReadOnly(items);
            LiquidMilliliters = liquidMilliliters;
        }
    }

    /// <summary>The observed skin or muscle health of a limb decreased during a simulation step.</summary>
    public sealed class LimbDamagedEvent : BodyActionEvent
    {
        public Limb Limb { get; }
        public float SkinHealthLost { get; }
        public float MuscleHealthLost { get; }
        public float Damage => SkinHealthLost + MuscleHealthLost;

        internal LimbDamagedEvent(Body body, Limb limb, float skinHealthLost, float muscleHealthLost) : base(body)
        {
            Limb = limb;
            SkinHealthLost = skinHealthLost;
            MuscleHealthLost = muscleHealthLost;
        }
    }

    /// <summary>The game's full-body heal operation completed.</summary>
    public sealed class BodyHealedEvent : BodyActionEvent
    {
        internal BodyHealedEvent(Body body) : base(body) { }
    }

    /// <summary>The actor applied an item to a limb through the game's medical interaction.</summary>
    public sealed class LimbTreatedEvent : ItemActionEvent
    {
        public Limb Limb { get; }
        public Body Patient => Limb?.body;

        internal LimbTreatedEvent(Body actor, Limb limb, Item item, string id) : base(actor, item, id) =>
            Limb = limb;
    }

    public enum PlayerSkill { Strength, Resilience, Intelligence }

    /// <summary>Experience advanced a skill by one or more levels.</summary>
    public sealed class SkillLeveledUpEvent : BodyActionEvent
    {
        public PlayerSkill Skill { get; }
        public int PreviousLevel { get; }
        public int Level { get; }

        internal SkillLeveledUpEvent(Body body, PlayerSkill skill, int previousLevel, int level) : base(body)
        {
            Skill = skill;
            PreviousLevel = previousLevel;
            Level = level;
        }
    }

    /// <summary>The body successfully rolled the game's Last Stand.</summary>
    public sealed class LastStandEvent : BodyActionEvent
    {
        internal LastStandEvent(Body body) : base(body) { }
    }
}
