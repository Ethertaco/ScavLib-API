using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace ScavLib.bootstrap
{
    /// <summary>Discovers and initializes optional ScavLib modules.</summary>
    /// <remarks>
    /// Modules are loaded from the core assembly and adjacent ScavLib DLLs.
    /// Each module owns its initialization and reports any later runtime steps.
    /// </remarks>
    internal static class ScavLibModuleHost
    {
        internal static void DiscoverAndInit(ScavLibModuleContext ctx)
        {
            var modules = Discover();

            // Deterministic order: never rely on reflection/file enumeration order.
            // Ties broken by name so the sequence is reproducible across machines.
            modules.Sort((a, b) =>
            {
                int byOrder = a.Order.CompareTo(b.Order);
                if (byOrder != 0) return byOrder;

                int byName = string.CompareOrdinal(a.Name, b.Name);
                return byName != 0 ? byName : string.CompareOrdinal(
                    a.Module.GetType().FullName, b.Module.GetType().FullName);
            });

            foreach (var (module, name, _) in modules)
            {
                try
                {
                    module.Init(ctx);
                    ScavLibPlugin.PatchStatus[name] = true;
                    ctx.Log.LogInfo($"[ScavLib] Module '{name}' completed Init.");
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.PatchStatus[name] = false;
                    ScavLibPlugin.PatchErrors[name] = ex.Message;
                    ctx.Log.LogError(
                        $"[ScavLib] Module '{name}' failed during Init: {ex}");
                }
            }
        }

        private static List<(IScavLibModule Module, string Name, int Order)> Discover()
        {
            var result = new List<(IScavLibModule Module, string Name, int Order)>();
            var seen = new HashSet<string>();

            // The core assembly itself (in case any module still lives in-process here).
            CollectFromAssembly(Assembly.GetExecutingAssembly(), result, seen);

            // Sibling ScavLib*.dll module assemblies sitting next to the core DLL.
            try
            {
                string coreFile = Assembly.GetExecutingAssembly().Location;
                string dir = Path.GetDirectoryName(coreFile);
                if (!string.IsNullOrEmpty(dir))
                {
                    foreach (string path in Directory.GetFiles(dir, "ScavLib*.dll").OrderBy(path => path, StringComparer.Ordinal))
                    {
                        // Skip the core assembly file itself; it is already scanned.
                        if (Path.GetFileName(path).Equals(Path.GetFileName(coreFile),
                                StringComparison.OrdinalIgnoreCase))
                            continue;

                        try
                        {
                            CollectFromAssembly(Assembly.LoadFrom(path), result, seen);
                        }
                        catch (Exception ex)
                        {
                            ScavLibPlugin.Log.LogError(
                                $"[ScavLib] Failed to load module assembly " +
                                $"'{Path.GetFileName(path)}': {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Module assembly scan failed: {ex.Message}");
            }

            return result;
        }

        /// <summary>
        /// Adds every concrete <see cref="IScavLibModule"/> found in
        /// <paramref name="asm"/> to <paramref name="sink"/>, de-duplicated by full
        /// type name via <paramref name="seen"/> so a type reachable through more
        /// than one assembly path is only instantiated once.
        /// </summary>
        private static void CollectFromAssembly(Assembly asm,
            List<(IScavLibModule Module, string Name, int Order)> sink, HashSet<string> seen)
        {
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Surface WHY types failed to load — this branch used to silently
                // swallow a module whose dependencies could not be resolved.
                ScavLibPlugin.Log.LogWarning(
                    $"[ScavLib] GetTypes() on '{asm.GetName().Name}' threw " +
                    $"ReflectionTypeLoadException; loader errors follow:");
                if (ex.LoaderExceptions != null)
                {
                    foreach (var le in ex.LoaderExceptions)
                        if (le != null)
                            ScavLibPlugin.Log.LogWarning($"[ScavLib]   loader: {le.Message}");
                }
                types = ex.Types.Where(t => t != null).ToArray();
            }

            foreach (var t in types)
            {
                if (t == null || t.IsInterface || t.IsAbstract) continue;
                if (!typeof(IScavLibModule).IsAssignableFrom(t)) continue;
                if (!seen.Add(t.FullName)) continue; // de-dupe across assemblies

                try
                {
                    var module = (IScavLibModule)Activator.CreateInstance(t);
                    string name = module.Name;
                    if (string.IsNullOrWhiteSpace(name))
                        throw new InvalidOperationException("A ScavLib module must provide a diagnostic name.");

                    sink.Add((module, name, module.Order));
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[ScavLib] Failed to read module entry point '{t.FullName}': {ex.Message}");
                }
            }
        }
    }
}