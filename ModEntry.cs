using System;
using UnityEngine;

namespace AIBridge
{
    /// <summary>
    /// AI Bridge: exposes a local HTTP API (127.0.0.1) that lets an external
    /// AI companion read live game state and execute in-game actions.
    /// Official mod API + network capability only.
    /// </summary>
    public class ModEntry : IMod
    {
        public const string MOD_ID = "ai_bridge";
        public const int DEFAULT_PORT = 39777;

        private ModLog log;
        private BridgeServer server;
        private ConfigEntry<int> portEntry;
        private ConfigEntry<bool> enabledEntry;

        public static ModLog StaticLog { get; private set; }

        public void Init(ModManifest manifest)
        {
            log = new ModLog(manifest);
            StaticLog = log;

            ModConfig config = ModHelper.GetConfig(manifest.ID);
            enabledEntry = config.Define("server_enabled", true, "General",
                () => "Enable HTTP bridge",
                tooltip: () => "Run the local API server while the game is running.");
            portEntry = config.Define("port", DEFAULT_PORT, "General",
                () => "API port",
                tooltip: () => "Local TCP port the bridge listens on (127.0.0.1 only).",
                requiresRestart: true);

            log.Log("AI Bridge initialized.");
        }

        public void OnEnable()
        {
            if (enabledEntry.Value)
                StartServer();
            enabledEntry.OnChanged += OnServerToggled;
        }

        public void OnDisable()
        {
            enabledEntry.OnChanged -= OnServerToggled;
            StopServer();
        }

        private void OnServerToggled(bool on)
        {
            if (on) StartServer();
            else StopServer();
        }

        private void StartServer()
        {
            try
            {
                if (server != null) return;
                server = new BridgeServer(portEntry.Value, log);
                server.Start();
            }
            catch (Exception e)
            {
                log.Error("Failed to start bridge server: " + e);
                server = null;
            }
        }

        private void StopServer()
        {
            try { server?.Stop(); }
            catch (Exception e) { log.Warning("Error stopping server: " + e.Message); }
            server = null;
        }
    }
}
