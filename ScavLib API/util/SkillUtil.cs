using UnityEngine;

namespace ScavLib.util
{
    /// <summary>
    /// Identifies one of the three character attributes.
    /// Values match the indices used internally by the game's Skills.AddExp().
    /// </summary>
    public enum SkillType
    {
        /// <summary>Strength — physical power, melee damage, push-up training.</summary>
        Strength = 0,

        /// <summary>Resilience — endurance, stamina recovery, squat training.</summary>
        Resilience = 1,

        /// <summary>Intelligence — crafting, medical, learning.</summary>
        Intelligence = 2,
    }

    /// <summary>
    /// High-level wrappers around the player's Skills system.
    ///
    /// All methods are safe to call when no world is loaded; they will
    /// silently no-op or return safe default values.
    /// </summary>
    public static class SkillUtil
    {
        // Internal helpers

        private static Skills GetSkills()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.skills : null;
        }

        // Level queries

        /// <summary>Get the current level of a skill. Returns 0 if not in game.</summary>
        public static int GetLevel(SkillType skill)
        {
            var skills = GetSkills();
            if (skills == null) return 0;

            switch (skill)
            {
                case SkillType.Strength: return skills.STR;
                case SkillType.Resilience: return skills.RES;
                case SkillType.Intelligence: return skills.INT;
                default: return 0;
            }
        }

        /// <summary>
        /// Get the current XP value of a skill (absolute, not relative to level).
        /// </summary>
        public static float GetExperience(SkillType skill)
        {
            var skills = GetSkills();
            if (skills == null) return 0f;

            switch (skill)
            {
                case SkillType.Strength: return skills.expSTR;
                case SkillType.Resilience: return skills.expRES;
                case SkillType.Intelligence: return skills.expINT;
                default: return 0f;
            }
        }

        /// <summary>
        /// Get the player's progress towards the next level, normalized to 0~1.
        /// Returns 0 if not in game.
        /// </summary>
        public static float GetProgress(SkillType skill)
        {
            var skills = GetSkills();
            if (skills == null) return 0f;

            switch (skill)
            {
                case SkillType.Strength:
                    return skills.ToNextNormalized(skills.expSTR, skills.minSTR, skills.maxSTR);
                case SkillType.Resilience:
                    return skills.ToNextNormalized(skills.expRES, skills.minRES, skills.maxRES);
                case SkillType.Intelligence:
                    return skills.ToNextNormalized(skills.expINT, skills.minINT, skills.maxINT);
                default:
                    return 0f;
            }
        }

        /// <summary>
        /// Get the XP currently held within the current level
        /// (i.e. exp - minExp for the current level).
        /// </summary>
        public static float GetExperienceInLevel(SkillType skill)
        {
            var skills = GetSkills();
            if (skills == null) return 0f;

            switch (skill)
            {
                case SkillType.Strength: return skills.expSTR - skills.minSTR;
                case SkillType.Resilience: return skills.expRES - skills.minRES;
                case SkillType.Intelligence: return skills.expINT - skills.minINT;
                default: return 0f;
            }
        }

        /// <summary>
        /// Get the XP needed to advance from the current level to the next.
        /// </summary>
        public static float GetExperienceForNextLevel(SkillType skill)
        {
            var skills = GetSkills();
            if (skills == null) return 0f;

            switch (skill)
            {
                case SkillType.Strength: return skills.maxSTR - skills.minSTR;
                case SkillType.Resilience: return skills.maxRES - skills.minRES;
                case SkillType.Intelligence: return skills.maxINT - skills.minINT;
                default: return 0f;
            }
        }

        // XP modification

        /// <summary>
        /// Add experience to a skill via the game's natural pathway.
        /// This will trigger level-up alerts and sounds if a level boundary is crossed.
        /// </summary>
        public static void AddExperience(SkillType skill, float xp)
        {
            var skills = GetSkills();
            if (skills == null) return;
            skills.AddExp((int)skill, xp);
        }

        /// <summary>
        /// RAW: directly set a skill's level. Updates XP boundaries to match.
        /// Will NOT trigger level-up alerts or sounds. Use AddExperience() if
        /// you want the natural level-up flow.
        /// </summary>
        public static void SetLevelRaw(SkillType skill, int level)
        {
            var skills = GetSkills();
            if (skills == null) return;

            level = Mathf.Max(0, level);

            switch (skill)
            {
                case SkillType.Strength: skills.STR = level; break;
                case SkillType.Resilience: skills.RES = level; break;
                case SkillType.Intelligence: skills.INT = level; break;
            }

            skills.UpdateExpBoundaries();

            // Reset XP to the floor of the new level.
            switch (skill)
            {
                case SkillType.Strength: skills.expSTR = skills.minSTR; break;
                case SkillType.Resilience: skills.expRES = skills.minRES; break;
                case SkillType.Intelligence: skills.expINT = skills.minINT; break;
            }
        }

        /// <summary>
        /// Global XP gain multiplier. Default is 1.0.
        ///
        /// NOTE (game build 7.0.x): Skills.xpGainMult is a READ-ONLY computed
        /// property that returns the "xpgain" run setting. It has no backing
        /// field, so it cannot be assigned directly. To change the multiplier we
        /// write the underlying run setting via WorldGeneration.runSettings,
        /// which is exactly what xpGainMult reads from.
        ///
        /// The change applies to the current run only and affects all skills and
        /// all XP sources. Returns 1.0 if run settings aren't initialized yet.
        /// </summary>
        public static float XpMultiplier
        {
            get
            {
                if (WorldGeneration.runSettings == null ||
                    !WorldGeneration.runSettings.ContainsKey("xpgain"))
                    return 1f;
                return Skills.xpGainMult;
            }
            set
            {
                if (WorldGeneration.runSettings == null)
                {
                    ScavLibPlugin.Log.LogWarning(
                        "[SkillUtil] Cannot set XpMultiplier: run settings not " +
                        "initialized yet (no world loaded).");
                    return;
                }
                WorldGeneration.runSettings["xpgain"] = Mathf.Max(0f, value);
            }
        }


        // Static utility

        /// <summary>
        /// Compute the total XP needed to reach a given level from level 0,
        /// using the game's level curve:
        ///   • Levels 1~9: +60 each (linear)
        ///   • Level 10: +100
        ///   • Levels 11~20: ×1.18 per level
        ///   • Levels 21~29: ×1.18 × 1.15 per level
        ///   • Levels 30+: ×1.18 × 1.15 × 2 per level
        /// </summary>
        public static int GetExperienceForLevel(int targetLevel)
        {
            return Skills.GetExperienceForLevel(targetLevel);
        }
    }
}
