using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using BepInEx.Configuration;
using ScavLib.bootstrap;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.development
{
    public sealed class TogetherTestLaunch
    {
        public Process Host { get; }
        public Process Client { get; }
        public string Error { get; }

        internal TogetherTestLaunch(Process host, Process client, string error)
        { Host = host; Client = client; Error = error; }
    }

    /// <summary>Opens two existing game installations in a local Together test lobby.</summary>
    public static class TogetherTestLauncher
    {
        private static readonly Dictionary<string, (string Host, string Client, int Port)> Profiles =
            new Dictionary<string, (string, string, int)>(StringComparer.OrdinalIgnoreCase);
        private static bool _starting;

        /// <summary>Registers two already prepared test game directories with isolated profiles.</summary>
        public static void Register(string id, string hostDirectory, string clientDirectory, int port = 47783)
        {
            HotReload.RequireMainThread();
            if (!ContentRegistrationResult.IsSimpleId(id)) throw new ArgumentException("Provide a test profile ID.", nameof(id));
            if (port < 1024 || port > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(port));
            string host = ResolveExecutable(hostDirectory);
            string client = ResolveExecutable(clientDirectory);
            if (string.Equals(host, client, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use separate prepared host and client directories.");
            Profiles.Add(id, (host, client, port));
        }

        internal static void RegisterConfigured(ConfigFile config)
        {
            const string section = "Together Test";
            string host = config.Bind(section, "HostDirectory", "", "Prepared host fixture directory.").Value;
            string client = config.Bind(section, "ClientDirectory", "", "Prepared client fixture directory.").Value;
            int port = config.Bind(section, "Port", 47783, "UDP port for a local development room.").Value;
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(client)) return;
            try { Register("local", host, client, port); }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            { ScavLibPlugin.Log.LogWarning($"[ScavLib] Together test profile: {ex.Message}"); }
        }

        public static bool TryStart(string id, Action<TogetherTestLaunch> completed, out string error)
        {
            HotReload.RequireMainThread();
            if (completed == null) throw new ArgumentNullException(nameof(completed));
            error = null;
            if (_starting) error = "A Together test is already starting.";
            else if (string.IsNullOrEmpty(id) || !Profiles.ContainsKey(id)) error = $"Unknown Together test profile '{id}'.";
            if (error != null) return false;
            var profile = Profiles[id];
            _starting = true;
            try { DevelopmentHost.Run(Launch(profile, completed)); }
            catch { _starting = false; throw; }
            return true;
        }

        private static IEnumerator Launch((string Host, string Client, int Port) profile, Action<TogetherTestLaunch> complete)
        {
            Process host = null, client = null;
            string error = null;
            try
            {
                try
                {
                    if (PortInUse(profile.Port)) throw new InvalidOperationException($"UDP port {profile.Port} is already in use.");
                    if (Running(profile.Host, profile.Client)) throw new InvalidOperationException("A game is already open in one of the test directories.");
                    host = Open(profile.Host, profile.Port, host: true);
                }
                catch (Exception ex) { error = ex.GetBaseException().Message; }
                if (host != null)
                {
                    float deadline = Time.realtimeSinceStartup + 25f;
                    while (!host.HasExited && !PortInUse(profile.Port) && Time.realtimeSinceStartup < deadline)
                        yield return new WaitForSecondsRealtime(.15f);
                    try
                    {
                        if (host.HasExited || !PortInUse(profile.Port))
                            throw new InvalidOperationException("The host did not open its Together lobby.");
                        client = Open(profile.Client, profile.Port, host: false);
                    }
                    catch (Exception ex) { error = ex.GetBaseException().Message; }
                }
                if (error != null && host != null && !host.HasExited) host.CloseMainWindow();
            }
            finally { _starting = false; }
            complete(new TogetherTestLaunch(host, client, error));
        }

        private static Process Open(string file, int port, bool host)
        {
            var start = new ProcessStartInfo
            {
                FileName = file,
                WorkingDirectory = Path.GetDirectoryName(file),
                UseShellExecute = false,
                Arguments = "-screen-fullscreen 0 -screen-width 1280 -screen-height 720 -sla-quick-test " +
                    $"--mp-nosteam --mp-ip-port 127.0.0.1:{port} " +
                    (host ? "--mp-starthost --mp-setname SlaTestHost" : "--mp-startclient --mp-setname SlaTestClient")
            };
            // Each child reads its own Doorstop configuration in its prepared game directory.
            foreach (string name in start.EnvironmentVariables.Keys.Cast<string>()
                .Where(key => key.StartsWith("DOORSTOP_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.EnvironmentVariables.Remove(name);
            return Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the game.");
        }

        private static bool Running(string host, string client)
        {
            foreach (var process in Process.GetProcessesByName("CasualtiesUnknown"))
                using (process)
                {
                    string executable;
                    try { executable = process.MainModule?.FileName; }
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if (string.Equals(executable, host, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(executable, client, StringComparison.OrdinalIgnoreCase)) return true;
                }
            return false;
        }

        private static bool PortInUse(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(address => address.Port == port);

        private static string ResolveExecutable(string directory)
        {
            string path = Path.Combine(Path.GetFullPath(directory), "CasualtiesUnknown.exe");
            return File.Exists(path) ? path : throw new FileNotFoundException("No game executable in the selected test directory.", path);
        }
    }
}
