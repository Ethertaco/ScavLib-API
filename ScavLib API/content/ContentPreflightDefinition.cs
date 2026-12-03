using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.content
{
    internal sealed class ContentPreflightDefinition
    {
        internal string Kind { get; }
        internal string Id { get; }
        internal string Owner { get; }
        internal string TemplateId { get; set; }
        internal IReadOnlyDictionary<string, object> ItemFields { get; set; }
        internal Sprite Sprite { get; set; }
        internal Sprite LiquidFillSprite { get; set; }
        internal bool ContainerSettings { get; set; }
        internal ScavLib.item.AdvancedItemSettings AdvancedItem { get; set; }
        internal ScavLib.item.NativeItemArt ItemArt { get; set; }
        internal bool SpawnHook { get; set; }
        internal bool SpawnComponents { get; set; }
        internal bool Dangerous { get; set; }
        internal ScavLib.item.ItemAdjustment ItemAdjustment { get; set; }
        internal (string Code, string Path, string Message)[] CraftingQualityIssues { get; set; }
        internal string[] Qualities { get; set; } = Array.Empty<string>();
        internal string[] DefaultLiquids { get; set; } = Array.Empty<string>();
        internal Recipe Recipe { get; set; }
        internal ScavLib.recipe.CraftingTabBuilder.Definition CraftingTab { get; set; }
        internal ScavLib.recipe.RecipeEditBuilder.Definition RecipeEdit { get; set; }
        internal Recipe OriginalRecipe { get; set; }
        internal Recipe PreviousRecipe { get; set; }
        internal ContentRegistrationMode? Operation { get; set; }
        internal bool AlreadyAccepted { get; set; }
        internal ushort? WorldTileIndex { get; set; }
        internal (string Code, string Path, string Message)[] WorldIssues { get; set; }
        internal string[] WorldDropIds { get; set; } = Array.Empty<string>();
        internal (string Kind, string Id, string Path)[] WorldReferences { get; set; } =
            Array.Empty<(string, string, string)>();
        internal (string Owner, string Id, string Path, object Declaration)[] AssetReferences { get; set; } =
            Array.Empty<(string, string, string, object)>();

        internal ContentPreflightDefinition(string kind, string id, string owner)
        {
            Kind = kind;
            Id = id;
            Owner = ContentRegistrationResult.ResolveOwner(owner);
        }
    }
}
