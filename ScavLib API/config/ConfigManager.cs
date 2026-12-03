using System;
using BepInEx.Configuration;

namespace ScavLib.config
{
    /// <summary>Declares typed configuration entries backed by a BepInEx <see cref="ConfigFile"/>.</summary>
    /// <example>
    /// Bind an entry using the plugin's configuration file.
    /// <code>
    /// var config = new ConfigManager(Config);
    /// var enabled = config.Bind("General", "EnableFeature", true, "Enables the feature.");
    /// </code>
    /// </example>
    public class ConfigManager
    {
        private readonly ConfigFile _config;

        /// <param name="config">Pass BepInEx's built-in Config from your plugin class.</param>
        public ConfigManager(ConfigFile config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>
        /// Bind a config entry. Creates the entry if it doesn't exist, or loads the saved value.
        /// </summary>
        /// <typeparam name="T">Value type (bool, int, float, string, KeyCode, etc.)</typeparam>
        /// <param name="section">Config section/category name.</param>
        /// <param name="key">Entry key name.</param>
        /// <param name="defaultValue">Default value if not set.</param>
        /// <param name="description">Human-readable description shown in the config file.</param>
        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, string description = "")
        {
            return _config.Bind(section, key, defaultValue, description);
        }

        /// <summary>
        /// Bind a config entry with an acceptable value range (for int/float).
        /// </summary>
        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue,
            string description, AcceptableValueBase acceptableValues)
        {
            return _config.Bind(section, key, defaultValue,
                new ConfigDescription(description, acceptableValues));
        }

        /// <summary>
        /// Bind a config entry with full ConfigDescription control.
        /// </summary>
        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue,
            ConfigDescription configDescription)
        {
            return _config.Bind(section, key, defaultValue, configDescription);
        }
    }
}
