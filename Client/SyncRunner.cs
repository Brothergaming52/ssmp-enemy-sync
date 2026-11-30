using System;
using UnityEngine;

namespace EnemySyncRevamped.Client;

/// <summary>Drives the per-frame systems. Each one is isolated so a failure in one cannot stop the others.</summary>
internal sealed class SyncRunner : MonoBehaviour {
    private void Update() {
        Run("hero-gate", HeroGate.MarkIdle);
        Run("enemy-sync", EnemySync.Update);
        Run("local-cocoon", LocalCocoon.Update);
        Run("remote-cocoons", RemoteCocoons.Update);
        Run("boss-nametags", BossTargeting.UpdateNametags);
        Run("cocoon-hud", CocoonHud.Update);
    }

    private void LateUpdate() {
        Run("runtime-spawns", RuntimeSpawns.ProcessQueue);
        Run("local-cocoon-late", LocalCocoon.LateUpdate);
    }

    private static void Run(string name, Action action) {
        try {
            action();
        } catch (Exception e) {
            Log.ErrorOnce(name, e);
        }
    }
}
