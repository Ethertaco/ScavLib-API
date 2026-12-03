namespace ScavLib.item
{
    /// <summary>Explicit container overrides shared by the two item backends.</summary>
    internal sealed class ItemContainerSettings
    {
        internal float? Capacity { get; set; }
        internal float? MaxWeightPerItem { get; set; }
        internal float? EncumbranceMultiplier { get; set; }
        internal bool? ItemsVisible { get; set; }
        internal string[] TagRestriction { get; set; }

        internal ItemContainerSettings Snapshot()
        {
            var result = (ItemContainerSettings)MemberwiseClone();
            result.TagRestriction = TagRestriction == null ? null : (string[])TagRestriction.Clone();
            return result;
        }

        internal void Apply(Container container)
        {
            if (container == null) return;
            if (Capacity.HasValue) container.maxWeight = Capacity.Value;
            if (MaxWeightPerItem.HasValue) container.maxWeightPerItem = MaxWeightPerItem.Value;
            if (EncumbranceMultiplier.HasValue) container.encumberanceMult = EncumbranceMultiplier.Value;
            if (ItemsVisible.HasValue) container.itemsVisible = ItemsVisible.Value;
            if (TagRestriction != null) container.tagRestriction = (string[])TagRestriction.Clone();
        }
    }
}
