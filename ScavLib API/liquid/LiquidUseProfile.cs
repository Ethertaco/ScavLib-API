using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.item;

namespace ScavLib.liquid
{
    internal sealed class LiquidUseProfile
    {
        internal readonly ItemUseEffect[] Drink, Health, Apply, Inject;
        internal bool HasEffects => Drink != null || Health != null || Apply != null || Inject != null;

        internal LiquidUseProfile(ItemUseEffect[] drink, ItemUseEffect[] health, ItemUseEffect[] apply, ItemUseEffect[] inject)
        {
            Drink = drink;
            Health = health;
            Apply = apply;
            Inject = inject;
        }

        internal LiquidType.OnDrink DrinkHandler(string owner) =>
            Drink == null ? null : (amount, body) => ItemUseEffect.ApplyLiquid(Drink, owner, amount, body);

        internal static LiquidType.OnHealthUse Treatment(string owner, ItemUseEffect[] effects) =>
            effects == null ? null : (amount, limb) =>
                ItemUseEffect.ApplyLiquid(effects, owner, amount, limb ? limb.body : null, limb);

        internal JObject Encode()
        {
            var value = new JObject();
            Write("drink", Drink);
            Write("health", Health);
            Write("apply", Apply);
            Write("inject", Inject);
            return value;

            void Write(string key, ItemUseEffect[] effects)
            {
                if (effects != null) value[key] = new JArray(effects.Select(effect => effect.Encode()));
            }
        }
    }
}
