using System;
using System.Collections.Generic;
using UnityEngine;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using HarmonyLib;
using GlobalEnums;
using EnemySyncing.Networking;
using EnemySyncing.Components;
using EnemySyncing.Boss;
using EnemySyncing.Patches;

namespace EnemySyncing;

public class ClientAddon : SSMP.Api.Client.ClientAddon {
    public static ClientAddon? Instance { get; private set; }
    public IClientApi? Api => _clientApi;

    protected override string Name => "EnemySyncingAddon";
    protected override string Version => "1.0.1";
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    private IClientApi? _clientApi;
    private IClientAddonNetworkSender<EnemySyncPacketId>? _clientSender;
    private ushort _localPlayerId = ushort.MaxValue;
    public ushort LocalPlayerId => _localPlayerId;

    public ushort SceneOwnerId = ushort.MaxValue;
    public bool IsLocalSceneOwner => (SceneOwnerId == _localPlayerId || SceneOwnerId == ushort.MaxValue || GetPlayersInSceneCount() <= 1);
    public bool IsSceneOwner => IsLocalSceneOwner;

    public int GetPlayersInSceneCount() {
        int count = 1;
        foreach (var p in GetPlayersInScene()) count++;
        return count;
    }

    public readonly Dictionary<string, Vector3> LastKnownPositions = new();
    public readonly Dictionary<string, float> LastKnownScales = new();
    public readonly Dictionary<string, bool> LastKnownActiveStates = new();
    public readonly Dictionary<string, ushort> LastKnownControllers = new();
    public readonly Dictionary<string, ushort> LastKnownTargets = new();

    public readonly Dictionary<string, GameObject> PrefabCache = new();
    public static readonly HashSet<string> FailedPrefabSearches = new();
    public static readonly HashSet<string> DeadEnemies = new();
    public static readonly Dictionary<string, HashSet<string>> SceneDeadEnemies = new();
    public static bool IsApplyingRemoteDeath = false;

    public static bool IsLocalPlayerCocooned = false;
    public static int LocalPlayerCocoonHp = 25;
    public static bool IsSuiciding = false;
    public static Vector3 LocalCocoonSafePosition = Vector3.zero;
    public readonly HashSet<ushort> CocoonedPlayers = new();

    public static int originalHeroLayer = 0;
    public static int originalHeroBoxLayer = 0;
    public static readonly HashSet<Renderer> originalEnabledRenderers = new();

    private GameObject? localCocoonVisual;

    public override void Initialize(IClientApi clientApi) {
        Instance = this;
        _clientApi = clientApi;

        var receiver = clientApi.NetClient.GetNetworkReceiver<EnemySyncPacketId>(this, InstantiatePacket);
        _clientSender = clientApi.NetClient.GetNetworkSender<EnemySyncPacketId>(this);

        receiver.RegisterPacketHandler<EnemyPositionPacket>(EnemySyncPacketId.EnemyPosition, HandleEnemyPosition);
        receiver.RegisterPacketHandler<EnemyAnimationPacket>(EnemySyncPacketId.EnemyAnimation, HandleEnemyAnimation);
        receiver.RegisterPacketHandler<EnemyTargetPacket>(EnemySyncPacketId.EnemyTarget, HandleEnemyTarget);
        receiver.RegisterPacketHandler<EnemyTakeDamagePacket>(EnemySyncPacketId.EnemyTakeDamage, HandleEnemyTakeDamage);
        receiver.RegisterPacketHandler<EnemyHpPacket>(EnemySyncPacketId.EnemyHp, HandleEnemyHp);
        receiver.RegisterPacketHandler<EnemyDiePacket>(EnemySyncPacketId.EnemyDie, HandleEnemyDie);
        receiver.RegisterPacketHandler<SpawnProjectilePacket>(EnemySyncPacketId.SpawnProjectile, HandleSpawnProjectile);
        receiver.RegisterPacketHandler<PlayerIdNotifyPacket>(EnemySyncPacketId.PlayerIdNotify, HandlePlayerIdNotify);
        receiver.RegisterPacketHandler<EnemyFsmStatePacket>(EnemySyncPacketId.EnemyFsmState, HandleEnemyFsmState);
        receiver.RegisterPacketHandler<BossSyncRequestPacket>(EnemySyncPacketId.BossSyncRequest, HandleBossSyncRequest);
        receiver.RegisterPacketHandler<PlayerCocoonPacket>(EnemySyncPacketId.PlayerCocoon, HandlePlayerCocoon);
        receiver.RegisterPacketHandler<CocoonDamagePacket>(EnemySyncPacketId.CocoonDamage, HandleCocoonDamage);
        receiver.RegisterPacketHandler<SceneOwnerNotifyPacket>(EnemySyncPacketId.SceneOwnerNotify, HandleSceneOwnerNotify);
        receiver.RegisterPacketHandler<VerifyEnemyDieRequestPacket>(EnemySyncPacketId.VerifyEnemyDieRequest, HandleVerifyEnemyDieRequest);

        // Client events
        clientApi.ClientManager.ConnectEvent += OnClientConnect;
        clientApi.ClientManager.DisconnectEvent += OnClientDisconnect;

        // Scene changes
        UnityEngine.SceneManagement.SceneManager.activeSceneChanged += OnSceneChanged;

        // Spawn the sync manager to handle cocoon suicide checks, UI, settling & enemy hit handling
        var syncManagerGo = new GameObject("EnemySyncManager");
        UnityEngine.Object.DontDestroyOnLoad(syncManagerGo);
        syncManagerGo.AddComponent<SyncManager>();

        ApplyHarmonyPatches();
    }

    private void ApplyHarmonyPatches() {
        try {
            var harmony = new Harmony("com.ssmp.enemysyncing");
            harmony.PatchAll(typeof(ClientAddon).Assembly);
            Debug.Log("[EnemySync] Harmony patches applied successfully.");
        } catch (Exception ex) {
            Debug.LogError($"[EnemySync] Failed to apply Harmony patches: {ex}");
        }
    }

    public void UnsubscribeFromAllBosses() {
        foreach (var ea in EnemyAvatar.ActiveAvatars.Values) {
            if (ea != null && ea.isBoss) {
                var reqPacket = new BossSyncRequestPacket { EnemyName = ea.enemyName, Subscribe = false };
                SendPacket(EnemySyncPacketId.BossSyncRequest, reqPacket);
                ea.isController = false;
                ea.controllerId = ushort.MaxValue;
                ea.TargetPlayerId = ushort.MaxValue;
            }
        }
    }

    private void OnSceneChanged(UnityEngine.SceneManagement.Scene current, UnityEngine.SceneManagement.Scene next) {
        UnsubscribeFromAllBosses();

        LastKnownControllers.Clear();
        LastKnownTargets.Clear();
        LastKnownPositions.Clear();
        LastKnownScales.Clear();
        LastKnownActiveStates.Clear();
        EnemyAvatar.ActiveAvatars.Clear();
        DeadEnemies.Clear();

        PrefabCache.Clear();
        FailedPrefabSearches.Clear();
        SceneOwnerId = ushort.MaxValue;

        Debug.Log($"[EnemySync] Scene changed to '{next.name}'. Cleared state cache.");
    }

    private void OnClientConnect() {
        _localPlayerId = ushort.MaxValue;
        SendPacket(EnemySyncPacketId.RequestPlayerId, new RequestPlayerIdPacket());
        Debug.Log("[EnemySync] Connected to server. Requested player ID.");
    }

    private void OnClientDisconnect() {
        _localPlayerId = ushort.MaxValue;
        CocoonedPlayers.Clear();
        DeadEnemies.Clear();
        PrefabCache.Clear();
        Debug.Log("[EnemySync] Disconnected from server.");
    }

    private void HandlePlayerIdNotify(PlayerIdNotifyPacket packet) {
        _localPlayerId = packet.AssignedPlayerId;
        Debug.Log($"[EnemySync] Assigned local player ID: {_localPlayerId}");
    }

    private IPacketData InstantiatePacket(EnemySyncPacketId id) {
        return id switch {
            EnemySyncPacketId.EnemyPosition => new PacketDataCollection<EnemyPositionPacket>(),
            EnemySyncPacketId.EnemyAnimation => new EnemyAnimationPacket(),
            EnemySyncPacketId.EnemyTarget => new EnemyTargetPacket(),
            EnemySyncPacketId.EnemyTakeDamage => new EnemyTakeDamagePacket(),
            EnemySyncPacketId.EnemyHp => new EnemyHpPacket(),
            EnemySyncPacketId.EnemyDie => new EnemyDiePacket(),
            EnemySyncPacketId.SpawnProjectile => new SpawnProjectilePacket(),
            EnemySyncPacketId.RequestPlayerId => new RequestPlayerIdPacket(),
            EnemySyncPacketId.PlayerIdNotify => new PlayerIdNotifyPacket(),
            EnemySyncPacketId.EnemyFsmState => new EnemyFsmStatePacket(),
            EnemySyncPacketId.BossSyncRequest => new BossSyncRequestPacket(),
            EnemySyncPacketId.PlayerCocoon => new PlayerCocoonPacket(),
            EnemySyncPacketId.CocoonDamage => new CocoonDamagePacket(),
            EnemySyncPacketId.SceneOwnerNotify => new SceneOwnerNotifyPacket(),
            EnemySyncPacketId.VerifyEnemyDieRequest => new VerifyEnemyDieRequestPacket(),
            _ => throw new ArgumentException("Unknown packet ID")
        };
    }

    private void HandleSceneOwnerNotify(SceneOwnerNotifyPacket packet) {
        SceneOwnerId = packet.SceneOwnerId;
        Debug.Log($"[EnemySync] Scene Owner updated: {SceneOwnerId} (isLocalOwner: {IsLocalSceneOwner})");
    }

    private void HandleVerifyEnemyDieRequest(VerifyEnemyDieRequestPacket packet) {
        if (!IsLocalSceneOwner) return;
        if (string.IsNullOrEmpty(packet.EnemyName)) return;

        Debug.Log($"[EnemySync] Scene Owner verifying death request for '{packet.EnemyName}' from player {packet.RequesterPlayerId}");

        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            var hm = ea.GetComponent<HealthManager>();
            if (hm != null) {
                hm.hp = 0;
            }
        }

        DeadEnemies.Add(packet.EnemyName);
        var activeSceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (!string.IsNullOrEmpty(activeSceneName)) {
            if (!SceneDeadEnemies.TryGetValue(activeSceneName, out var deadSet)) {
                deadSet = new HashSet<string>();
                SceneDeadEnemies[activeSceneName] = deadSet;
            }
            deadSet.Add(packet.EnemyName);
        }

        var diePacket = new EnemyDiePacket {
            EnemyName = packet.EnemyName,
            AttackDirection = packet.AttackDirection,
            AttackType = packet.AttackType
        };
        SendPacket(EnemySyncPacketId.EnemyDie, diePacket);
    }

    public void SendPacket(EnemySyncPacketId packetId, IPacketData packet) {
        if (_clientSender == null) return;
        if (ClientApi == null || ClientApi.NetClient == null || !ClientApi.NetClient.IsConnected) return;

        if (packetId == EnemySyncPacketId.EnemyPosition) {
            _clientSender.SendCollectionData(packetId, (EnemyPositionPacket)packet);
        } else {
            _clientSender.SendSingleData(packetId, packet);
        }
    }

    public IClientPlayer? GetPlayer(ushort id) {
        if (ClientApi == null) return null;
        foreach (var player in ClientApi.ClientManager.Players) {
            if (player.Id == id) return player;
        }
        return null;
    }

    public IEnumerable<IClientPlayer> GetPlayersInScene() {
        if (ClientApi == null) return Array.Empty<IClientPlayer>();
        var list = new List<IClientPlayer>();
        foreach (var player in ClientApi.ClientManager.Players) {
            if (player.IsInLocalScene) {
                list.Add(player);
            }
        }
        return list;
    }

    public static string GetPrefabNameFromName(string name) {
        if (string.IsNullOrEmpty(name)) return "";
        string clean = name.Replace("(Clone)", "").Trim();

        int fsIdx = clean.IndexOf("_fs_", StringComparison.OrdinalIgnoreCase);
        if (fsIdx >= 0) {
            clean = clean.Substring(0, fsIdx);
        }
        int parenIdx = clean.IndexOf(" (");
        if (parenIdx >= 0) {
            clean = clean.Substring(0, parenIdx);
        }
        while (clean.Length > 0 && (char.IsDigit(clean[clean.Length - 1]) || char.IsWhiteSpace(clean[clean.Length - 1]))) {
            clean = clean.Substring(0, clean.Length - 1);
        }
        return clean.Trim();
    }

    public EnemyAvatar? GetActiveBoss() {
        return BossSyncManager.GetActiveBoss();
    }

    public GameObject? FindPrefab(string name) {
        if (string.IsNullOrEmpty(name)) return null;

        string cleanName = GetPrefabNameFromName(name);
        if (string.IsNullOrEmpty(cleanName)) return null;

        if (FailedPrefabSearches.Contains(cleanName)) return null;

        if (PrefabCache.TryGetValue(cleanName, out var cachedPrefab) && cachedPrefab != null) {
            if (cachedPrefab.scene.IsValid()) {
                if (cachedPrefab.TryGetComponent<EnemyAvatar>(out var cachedEa) && cachedEa.isBoss) {
                    PrefabCache.Remove(cleanName);
                } else {
                    return cachedPrefab;
                }
            } else {
                return cachedPrefab;
            }
        }

        GameObject? exactInvalid = null;
        GameObject? exactValid = null;

        // Primary search: look through HealthManager objects (most enemies/summons have one)
        foreach (var hm in Resources.FindObjectsOfTypeAll<HealthManager>()) {
            if (hm == null || hm.gameObject == null) continue;
            var go = hm.gameObject;
            string goClean = GetPrefabNameFromName(go.name);
            bool isInvalidScene = !go.scene.IsValid();

            if (go.name == cleanName || goClean == cleanName) {
                if (isInvalidScene) {
                    exactInvalid = go;
                    break;
                } else if (exactValid == null) {
                    if (go.TryGetComponent<EnemyAvatar>(out var ea) && ea.isBoss) continue;
                    if (hm.hp > 100) continue;
                    exactValid = go;
                }
            }
        }

        var resolved = exactInvalid ?? exactValid;

        // Fallback search: some boss spawns (hazards, projectiles, telegraph indicators) don't have HealthManager
        // Search all GameObjects to find the prefab in the asset pool
        if (resolved == null) {
            exactInvalid = null;
            exactValid = null;
            string cleanLower = cleanName.ToLower();

            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>()) {
                if (go == null) continue;
                string goNameLower = go.name.ToLower();
                string goCleanLower = GetPrefabNameFromName(go.name).ToLower();
                bool isInvalidScene = !go.scene.IsValid();

                bool matches = go.name == cleanName || goCleanLower == cleanLower ||
                               goNameLower.Contains(cleanLower) || cleanLower.Contains(goCleanLower);

                if (matches) {
                    if (isInvalidScene) {
                        exactInvalid = go;
                        break;
                    } else if (exactValid == null) {
                        if (go.TryGetComponent<EnemyAvatar>(out var ea) && ea.isBoss) continue;
                        exactValid = go;
                    }
                }
            }
            resolved = exactInvalid ?? exactValid;
        }

        if (resolved != null) {
            PrefabCache[cleanName] = resolved;
            FailedPrefabSearches.Remove(cleanName);
        } else {
            FailedPrefabSearches.Add(cleanName);
        }
        return resolved;
    }

    public EnemyAvatar? FindEnemyAvatar(string name, bool autoSpawn = false, Vector3? spawnPos = null, bool excludeBosses = false) {
        if (string.IsNullOrEmpty(name)) return null;
        if (EnemyAvatar.ActiveAvatars.TryGetValue(name, out var avatar) && avatar != null) {
            if (excludeBosses && avatar.isBoss) {
                // Skip main scene boss when looking up spawned projectile/clone
            } else {
                return avatar;
            }
        }

        string normTarget = BossSyncManager.NormalizePath(name);

        foreach (var av in EnemyAvatar.ActiveAvatars.Values) {
            if (av != null && av.gameObject != null) {
                if (excludeBosses && av.isBoss) continue;
                if (av.enemyName == name || av.gameObject.name == name) return av;
                if (!string.IsNullOrEmpty(normTarget) && BossSyncManager.NormalizePath(av.enemyName) == normTarget) return av;
            }
        }

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (scene.IsValid()) {
            foreach (var root in scene.GetRootGameObjects()) {
                if (root == null) continue;
                foreach (var av in root.GetComponentsInChildren<EnemyAvatar>(true)) {
                    if (av != null && av.gameObject != null) {
                        if (excludeBosses && av.isBoss) continue;
                        if (av.enemyName == name || av.gameObject.name == name || (!string.IsNullOrEmpty(normTarget) && BossSyncManager.NormalizePath(av.enemyName) == normTarget)) {
                            EnemyAvatar.ActiveAvatars[name] = av;
                            return av;
                        }
                    }
                }
            }
        }

        if (DeadEnemies.Contains(name)) return null;

        if (autoSpawn) {
            if (HeroController.instance == null || HeroController.instance.cState.dead) {
                return null;
            }
            if (!name.Contains("_fs_")) {
                return null;
            }
            string prefabName = GetPrefabNameFromName(name);
            var prefab = FindPrefab(prefabName);
            if (prefab != null) {
                Vector3 pos = spawnPos ?? Vector3.zero;
                var go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
                go.name = name;
                go.SetActive(true);
                if (go.GetComponent<EnemyHitHandler>() == null) go.AddComponent<EnemyHitHandler>();
                var ea = go.GetComponent<EnemyAvatar>() ?? go.AddComponent<EnemyAvatar>();
                ea.enemyName = name;
                ea.targetPosition = pos;
                ea.transform.position = pos;

                ushort spawnerId = ushort.MaxValue;
                if (name.Contains("_fs_")) {
                    string[] parts = name.Split(new[] { "_fs_" }, StringSplitOptions.None);
                    if (parts.Length >= 2) {
                        string[] idParts = parts[1].Split('_');
                        if (idParts.Length >= 1 && ushort.TryParse(idParts[0], out var parsedId)) {
                            spawnerId = parsedId;
                        }
                    }
                }
                if (spawnerId != ushort.MaxValue) {
                    ea.controllerId = spawnerId;
                    ea.TargetPlayerId = spawnerId;
                    ea.isController = (spawnerId == LocalPlayerId);
                }

                ea.ReEnableFSMs();
                EnemyAvatar.ActiveAvatars[name] = ea;
                Debug.Log($"[EnemySync] Auto-spawned missing enemy '{name}' from prefab '{prefabName}' at {pos} (controller: {ea.controllerId})");
                return ea;
            }
        }

        return null;
    }

    private void HandleBossSyncRequest(BossSyncRequestPacket packet) {
        if (string.IsNullOrEmpty(packet.EnemyName)) return;
        if (!packet.Subscribe) return;

        if (DeadEnemies.Contains(packet.EnemyName)) {
            var diePacket = new EnemyDiePacket { EnemyName = packet.EnemyName };
            SendPacket(EnemySyncPacketId.EnemyDie, diePacket);
            return;
        }

        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null && ea.isBoss && ea.isController) {
            Debug.Log($"[EnemySync] Received BossSyncRequest for '{packet.EnemyName}'. Sending FSM states.");
            ea.SendAllFsmStates();
        }
    }

    public static void EnterCocoonState() {
        if (IsLocalPlayerCocooned) return;
        IsLocalPlayerCocooned = true;
        LocalCocoonSafePosition = Vector3.zero;
        LocalPlayerCocoonHp = 25;

        Debug.Log("[EnemySync] Local player entered cocoon state!");

        SetCocoonInputsEnabled(false);

        originalEnabledRenderers.Clear();

        if (HeroController.instance != null) {
            var hc = HeroController.instance;
            hc.RelinquishControl();
            hc.acceptingInput = false;

            if (hc.TryGetComponent<Rigidbody2D>(out var rb)) {
                rb.bodyType = RigidbodyType2D.Dynamic;
            }

            if (hc.cState != null) {
                hc.cState.jumping = false;
                hc.cState.doubleJumping = false;
                hc.cState.dashing = false;
                hc.cState.backDashing = false;
                hc.cState.superDashing = false;
                hc.cState.recoiling = false;
                hc.cState.recoilFrozen = false;
                hc.cState.wallSliding = false;
                hc.cState.touchingWall = false;
            }

            originalHeroLayer = hc.gameObject.layer;
            var heroBoxObj = hc.transform.Find("HeroBox")?.gameObject;
            if (heroBoxObj != null) {
                originalHeroBoxLayer = heroBoxObj.layer;
            }

            // Capture ONLY renderers that are currently enabled before cocooning
            foreach (var r in hc.GetComponentsInChildren<Renderer>(false)) {
                if (r != null && r.enabled && r.gameObject.name != "LocalCocoonVisual") {
                    originalEnabledRenderers.Add(r);
                }
            }
        }

        var cocoonPacket = new PlayerCocoonPacket {
            PlayerId = Instance?.LocalPlayerId ?? ushort.MaxValue,
            IsCocooned = true
        };
        Instance?.SendPacket(EnemySyncPacketId.PlayerCocoon, cocoonPacket);

        Instance?.StartCocoonSettling();
    }

    public static void ExitCocoonState(bool heal) {
        if (!IsLocalPlayerCocooned) return;
        IsLocalPlayerCocooned = false;
        LocalCocoonSafePosition = Vector3.zero;

        SyncManager.Instance?.StopAllCoroutines();

        Debug.Log($"[EnemySync] Local player exited cocoon state (heal={heal})!");

        SetCocoonInputsEnabled(true);

        if (HeroController.instance != null) {
            var hc = HeroController.instance;
            hc.acceptingInput = true;

            hc.gameObject.layer = (originalHeroLayer > 0 && originalHeroLayer != 11) ? originalHeroLayer : 9;
            var heroBoxObj = hc.transform.Find("HeroBox")?.gameObject;
            if (heroBoxObj != null) {
                heroBoxObj.layer = (originalHeroBoxLayer > 0 && originalHeroBoxLayer != 11) ? originalHeroBoxLayer : 17;
            }

            // Restore ONLY the renderers that were originally active before cocooning (prevents dormant glow/aura/flash renderers from turning on)
            if (originalEnabledRenderers.Count > 0) {
                foreach (var r in originalEnabledRenderers) {
                    if (r != null && r.gameObject.name != "LocalCocoonVisual") {
                        r.enabled = true;
                    }
                }
            } else {
                // Safe fallback: enable root hero renderer(s) and nametag only
                var rootRenderer = hc.GetComponent<Renderer>();
                if (rootRenderer != null) rootRenderer.enabled = true;

                var spriteAnim = hc.GetComponent<tk2dSpriteAnimator>() ?? hc.GetComponentInChildren<tk2dSpriteAnimator>();
                if (spriteAnim != null && spriteAnim.TryGetComponent<Renderer>(out var animR)) {
                    animR.enabled = true;
                }

                var username = hc.transform.Find("Username");
                if (username != null) {
                    foreach (var r in username.GetComponentsInChildren<Renderer>(true)) {
                        if (r != null) r.enabled = true;
                    }
                }
            }
            originalEnabledRenderers.Clear();

            if (hc.TryGetComponent<Rigidbody2D>(out var rb)) {
                rb.bodyType = RigidbodyType2D.Dynamic;
            }

            // Re-enable primary colliders on HeroController and HeroBox
            var mainCollider = hc.GetComponent<Collider2D>();
            if (mainCollider != null) mainCollider.enabled = true;

            var heroBox = hc.transform.Find("HeroBox")?.GetComponent<Collider2D>();
            if (heroBox != null) heroBox.enabled = true;

            // Reset damage mode to FULL_DAMAGE (0) via reflection
            try {
                var dmgModeField = typeof(HeroController).GetField("damageMode", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (dmgModeField != null) {
                    dmgModeField.SetValue(hc, 0);
                }
            } catch { }

            hc.cState.invulnerable = false;
            hc.cState.hazardDeath = false;
            hc.cState.hazardRespawning = false;
            hc.cState.recoiling = false;
            hc.cState.transitioning = false;
            hc.cState.onGround = true;
            hc.RegainControl();

            ResetHeroSpriteFlash();

            if (heal) {
                hc.playerData.health = 1;
                try {
                    EventRegister.SendEvent("HP CHANGED");
                    PlayMakerFSM.BroadcastEvent("HP CHANGED");
                } catch { }
            }
        }

        var cocoonPacket = new PlayerCocoonPacket {
            PlayerId = Instance?.LocalPlayerId ?? ushort.MaxValue,
            IsCocooned = false
        };
        Instance?.SendPacket(EnemySyncPacketId.PlayerCocoon, cocoonPacket);

        Instance?.DestroyLocalCocoonVisual();
    }



    public static void SetCocoonInputsEnabled(bool enabled) {
        if (InputHandler.Instance == null || InputHandler.Instance.inputActions == null) return;
        try {
            var actions = InputHandler.Instance.inputActions;
            actions.Jump.Enabled = enabled;
            actions.Evade.Enabled = enabled;
            actions.Dash.Enabled = enabled;
            actions.SuperDash.Enabled = enabled;
            actions.Attack.Enabled = enabled;
            actions.Cast.Enabled = enabled;
            actions.QuickCast.Enabled = enabled;
            actions.Taunt.Enabled = enabled;
            actions.Left.Enabled = enabled;
            actions.Right.Enabled = enabled;
            actions.Up.Enabled = enabled;
            actions.Down.Enabled = enabled;
            actions.OpenInventory.Enabled = enabled;
            actions.OpenInventoryMap.Enabled = enabled;
            actions.OpenInventoryJournal.Enabled = enabled;
            actions.OpenInventoryTools.Enabled = enabled;
            actions.OpenInventoryQuests.Enabled = enabled;
            actions.SwipeInventoryMap.Enabled = enabled;
            actions.SwipeInventoryJournal.Enabled = enabled;
            actions.SwipeInventoryTools.Enabled = enabled;
        } catch (Exception ex) {
            Debug.LogError($"[EnemySync] Failed to modify input actions state: {ex}");
        }
    }

    public static void ResetHeroSpriteFlash() {
        if (HeroController.instance == null) return;
        try {
            var spriteFlash = HeroController.instance.GetComponent<SpriteFlash>();
            if (spriteFlash != null) {
                var cancelMethod = spriteFlash.GetType().GetMethod("CancelFlash", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (cancelMethod != null) {
                    cancelMethod.Invoke(spriteFlash, null);
                } else {
                    var removeFromList = spriteFlash.GetType().GetMethod("removeFromList", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (removeFromList != null) {
                        removeFromList.Invoke(spriteFlash, null);
                    }
                }
                spriteFlash.enabled = false;
                spriteFlash.enabled = true;
            }
        } catch { }
    }

    public static InControl.PlayerAction? GetAction(string name) {
        if (InputHandler.Instance == null || InputHandler.Instance.inputActions == null) return null;
        var actions = InputHandler.Instance.inputActions;

        var field = actions.GetType().GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
        if (field != null) {
            return field.GetValue(actions) as InControl.PlayerAction;
        }

        var prop = actions.GetType().GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
        if (prop != null) {
            return prop.GetValue(actions) as InControl.PlayerAction;
        }

        return null;
    }

    public static InControl.PlayerAction? GetQuickMapAction() {
        return GetAction("quickMap") ?? GetAction("map");
    }

    public static string GetQuickMapButtonName() {
        var action = GetQuickMapAction();
        if (action != null) {
            try {
                bool isController = InputHandler.Instance != null && InputHandler.Instance.lastActiveController == InControl.BindingSourceType.DeviceBindingSource;
                if (isController) {
                    var ctrlBinding = SSMP.Util.KeybindUtil.GetControllerButtonBinding(action);
                    if (ctrlBinding != InControl.InputControlType.None) {
                        return ctrlBinding.ToString();
                    }
                }

                foreach (var binding in action.Bindings) {
                    if (binding == null) continue;
                    if (isController && binding.BindingSourceType == InControl.BindingSourceType.DeviceBindingSource) {
                        return binding.Name;
                    }
                    if (!isController && (binding.BindingSourceType == InControl.BindingSourceType.KeyBindingSource || binding.BindingSourceType == InControl.BindingSourceType.MouseBindingSource)) {
                        return binding.Name;
                    }
                }
                foreach (var b in action.Bindings) {
                    if (b != null && !string.IsNullOrEmpty(b.Name)) return b.Name;
                }
            } catch { }
        }
        return "TAB";
    }

    private void HandlePlayerCocoon(PlayerCocoonPacket packet) {
        if (packet.PlayerId == LocalPlayerId) return;

        if (packet.IsCocooned) {
            CocoonedPlayers.Add(packet.PlayerId);
            var player = GetPlayer(packet.PlayerId);
            if (player != null && player.PlayerObject != null) {
                SpawnRemoteCocoon(player.PlayerObject, player.Id);
            }
        } else {
            CocoonedPlayers.Remove(packet.PlayerId);
            var player = GetPlayer(packet.PlayerId);
            if (player != null && player.PlayerObject != null) {
                DestroyRemoteCocoon(player.PlayerObject);
            }
        }

        if (AreAllPlayersCocooned()) {
            TriggerNativeDeath();
        }
    }

    private void HandleCocoonDamage(CocoonDamagePacket packet) {
        if (packet.TargetPlayerId != LocalPlayerId) return;

        if (IsLocalPlayerCocooned) {
            LocalPlayerCocoonHp -= packet.DamageDealt;
            Debug.Log($"[EnemySync] Local cocoon took damage! HP remaining: {LocalPlayerCocoonHp}");
            if (LocalPlayerCocoonHp <= 0) {
                ExitCocoonState(heal: true);
            }
        }
    }

    public void StartCocoonSettling() {
        SyncManager.Instance?.StopAllCoroutines();
        SyncManager.Instance?.StartCoroutine(SettleCocoonRoutine());
    }

    private System.Collections.IEnumerator SettleCocoonRoutine() {
        var hc = HeroController.instance;

        if (hc != null && hc.TryGetComponent<Rigidbody2D>(out var rInit)) {
            rInit.bodyType = RigidbodyType2D.Dynamic;
        }

        int maxAttempts = 10;
        for (int attempt = 0; attempt < maxAttempts; attempt++) {
            yield return new WaitForSeconds(2.0f);

            if (hc == null || !IsLocalPlayerCocooned) yield break;

            bool inHazard = hc.cState != null && (hc.cState.hazardDeath || hc.cState.hazardRespawning);

            bool isMoving = false;
            if (hc.TryGetComponent<Rigidbody2D>(out var rbCheck)) {
                if (rbCheck.linearVelocity.magnitude > 0.05f) {
                    isMoving = true;
                }
            }

            bool grounded = (hc.cState != null && hc.cState.onGround);

            if (!inHazard && (!isMoving || grounded)) {
                break;
            }
        }

        if (hc != null && IsLocalPlayerCocooned) {
            Vector3 safePos = hc.transform.position;
            try {
                if (hc.playerData != null) {
                    var hazardLoc = hc.playerData.GetVector3("hazardRespawnLocation");
                    if (hazardLoc != Vector3.zero && hc.cState != null && (hc.cState.hazardDeath || hc.cState.hazardRespawning)) {
                        safePos = hazardLoc;
                        hc.transform.position = safePos;
                    }
                }
            } catch { }

            LocalCocoonSafePosition = safePos;

            if (hc.TryGetComponent<Rigidbody2D>(out var rb)) {
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            ResetHeroSpriteFlash();

            foreach (var r in originalEnabledRenderers) {
                if (r != null && r.gameObject.name != "LocalCocoonVisual" && !r.gameObject.name.Contains("Username") && !r.gameObject.name.Contains("Name")) {
                    r.enabled = false;
                }
            }

            SpawnLocalCocoonVisual();
        }
    }

    private static Sprite? _cachedCocoonSprite;
    public static Sprite? GetCocoonSprite() {
        if (_cachedCocoonSprite != null) return _cachedCocoonSprite;
        try {
            var assembly = typeof(ClientAddon).Assembly;
            string? foundName = Array.Find(assembly.GetManifestResourceNames(), name => name.EndsWith("Hornet_death.png"));
            if (foundName != null) {
                using var stream = assembly.GetManifestResourceStream(foundName);
                if (stream != null) {
                    byte[] fileData = new byte[stream.Length];
                    stream.Read(fileData, 0, (int)stream.Length);
                    Texture2D tex = new Texture2D(2, 2);
                    tex.LoadImage(fileData);
                    _cachedCocoonSprite = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                    return _cachedCocoonSprite;
                }
            }
        } catch { }

        Texture2D fallbackTex = new Texture2D(32, 48);
        for (int y = 0; y < 48; y++) {
            for (int x = 0; x < 32; x++) {
                float dx = (x - 16f) / 14f;
                float dy = (y - 24f) / 22f;
                if (dx * dx + dy * dy <= 1f) {
                    fallbackTex.SetPixel(x, y, new Color(0.9f, 0.95f, 1f, 0.85f));
                } else {
                    fallbackTex.SetPixel(x, y, Color.clear);
                }
            }
        }
        fallbackTex.Apply();
        _cachedCocoonSprite = Sprite.Create(fallbackTex, new Rect(0f, 0f, 32f, 48f), new Vector2(0.5f, 0.5f), 100f);
        return _cachedCocoonSprite;
    }

    public void SpawnLocalCocoonVisual() {
        if (localCocoonVisual != null || HeroController.instance == null) return;
        var sprite = GetCocoonSprite();
        if (sprite == null) return;

        localCocoonVisual = new GameObject("LocalCocoonVisual");
        localCocoonVisual.transform.SetParent(HeroController.instance.transform);
        localCocoonVisual.transform.localPosition = new Vector3(0f, 0.5f, -0.05f);
        localCocoonVisual.transform.localScale = new Vector3(1.5f, 1.5f, 1f);

        var sr = localCocoonVisual.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sortingOrder = 30;
    }

    public void DestroyLocalCocoonVisual() {
        if (localCocoonVisual != null) {
            UnityEngine.Object.Destroy(localCocoonVisual);
            localCocoonVisual = null;
        }
    }

    private static readonly Dictionary<GameObject, List<Renderer>> RemotePlayerOriginalRenderers = new Dictionary<GameObject, List<Renderer>>();

    public void SpawnRemoteCocoon(GameObject remotePlayerGo, ushort ownerId) {
        DestroyRemoteCocoon(remotePlayerGo);
        var sprite = GetCocoonSprite();
        if (sprite == null) return;

        var origList = new List<Renderer>();
        foreach (var r in remotePlayerGo.GetComponentsInChildren<Renderer>(false)) {
            if (r != null && r.enabled && r.gameObject.name != "RemoteCocoonVisual" && !r.gameObject.name.Contains("Username") && !r.gameObject.name.Contains("Name")) {
                origList.Add(r);
                r.enabled = false;
            }
        }
        RemotePlayerOriginalRenderers[remotePlayerGo] = origList;

        var remoteCocoon = new GameObject("RemoteCocoonVisual");
        remoteCocoon.transform.SetParent(remotePlayerGo.transform);
        remoteCocoon.transform.localPosition = new Vector3(0f, 0.5f, -0.05f);
        remoteCocoon.transform.localScale = new Vector3(1.5f, 1.5f, 1f);

        var sr = remoteCocoon.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sortingOrder = 30;

        var col = remoteCocoon.AddComponent<BoxCollider2D>();
        col.size = new Vector2(1.2f, 2.0f);
        col.isTrigger = true;
        remoteCocoon.layer = 11;

        var responder = remoteCocoon.AddComponent<RemoteCocoonResponder>();
        responder.OwnerPlayerId = ownerId;
    }

    public void DestroyRemoteCocoon(GameObject remotePlayerGo) {
        var child = remotePlayerGo.transform.Find("RemoteCocoonVisual");
        if (child != null) {
            UnityEngine.Object.Destroy(child.gameObject);
        }

        if (RemotePlayerOriginalRenderers.TryGetValue(remotePlayerGo, out var origList)) {
            foreach (var r in origList) {
                if (r != null) r.enabled = true;
            }
            RemotePlayerOriginalRenderers.Remove(remotePlayerGo);
        } else {
            var rootR = remotePlayerGo.GetComponent<Renderer>();
            if (rootR != null) rootR.enabled = true;
            var spriteAnim = remotePlayerGo.GetComponent<tk2dSpriteAnimator>() ?? remotePlayerGo.GetComponentInChildren<tk2dSpriteAnimator>();
            if (spriteAnim != null && spriteAnim.TryGetComponent<Renderer>(out var animR)) {
                animR.enabled = true;
            }
            var username = remotePlayerGo.transform.Find("Username");
            if (username != null) {
                foreach (var r in username.GetComponentsInChildren<Renderer>(true)) {
                    if (r != null) r.enabled = true;
                }
            }
        }
    }


    public static bool AreAllPlayersCocooned() {
        if (Instance == null || !IsLocalPlayerCocooned) return false;
        var players = Instance.GetPlayersInScene();
        if (!System.Linq.Enumerable.Any(players)) return true;

        foreach (var player in players) {
            if (!Instance.CocoonedPlayers.Contains(player.Id)) {
                return false;
            }
        }
        return true;
    }

    public static void TriggerNativeDeath() {
        if (HeroController.instance == null || HeroController.instance.cState.dead) return;
        Debug.Log("[EnemySync] Triggering native team death.");

        Instance?.UnsubscribeFromAllBosses();

        if (IsLocalPlayerCocooned) {
            ExitCocoonState(heal: false);
        }

        IsSuiciding = true;
        HeroController.instance.TakeDamage(new GameObject("AllCocoonedDeath"), CollisionSide.other, 9999, HazardType.ENEMY);
        IsSuiciding = false;
    }

    public class RemoteCocoonResponder : MonoBehaviour, IHitResponder {
        public ushort OwnerPlayerId;

        public IHitResponder.HitResponse Hit(HitInstance hitInstance) {
            if (!hitInstance.IsHeroDamage) return default;

            var damagePacket = new CocoonDamagePacket {
                TargetPlayerId = OwnerPlayerId,
                DamageDealt = hitInstance.DamageDealt
            };
            Instance?.SendPacket(EnemySyncPacketId.CocoonDamage, damagePacket);

            var effects = GetComponent<EnemyHitEffectsRegular>();
            if (effects != null) {
                effects.ReceiveHitEffect(hitInstance);
            }
            return default;
        }
    }

    private void HandleEnemyPosition(EnemyPositionPacket packet) {
        var pos = new Vector3(packet.Position.X, packet.Position.Y, 0f);
        LastKnownPositions[packet.EnemyName] = pos;
        LastKnownScales[packet.EnemyName] = packet.ScaleX;
        LastKnownActiveStates[packet.EnemyName] = packet.Active;
        LastKnownControllers[packet.EnemyName] = packet.ControllerId;

        var ea = FindEnemyAvatar(packet.EnemyName, autoSpawn: false);
        if (ea != null) {
            if (ea.isBoss || ea.enemyName.Contains("_fs_") || ea.IsHazardOrSummonOrProjectile()) {
                if (ea.isController || (ea.controllerId == LocalPlayerId && LocalPlayerId != ushort.MaxValue)) {
                    // Maintain local controller authority if we are the spawner!
                } else if (ea.controllerId != packet.ControllerId) {
                    ea.SetTargetAndControllerLocal(packet.ControllerId, packet.ControllerId);
                }
            } else {
                if (ea.controllerId == ushort.MaxValue && packet.ControllerId != ushort.MaxValue) {
                    ea.SetTargetAndControllerLocal(packet.ControllerId, packet.ControllerId);
                } else if (ea.TargetPlayerId != ushort.MaxValue) {
                    if (ea.controllerId != ea.TargetPlayerId) {
                        ea.SetTargetAndControllerLocal(ea.TargetPlayerId, ea.TargetPlayerId);
                    }
                } else if (ea.isController && LocalPlayerId != ushort.MaxValue && packet.ControllerId != LocalPlayerId) {
                    float localDist = HeroController.instance != null ? Vector3.Distance(ea.transform.position, HeroController.instance.transform.position) : 999f;
                    var remotePlayer = GetPlayer(packet.ControllerId);
                    float remoteDist = (remotePlayer != null && remotePlayer.PlayerObject != null) ? Vector3.Distance(ea.transform.position, remotePlayer.PlayerObject.transform.position) : 999f;

                    if (remoteDist < localDist - 5.0f) {
                        Debug.Log($"[EnemySync] Yielding FOV position control of '{packet.EnemyName}' to closer player {packet.ControllerId}");
                        ea.SetTargetAndControllerLocal(ushort.MaxValue, packet.ControllerId);
                    }
                } else if (!ea.isController && ea.controllerId != packet.ControllerId) {
                    ea.SetTargetAndControllerLocal(ushort.MaxValue, packet.ControllerId);
                }
            }

            if (ea.isBoss) {
                if (HeroController.instance != null && HeroController.instance.cState.dead) return;
                if (ea.spawnDelayTimer > 0f) return;
            }

            if (!ea.isController) {
                ea.UpdatePosition(pos);
                ea.targetScaleX = packet.ScaleX;
                ea.targetActive = packet.Active;
                if (ea.gameObject.activeSelf != packet.Active) {
                    ea.gameObject.SetActive(packet.Active);
                }
                if (!packet.Active && packet.EnemyName.Contains("_fs_")) {
                    UnityEngine.Object.Destroy(ea.gameObject, 0.5f);
                }
            }
        }
    }

    private void HandleEnemyAnimation(EnemyAnimationPacket packet) {
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null && !ea.isController) {
            if (ea.isBoss || ea.IsHazardOrSummonOrProjectile()) {
                if (HeroController.instance != null && HeroController.instance.cState.dead) return;
                if (ea.spawnDelayTimer > 0f) return;
            } else {
                // FOV filtering for puppet enemy animations: only play if within local camera FOV (<= 35 units)
                if (HeroController.instance != null) {
                    float dist = Vector2.Distance(HeroController.instance.transform.position, ea.transform.position);
                    if (dist > 35.0f) return;
                }
            }

            var animator = ea.GetComponent<tk2dSpriteAnimator>() ?? ea.GetComponentInChildren<tk2dSpriteAnimator>(true);
            if (animator != null && animator.Library != null) {
                var clip = animator.Library.GetClipByName(packet.ClipName);
                if (clip != null) {
                    animator.Play(clip);
                } else {
                    animator.Play(packet.ClipName);
                }
            }
        }
    }

    private void HandleEnemyTarget(EnemyTargetPacket packet) {
        LastKnownControllers[packet.EnemyName] = packet.ControllerId;
        LastKnownTargets[packet.EnemyName] = packet.TargetPlayerId;

        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            if (ea.IsHazardOrSummonOrProjectile() && !ea.isBoss) {
                ea.SetTargetAndControllerLocal(packet.TargetPlayerId, packet.ControllerId);
                return;
            }

            if (ea.isBoss) {
                if (ea.isController && ea.controllerId == LocalPlayerId && packet.ControllerId != LocalPlayerId) {
                    ushort winnerId = System.Math.Min(LocalPlayerId, packet.ControllerId);
                    if (LocalPlayerId == winnerId) {
                        Debug.Log($"[EnemySync] Local player {LocalPlayerId} won boss claim tie-break for '{packet.EnemyName}'. Retaining control.");
                        var confirmPacket = new EnemyTargetPacket {
                            EnemyName = packet.EnemyName,
                            TargetPlayerId = ea.TargetPlayerId,
                            ControllerId = LocalPlayerId
                        };
                        SendPacket(EnemySyncPacketId.EnemyTarget, confirmPacket);
                        return;
                    } else {
                        Debug.Log($"[EnemySync] Local player {LocalPlayerId} lost boss claim tie-break for '{packet.EnemyName}' to player {packet.ControllerId}. Yielding control.");
                        ea.SetTargetAndControllerLocal(packet.TargetPlayerId, packet.ControllerId);
                        return;
                    }
                }
            }

            if (!ea.isBoss && !ea.IsHazardOrSummonOrProjectile()) {
                if (ea.TargetPlayerId == LocalPlayerId && LocalPlayerId != ushort.MaxValue && packet.TargetPlayerId != LocalPlayerId) {
                    if (HeroController.instance != null && !ea.IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
                        if (packet.ControllerId != LocalPlayerId && (UnityEngine.Time.time - ea.lastTargetConfirmTime > 2.0f)) {
                            ea.lastTargetConfirmTime = UnityEngine.Time.time;
                            var confirmPacket = new EnemyTargetPacket {
                                EnemyName = packet.EnemyName,
                                TargetPlayerId = LocalPlayerId,
                                ControllerId = LocalPlayerId
                            };
                            SendPacket(EnemySyncPacketId.EnemyTarget, confirmPacket);
                        }
                        return;
                    }
                }

                if (ea.isController && ea.controllerId == LocalPlayerId && packet.ControllerId != LocalPlayerId) {
                    Debug.Log($"[EnemySync] Yielding control of '{packet.EnemyName}' to new controller {packet.ControllerId}");
                }
            }
            ea.SetTargetAndControllerLocal(packet.TargetPlayerId, packet.ControllerId);
        }
    }

    private void HandleEnemyFsmState(EnemyFsmStatePacket packet) {
        if (string.IsNullOrEmpty(packet.EnemyName) || string.IsNullOrEmpty(packet.FsmName) || DeadEnemies.Contains(packet.EnemyName)) return;

        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            if (ea.isBoss) {
                if (HeroController.instance != null && HeroController.instance.cState.dead) return;
                ea.spawnDelayTimer = 0f;
                ea.hasStartedMovingNatively = true;
                if (ea.isController) return;
            }
            Vector2 pos = new Vector2(packet.Position.X, packet.Position.Y);
            ea.SetFsmState(packet.FsmName, packet.StateName, pos, packet.ScaleX);
        }
    }

    private void HandleEnemyTakeDamage(EnemyTakeDamagePacket packet) {
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            if (ea.isBoss && ea.spawnDelayTimer > 0f) return;
            var go = ea.gameObject;

            if (ea.isController) {
                // --- Controller: Apply damage via native HealthManager with suppression flag ---
                // This ensures PlayMaker FSM phase transitions and death events fire natively while preventing double-broadcast loops.
                var hm = go.GetComponent<HealthManager>();
                if (hm != null) {
                    var visualHit = new HitInstance {
                        Source = go,
                        DamageDealt = packet.DamageDealt,
                        Direction = packet.Direction,
                        AttackType = (AttackTypes)packet.AttackType,
                        Multiplier = packet.Multiplier,
                        MagnitudeMultiplier = packet.MagnitudeMultiplier,
                        NailElement = (NailElements)packet.NailElement,
                        NonLethal = packet.NonLethal,
                        CriticalHit = packet.CriticalHit,
                        CanWeakHit = packet.CanWeakHit,
                        DamageScalingLevel = packet.DamageScalingLevel,
                        SpecialType = (SpecialTypes)packet.SpecialType,
                        IsHeroDamage = false
                    };

                    if (go.TryGetComponent<EnemyHitHandler>(out var hitHandler)) {
                        hitHandler.SuppressNextHpSync = true;
                    }

                    HealthPatches.IsApplyingRemoteDamage = true;
                    try {
                        hm.TakeDamage(visualHit);
                    } catch { }
                    finally {
                        HealthPatches.IsApplyingRemoteDamage = false;
                    }

                    var hpPacket = new EnemyHpPacket {
                        EnemyName = !string.IsNullOrEmpty(ea.enemyName) ? ea.enemyName : go.name,
                        Hp = hm.hp
                    };
                    SendPacket(EnemySyncPacketId.EnemyHp, hpPacket);
                }
            } else {
                // --- Puppet: Only apply visual effects ---
                // Do NOT call hm.TakeDamage() or go.SendMessage("Hit") on puppets.
                // HP is updated authoritatively by the controller via EnemyHpPacket.
                try {
                    var hitEffects = go.GetComponent<EnemyHitEffectsRegular>();
                    if (hitEffects != null) {
                        var visualHit = new HitInstance {
                            Source = go,
                            DamageDealt = 0,
                            Direction = packet.Direction,
                            AttackType = (AttackTypes)packet.AttackType,
                            IsHeroDamage = true
                        };
                        hitEffects.ReceiveHitEffect(visualHit);
                    }
                    var spriteFlash = go.GetComponent<SpriteFlash>() ?? go.GetComponentInChildren<SpriteFlash>(true);
                    if (spriteFlash != null) {
                        var flashMethod = spriteFlash.GetType().GetMethod("flashWhiteQuick", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) ??
                                          spriteFlash.GetType().GetMethod("flashArmoured", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (flashMethod != null) {
                            flashMethod.Invoke(spriteFlash, null);
                        } else {
                            spriteFlash.flashInfected();
                        }
                    }
                } catch { }
            }
        }
    }

    private void HandleEnemyHp(EnemyHpPacket packet) {
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            if (ea.isBoss || !ea.isController) {
                if (ea.isBoss && ea.spawnDelayTimer > 0f) return;
                var hm = ea.GetComponent<HealthManager>();
                if (hm != null) {
                    hm.hp = packet.Hp;
                    if (packet.Hp <= 0) {
                        HandleEnemyDie(new EnemyDiePacket { EnemyName = packet.EnemyName });
                    }
                }
            }
        }
    }

    private void HandleEnemyDie(EnemyDiePacket packet) {
        if (string.IsNullOrEmpty(packet.EnemyName)) return;
        Debug.Log($"[EnemySync] Received Die update for '{packet.EnemyName}'");

        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea == null) {
            string normTarget = BossSyncManager.NormalizePath(packet.EnemyName);
            foreach (var hmInScene in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None)) {
                if (hmInScene != null && hmInScene.gameObject != null && hmInScene.gameObject.activeInHierarchy) {
                    string scenePath = BossSyncManager.GetFullScenePath(hmInScene.transform);
                    string normScenePath = BossSyncManager.NormalizePath(scenePath);
                    if (hmInScene.gameObject.name == packet.EnemyName || scenePath == packet.EnemyName || (!string.IsNullOrEmpty(normTarget) && normScenePath == normTarget)) {
                        ea = hmInScene.gameObject.GetComponent<EnemyAvatar>() ?? hmInScene.gameObject.AddComponent<EnemyAvatar>();
                        ea.enemyName = packet.EnemyName;
                        break;
                    }
                }
            }
        }

        if (ea != null && !ea.gameObject.activeInHierarchy) {
            Debug.Log($"[EnemySync] Ignored Die update for '{packet.EnemyName}' because matching scene object is inactive (dormant / future wave enemy).");
            return;
        }

        bool isBossOrHazardOrSummon = (ea != null && (ea.isBoss || ea.IsHazardOrSummonOrProjectile())) || packet.EnemyName.Contains("_fs_");
        bool isBattleEnemy = packet.EnemyName.StartsWith("scene:") || (ea != null && (ea.enemyName.StartsWith("scene:") || ea.enemyName.ToLower().Contains("battle") || ea.enemyName.ToLower().Contains("wave")));

        if (!isBossOrHazardOrSummon && !isBattleEnemy) {
            DeadEnemies.Add(packet.EnemyName);
            var activeSceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (!string.IsNullOrEmpty(activeSceneName)) {
                if (!SceneDeadEnemies.TryGetValue(activeSceneName, out var deadSet)) {
                    deadSet = new HashSet<string>();
                    SceneDeadEnemies[activeSceneName] = deadSet;
                }
                deadSet.Add(packet.EnemyName);
            }
        }

        if (ea != null && !ea.isController) {
            IsApplyingRemoteDeath = true;
            try {
                ea.noRespondCounter = -1f;
                ea.ReEnableFSMs(restoreLastState: false);
                var hm = ea.GetComponent<HealthManager>();
                if (hm != null) {
                    hm.hp = 0;
                    float? dir = packet.AttackDirection != 0f ? packet.AttackDirection : (float?)null;
                    AttackTypes atkType = (packet.AttackType >= 0 && packet.AttackType <= 10) ? (AttackTypes)packet.AttackType : AttackTypes.Generic;
                    try {
                        hm.Die(dir, atkType, NailElements.None, null, true, 1f, false, false);
                    } catch (Exception ex) {
                        Debug.LogWarning($"[EnemySync] Exception in remote hm.Die for '{packet.EnemyName}': {ex.Message}");
                    }

                    if (packet.HasCorpseSnapshot) {
                        var rb = ea.GetComponent<Rigidbody2D>() ?? ea.GetComponentInChildren<Rigidbody2D>();
                        if (rb != null) {
                            rb.simulated = true;
                            rb.bodyType = RigidbodyType2D.Kinematic; // allow initial snap then dynamic
                            rb.position = new Vector2(packet.CorpsePosition.X, packet.CorpsePosition.Y);
                            rb.rotation = packet.CorpseRotation;
                            rb.bodyType = RigidbodyType2D.Dynamic;
                            rb.linearVelocity = new Vector2(packet.CorpseVelocity.X, packet.CorpseVelocity.Y);
                        }
                    }
                } else {
                    ea.gameObject.SetActive(false);
                }
            } finally {
                IsApplyingRemoteDeath = false;
            }
        }
    }

    private void HandleSpawnProjectile(SpawnProjectilePacket packet) {
        if (string.IsNullOrEmpty(packet.PrefabName) || string.IsNullOrEmpty(packet.UniqueName) || DeadEnemies.Contains(packet.UniqueName)) return;

        ushort spawnerId = ushort.MaxValue;
        if (packet.UniqueName.Contains("_fs_")) {
            string[] parts = packet.UniqueName.Split(new[] { "_fs_" }, StringSplitOptions.None);
            if (parts.Length >= 2) {
                string[] idParts = parts[1].Split('_');
                if (idParts.Length >= 1 && ushort.TryParse(idParts[0], out var parsedId)) {
                    spawnerId = parsedId;
                }
            }
        }

        // 1. First check if an avatar with this EXACT UniqueName already exists (e.g. updating an active clone)
        var existingEa = FindEnemyAvatar(packet.UniqueName, excludeBosses: true);
        if (existingEa != null && !existingEa.isBoss) {
            Vector3 pos = new Vector3(packet.Position.X, packet.Position.Y, existingEa.transform.position.z);
            existingEa.targetPosition = pos;
            existingEa.transform.position = pos;
            existingEa.transform.rotation = Quaternion.Euler(new Vector3(packet.Rotation.X, packet.Rotation.Y, packet.Rotation.Z));
            var ls = existingEa.transform.localScale;
            existingEa.transform.localScale = new Vector3(packet.ScaleX, ls.y, ls.z);
            existingEa.gameObject.SetActive(true);
            if (existingEa.TryGetComponent<Rigidbody2D>(out var existingRb)) {
                existingRb.position = pos;
                if (packet.Velocity != null) {
                    existingRb.linearVelocity = new Vector2(packet.Velocity.X, packet.Velocity.Y);
                }
            }
            if (!string.IsNullOrEmpty(packet.ClipName)) {
                var anim = existingEa.GetComponent<tk2dSpriteAnimator>() ?? existingEa.GetComponentInChildren<tk2dSpriteAnimator>(true);
                if (anim != null) {
                    var clip = anim.Library != null ? anim.Library.GetClipByName(packet.ClipName) : null;
                    if (clip != null) anim.Play(clip); else anim.Play(packet.ClipName);
                }
            }
            return;
        }

        LastKnownPositions[packet.UniqueName] = new Vector3(packet.Position.X, packet.Position.Y, 0f);
        LastKnownActiveStates[packet.UniqueName] = true;
        if (spawnerId != ushort.MaxValue) {
            LastKnownControllers[packet.UniqueName] = spawnerId;
            LastKnownTargets[packet.UniqueName] = spawnerId;
        }

        // 2. New spawn: find prefab template (from FindPrefab or any existing scene instance)
        var prefab = FindPrefab(packet.PrefabName);
        if (prefab == null) {
            var templateEa = FindEnemyAvatar(packet.PrefabName, excludeBosses: true);
            if (templateEa != null) {
                prefab = templateEa.gameObject;
            }
        }
        if (prefab != null) {
            Vector3 spawnPos = new Vector3(packet.Position.X, packet.Position.Y, 0f);
            Quaternion rot = Quaternion.Euler(new Vector3(packet.Rotation.X, packet.Rotation.Y, packet.Rotation.Z));
            
            GameObject proj;
            try {
                proj = UnityEngine.Object.Instantiate(prefab, spawnPos, rot);
            } catch {
                try {
                    proj = UnityEngine.Object.Instantiate(prefab);
                    proj.transform.position = spawnPos;
                    proj.transform.rotation = rot;
                } catch (Exception ex) {
                    Debug.LogWarning($"[EnemySync] Failed to instantiate projectile prefab '{packet.PrefabName}': {ex.Message}");
                    return;
                }
            }
            proj.name = packet.UniqueName;
            var projLs = proj.transform.localScale;
            proj.transform.localScale = new Vector3(packet.ScaleX, projLs.y, projLs.z);

            proj.SetActive(true);
            foreach (var tr in proj.GetComponentsInChildren<Transform>(true)) {
                if (tr != null) tr.gameObject.SetActive(true);
            }
            foreach (var r in proj.GetComponentsInChildren<Renderer>(true)) {
                if (r != null) r.enabled = true;
            }

            var rb = proj.GetComponent<Rigidbody2D>();
            if (rb != null) {
                if (packet.Velocity != null && (packet.Velocity.X != 0f || packet.Velocity.Y != 0f)) {
                    rb.linearVelocity = new Vector2(packet.Velocity.X, packet.Velocity.Y);
                } else {
                    rb.bodyType = RigidbodyType2D.Kinematic;
                }
            }

            var ea = proj.GetComponent<EnemyAvatar>() ?? proj.AddComponent<EnemyAvatar>();
            ea.enemyName = packet.UniqueName;
            ea.controllerId = spawnerId;
            ea.TargetPlayerId = spawnerId;
            ea.isController = (spawnerId != ushort.MaxValue && spawnerId == LocalPlayerId);
            ea.isBoss = false; // Synced clones/projectiles are NEVER main scene bosses!
            ea.targetPosition = spawnPos;
            ea.transform.position = spawnPos;
            ea.targetActive = true; // Ensure spawned telegraphs & hazards are ACTIVE immediately on puppet screens!
            ea.hasStartedMovingNatively = true;
            proj.SetActive(true);

            if (!ea.isController) {
                // On puppet clients, disable direct DamageHero on spawned clones so ghost/cloned triggers don't deal duplicate damage!
                foreach (var dh in proj.GetComponentsInChildren<DamageHero>(true)) {
                    if (dh != null) dh.enabled = false;
                }
                foreach (var col in proj.GetComponentsInChildren<Collider2D>(true)) {
                    if (col != null && col.isTrigger) col.enabled = false;
                }
            }

            if (proj.GetComponentInChildren<HealthManager>(true) != null) {
                if (proj.GetComponent<EnemyHitHandler>() == null) proj.AddComponent<EnemyHitHandler>();
            }

            EnemyAvatar.ActiveAvatars[packet.UniqueName] = ea;

            foreach (var fsm in proj.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (fsm != null && fsm.Fsm != null) {
                    if (ea.isController) {
                        fsm.enabled = true;
                        try {
                            fsm.Fsm.Start();
                        } catch { }
                    } else {
                        // On puppets, disable native combat/collision FSMs so the projectile doesn't explode prematurely on spawner
                        fsm.enabled = false;
                    }
                }
            }

            if (!string.IsNullOrEmpty(packet.ClipName)) {
                var anim = proj.GetComponent<tk2dSpriteAnimator>() ?? proj.GetComponentInChildren<tk2dSpriteAnimator>(true);
                if (anim != null) {
                    var clip = anim.Library != null ? anim.Library.GetClipByName(packet.ClipName) : null;
                    if (clip != null) anim.Play(clip); else anim.Play(packet.ClipName);
                }
            }

            if (ea.isController) {
                ea.ReEnableFSMs();
            }
            if (!ea.isController && packet.UniqueName.Contains("_fs_")) {
                UnityEngine.Object.Destroy(proj, 12f);
            }
            Debug.Log($"[EnemySync] Instantiated summon/projectile '{packet.UniqueName}' from prefab '{packet.PrefabName}' at {spawnPos} (ScaleX: {packet.ScaleX}, Clip: '{packet.ClipName}')");
        }
    }

}

