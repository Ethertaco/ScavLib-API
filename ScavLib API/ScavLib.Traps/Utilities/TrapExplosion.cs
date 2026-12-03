using UnityEngine;

namespace TrapLib.Utilities;

internal static class TrapExplosion
{
    internal static ExplosionParams Copy(ExplosionParams source, Vector3 position, float range) => new ExplosionParams
    {
        position = position,
        range = range,
        structuralDamage = source.structuralDamage,
        muscleDamage = source.muscleDamage,
        skinDamage = source.skinDamage,
        skinDamageChance = source.skinDamageChance,
        boneBreakChance = source.boneBreakChance,
        dislocationChance = source.dislocationChance,
        disfigureChance = source.disfigureChance,
        bleedChance = source.bleedChance,
        bleedAmount = source.bleedAmount,
        shrapnelChance = source.shrapnelChance,
        velocity = source.velocity,
        sound = source.sound
    };
}
