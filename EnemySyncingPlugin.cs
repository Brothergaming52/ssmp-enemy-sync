using BepInEx;

namespace EnemySyncing;

/// <summary>
/// BepInEx plugin entry point for the Enemy Syncing addon.
/// Registers the client and server addons with SSMP so the DLL can live in its own
/// BepInEx plugins subfolder instead of needing to be placed next to SSMP.dll.
/// </summary>
[BepInPlugin("bg52.enemysync.ssmp", "BasicEnemySync", "1.0.1")]
[BepInDependency("ssmp", BepInDependency.DependencyFlags.SoftDependency)]
public class EnemySyncingPlugin : BaseUnityPlugin {
    private void Awake() {
        try {
            SSMP.Api.Client.ClientAddon.RegisterAddon(new ClientAddon());
            Logger.LogInfo("[EnemySync] ClientAddon registered successfully.");
        } catch (System.Exception ex) {
            Logger.LogWarning($"[EnemySync] ClientAddon registration warning: {ex.Message}");
        }

        try {
            SSMP.Api.Server.ServerAddon.RegisterAddon(new ServerAddon());
            Logger.LogInfo("[EnemySync] ServerAddon registered successfully.");
        } catch (System.Exception ex) {
            Logger.LogWarning($"[EnemySync] ServerAddon registration warning: {ex.Message}");
        }

        Logger.LogInfo("[EnemySync] Plugin loaded. Client and Server addons registered with SSMP.");
    }
}
