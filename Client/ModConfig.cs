using BepInEx.Configuration;
using EnemySyncRevamped.Protocol;

namespace EnemySyncRevamped.Client;

/// <summary>
/// BepInEx config (BepInEx/config/leanzo.enemysyncrevamped.cfg). The gameplay values are taken
/// from the host and sent to everyone; the others are per player.
/// </summary>
internal static class ModConfig {
    public static ConfigEntry<float>? ExtraEnemyHealthPerPlayer;
    public static ConfigEntry<bool>? CocoonEnabled;
    public static ConfigEntry<int>? CocoonHealth;
    public static ConfigEntry<int>? ReviveHealth;
    public static ConfigEntry<bool>? BossTargetRotation;
    public static ConfigEntry<bool>? RandomSync;
    public static ConfigEntry<float>? GiveUpHoldSeconds;
    public static ConfigEntry<bool>? VerboseLogging;

    public static void Bind(ConfigFile config) {
        ExtraEnemyHealthPerPlayer = config.Bind("Host Gameplay", "ExtraEnemyHealthPerPlayer", 1f,
            "Extra enemy health for each additional player in the room (1 = two players face twice the health, 0 = no scaling). Taken from the host.");
        CocoonEnabled = config.Bind("Host Gameplay", "CocoonEnabled", true,
            "When a player would die while a teammate is still standing in the room, they become a cocoon that teammates can strike to revive them. Taken from the host.");
        CocoonHealth = config.Bind("Host Gameplay", "CocoonHealth", 25,
            "Damage a cocoon must take from teammates before the player is revived. Taken from the host.");
        ReviveHealth = config.Bind("Host Gameplay", "ReviveHealth", 1,
            "Masks a player has after being revived. Taken from the host.");
        BossTargetRotation = config.Bind("Host Gameplay", "BossTargetRotation", true,
            "Large enemies periodically switch which player they chase. Taken from the host.");
        RandomSync = config.Bind("Host Gameplay", "RandomSync", true,
            "Enemies make the same random choices (attacks, positions, number of minions) on every player's game. Turn off only if an enemy misbehaves with it. Taken from the host.");
        GiveUpHoldSeconds = config.Bind("Player", "GiveUpHoldSeconds", 1.5f,
            "How long to hold the quick map key (or TAB) while downed to give up and respawn.");
        VerboseLogging = config.Bind("Debug", "VerboseLogging", false,
            "Write detailed sync information to the BepInEx log.");

        Log.VerboseEnabled = VerboseLogging.Value;
        VerboseLogging.SettingChanged += (_, _) => Log.VerboseEnabled = VerboseLogging.Value;
    }

    /// <summary>Settings the host sends to every player that joins.</summary>
    public static SyncSettings HostSettings() {
        return new SyncSettings {
            ExtraEnemyHealthPerPlayer = ExtraEnemyHealthPerPlayer?.Value ?? 1f,
            CocoonEnabled = CocoonEnabled?.Value ?? true,
            CocoonHealth = (ushort)Clamp(CocoonHealth?.Value ?? 25, 1, 1000),
            ReviveHealth = (byte)Clamp(ReviveHealth?.Value ?? 1, 1, 50),
            BossTargetRotation = BossTargetRotation?.Value ?? true,
            RandomSync = RandomSync?.Value ?? true
        };
    }

    private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
}
