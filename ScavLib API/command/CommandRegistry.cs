using System;
using System.Collections.Generic;
using HarmonyLib;

namespace ScavLib.command
{
    /// <summary>
    /// Central injection point for ScavLib-managed console commands.
    ///
    /// <para>Maintains three internal tables:
    /// <list type="bullet">
    ///   <item><description><b>_pending</b> — commands queued before
    ///   <c>ConsoleScript.instance</c> existed; flushed by
    ///   <see cref="CommandRegistryPatch"/>.</description></item>
    ///   <item><description><b>_ownerMap</b> — command name → owning mod display name,
    ///   used by <see cref="GetOwner"/> and the <c>scavlib check</c> diagnostic.</description></item>
    ///   <item><description><b>_injected</b> — command name → the actual game
    ///   <see cref="Command"/> instance we Added to <c>ConsoleScript.Commands</c>.
    ///   Needed because <see cref="Unregister"/> removes by reference.</description></item>
    /// </list></para>
    ///
    /// <para>Vanilla protection is implicit: a command is removable only if it
    /// appears in <c>_injected</c>. Game-native commands are never put there,
    /// so they cannot be deleted through <see cref="Unregister"/>. No
    /// hardcoded protection list is required.</para>
    /// </summary>
    public static class CommandRegistry
    {
        private static readonly List<(string Name, Func<Command> Create, string Owner, bool IsCheat)> _pending =
            new List<(string, Func<Command>, string, bool)>();

        private static readonly Dictionary<string, string> _ownerMap
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, Command> _injected
            = new Dictionary<string, Command>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<Command, (Command.Action Original, Command.Action Wrapped)> CheatActions =
            new Dictionary<Command, (Command.Action, Command.Action)>();
        private static readonly Action<ConsoleScript> CheckNativeCheats = AccessTools.DeclaredMethod(typeof(ConsoleScript), "CheckForCheats")
            ?.CreateDelegate(typeof(Action<ConsoleScript>)) as Action<ConsoleScript>;

        /// <summary>Reserved bootstrap hook. Currently a no-op.</summary>
        internal static void Init()
        {
        }

        // register

        /// <summary>
        /// Convenience overload that registers without an owner string and
        /// discards the failure reason. Equivalent to
        /// <c>TryRegister(command, null, out _)</c>.
        /// </summary>
        public static void Register(BaseCommand command)
        {
            TryRegister(command, null, out _);
        }

        /// <summary>
        /// Register a command with explicit ownership and detailed failure info.
        /// </summary>
        /// <param name="command">The command to register. Null is rejected.</param>
        /// <param name="ownerModName">
        /// Display name of the owning mod (recommended: same string used in
        /// <c>ModRegistry.Register</c>). Pass <c>null</c> to opt out of the
        /// owner ledger — registration still succeeds.
        /// </param>
        /// <param name="error">Reason on failure, or <c>null</c> on success.</param>
        /// <returns>
        /// <c>true</c> when the command is either injected immediately or
        /// queued for later flush; <c>false</c> when validation rejected it.
        /// </returns>
        public static bool TryRegister(BaseCommand command, string ownerModName,
                                       out string error) => TryRegister(command, ownerModName, false, out error);

        /// <summary>Registers a command that may use the game's native achievement check before execution.</summary>
        public static bool TryRegister(BaseCommand command, string ownerModName, bool isCheat, out string error)
        {
            error = null;

            if (command == null)
            {
                error = "Command instance is null.";
                ScavLibPlugin.Log.LogError($"[CommandRegistry] {error}");
                return false;
            }

            if (!BaseCommand.ValidateName(command.Name, out error))
            {
                ScavLibPlugin.Log.LogError($"[CommandRegistry] {error}");
                return false;
            }

            // Refuse the SubCommands + bool/position-first-arg combination:
            // vanilla Command ctor will Add() autofill for that index, then
            // MergeSubCommandAutofill would Add() the same index again and throw.
            if (command.SubCommands != null && command.SubCommands.Count > 0)
            {
                var argDesc = command.ArgDescription;
                if (argDesc != null && argDesc.Length > 0)
                {
                    var firstArgType = argDesc[0].Item1 ?? "";
                    if (firstArgType.StartsWith("bool") ||
                        firstArgType.StartsWith("position"))
                    {
                        error = $"Command '{command.Name}' has SubCommands but " +
                                $"its first ArgDescription is '{firstArgType}'. " +
                                $"The game's Command constructor will auto-inject " +
                                $"autofill candidates for that type, colliding with " +
                                $"ScavLib's subcommand-name injection. Either remove " +
                                $"SubCommands or change the first arg type.";
                        ScavLibPlugin.Log.LogError($"[CommandRegistry] {error}");
                        return false;
                    }
                }
            }

            return RegisterCommand(command.Name, () => new Command(command.Name, command.Description,
                args => SafeExecute(command, args), MergeSubCommandAutofill(command), command.ArgDescription), ownerModName, isCheat, out error);
        }

        /// <summary>Registers the given native Command instance with the usual ownership and collision checks.</summary>
        public static bool TryRegisterNative(Command command, string ownerModName, out string error) =>
            TryRegisterNative(command, ownerModName, false, out error);

        /// <summary>Registers an original Command instance, with optional native cheat handling.</summary>
        public static bool TryRegisterNative(Command command, string ownerModName, bool isCheat, out string error)
        {
            if (command == null || command.action == null)
            {
                error = "Provide a native command with an action.";
                return false;
            }
            if (!BaseCommand.ValidateName(command.name, out error)) return false;
            return RegisterCommand(command.name, () => command, ownerModName, isCheat, out error);
        }

        private static bool RegisterCommand(string name, Func<Command> create, string owner, bool isCheat, out string error)
        {
            if (_pending.Exists(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                error = $"Command '{name}' is already queued.";
                return false;
            }
            if (ConsoleScript.instance != null && ConsoleScript.Commands.Count != 0)
                return InjectCommand(name, create, owner, isCheat, out error);
            error = null;
            _pending.Add((name, create, owner, isCheat));
            ScavLibPlugin.Log.LogInfo(
                $"[CommandRegistry] Queued command: {name}" +
                (owner != null ? $" (owner: {owner})" : ""));
            return true;
        }

        // unregister

        /// <summary>
        /// Remove a previously-ScavLib-registered command from
        /// <c>ConsoleScript.Commands</c>. Pending (un-injected) commands are
        /// also handled.
        /// </summary>
        /// <returns>
        /// <c>true</c> if a command was actually removed. <c>false</c> when
        /// the name is empty, unknown, or refers to a game-native command
        /// (those are not in the ledger and are therefore protected).
        /// </returns>
        public static bool Unregister(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                ScavLibPlugin.Log.LogWarning(
                    "[CommandRegistry] Unregister called with null/empty name.");
                return false;
            }

            int pendingIdx = _pending.FindIndex(p =>
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (pendingIdx >= 0)
            {
                _pending.RemoveAt(pendingIdx);
                ScavLibPlugin.Log.LogInfo(
                    $"[CommandRegistry] Removed pending command: {name}");
                return true;
            }

            if (!_injected.TryGetValue(name, out var gameCommand) ||
                gameCommand == null)
            {
                ScavLibPlugin.Log.LogWarning(
                    $"[CommandRegistry] Cannot unregister '{name}' — not " +
                    $"registered through ScavLib (game-native commands are " +
                    $"protected from removal).");
                return false;
            }

            ConsoleScript.Commands.Remove(gameCommand);
            if (CheatActions.TryGetValue(gameCommand, out var action))
            {
                if (ReferenceEquals(gameCommand.action, action.Wrapped)) gameCommand.action = action.Original;
                CheatActions.Remove(gameCommand);
            }
            _injected.Remove(name);
            _ownerMap.Remove(name);

            ScavLibPlugin.Log.LogInfo(
                $"[CommandRegistry] Unregistered command: {name}");
            return true;
        }

        // queries

        /// <summary>
        /// Owner mod name for a ScavLib-registered command, or <c>null</c>
        /// when the command is unknown to ScavLib (i.e. game-native, or
        /// registered without an owner string).
        /// </summary>
        public static string GetOwner(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            return _ownerMap.TryGetValue(name, out var owner) ? owner : null;
        }

        /// <summary>
        /// Snapshot of all commands ScavLib has injected, paired with their
        /// owner (which may be <c>null</c>). Order is unspecified.
        /// </summary>
        public static IReadOnlyList<(string name, string owner)> GetAllRegistered()
        {
            var result = new List<(string, string)>();
            foreach (var kv in _ownerMap)
                result.Add((kv.Key, kv.Value));
            return result;
        }

        // injection

        /// <summary>
        /// Drain the pending queue. Invoked by <see cref="CommandRegistryPatch"/>
        /// in the Postfix of <c>ConsoleScript.Start</c>, which itself runs only
        /// after vanilla <c>RegisterAllCommands</c> (the latter is gated on
        /// <c>Commands.Count == 0</c>), so duplicate-name checks here see the
        /// full vanilla list.
        /// </summary>
        public static void FlushPending()
        {
            var queued = _pending.ToArray();
            _pending.Clear();
            foreach (var (name, create, owner, isCheat) in queued)
                InjectCommand(name, create, owner, isCheat, out _);
        }

        private static bool InjectCommand(string name, Func<Command> create, string ownerModName, bool isCheat, out string error)
        {
            error = null;

            if (ConsoleScript.SearchExact(name) != null)
            {
                string existingOwner = GetOwner(name);
                error = $"Command '{name}' is already registered" +
                        (existingOwner != null
                            ? $" by mod '{existingOwner}'."
                            : " (likely a built-in or non-ScavLib command).");
                ScavLibPlugin.Log.LogWarning($"[CommandRegistry] {error}");
                return false;
            }

            try
            {
                var gameCommand = create();
                if (gameCommand.name != name || gameCommand.action == null)
                    throw new InvalidOperationException("The pending command was changed before registration.");

                if (isCheat && CheckNativeCheats != null)
                {
                    var original = gameCommand.action;
                    Command.Action wrapped = args =>
                    {
                        var console = ConsoleScript.instance;
                        if (console) CheckNativeCheats(console);
                        original(args);
                    };
                    CheatActions.Add(gameCommand, (original, wrapped));
                    gameCommand.action = wrapped;
                }
                ConsoleScript.Commands.Add(gameCommand);
                _injected[name] = gameCommand;
                _ownerMap[name] = ownerModName;

                ScavLibPlugin.Log.LogInfo(
                    $"[CommandRegistry] Registered command: {name}" +
                    (ownerModName != null ? $" (owner: {ownerModName})" : ""));
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to install game Command '{name}': {ex.Message}";
                ScavLibPlugin.Log.LogError($"[CommandRegistry] {error}");
                return false;
            }
        }

        /// <summary>
        /// Build the autofill dictionary handed to the vanilla
        /// <see cref="Command"/> constructor. Starts from a defensive copy of
        /// the user's <see cref="BaseCommand.ArgAutofill"/> (so the mod's own
        /// data is never mutated) and merges <see cref="BaseCommand.SubCommands"/>
        /// keys into index 0, deduped.
        /// </summary>
        private static Dictionary<int, List<string>> MergeSubCommandAutofill(
            BaseCommand command)
        {
            var userAutofill = command.ArgAutofill;
            var subs = command.SubCommands;

            if ((subs == null || subs.Count == 0) && userAutofill == null)
                return null;

            var result = userAutofill != null
                ? new Dictionary<int, List<string>>(userAutofill)
                : new Dictionary<int, List<string>>();

            if (subs != null && subs.Count > 0)
            {
                List<string> existing;
                if (!result.TryGetValue(0, out existing))
                    existing = null;

                var merged = existing != null
                    ? new List<string>(existing)
                    : new List<string>();

                foreach (var key in subs.Keys)
                {
                    if (!merged.Contains(key))
                        merged.Add(key);
                }

                result[0] = merged;
            }

            return result;
        }

        /// <summary>
        /// Wrap user code so we can attribute exceptions to the owning mod
        /// in our own log channel. The exception is re-thrown so the vanilla
        /// console's own try/catch still produces the inline error message
        /// the player sees.
        /// </summary>
        private static void SafeExecute(BaseCommand command, string[] args)
        {
            try
            {
                command.Execute(args);
            }
            catch (Exception ex)
            {
                string owner = GetOwner(command.Name) ?? "<unknown>";
                ScavLibPlugin.Log.LogError(
                    $"[CommandRegistry] Command '{command.Name}' " +
                    $"(owner: {owner}) threw: {ex}");
                throw;
            }
        }
    }
}
