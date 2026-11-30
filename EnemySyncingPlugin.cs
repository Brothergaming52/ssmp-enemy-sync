using System;
using BepInEx;
using EnemySyncing.Client;
using HarmonyLib;

namespace EnemySyncing;

/// <summary>
/// BepInEx entry point: reads the config, applies the game patches and registers the client
/// and server addons with SSMP (SSMP loads addons later, when the main menu first opens).
/// </summary>
[BepInPlugin(Guid, "BasicEnemySync", ClientAddon.AddonVersion)]
[BepInDependency("ssmp", BepInDependency.DependencyFlags.HardDependency)]
public class EnemySyncingPlugin : BaseUnityPlugin {
    public const string Guid = "bg52.enemysync.ssmp";

    private void Awake() {
        Client.Log.Init(Logger);
        ModConfig.Bind(Config);
        ServerAddon.SettingsProvider = ModConfig.HostSettings;

        ApplyPatches();

        try {
            SSMP.Api.Client.ClientAddon.RegisterAddon(new ClientAddon());
            SSMP.Api.Server.ServerAddon.RegisterAddon(new ServerAddon());
            Logger.LogInfo($"Enemy sync {ClientAddon.AddonVersion} registered with SSMP");
        } catch (Exception e) {
            Logger.LogError($"Could not register with SSMP: {e}");
        }
    }

    /// <summary>Applies each patch class on its own, so one failure cannot silently disable the rest.</summary>
    private void ApplyPatches() {
        var harmony = new Harmony(Guid);
        int applied = 0, failed = 0;
        foreach (var type in typeof(EnemySyncingPlugin).Assembly.GetTypes()) {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
            try {
                harmony.CreateClassProcessor(type).Patch();
                applied++;
            } catch (Exception e) {
                failed++;
                Logger.LogError($"Patch {type.Name} failed: {e}");
            }
        }
        if (failed > 0) Logger.LogWarning($"{applied} patches applied, {failed} failed (see errors above)");
        else Logger.LogInfo($"{applied} patches applied");
    }
}
