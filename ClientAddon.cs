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

namespace EnemySyncing;

public class ClientAddon : SSMP.Api.Client.ClientAddon {
    public static ClientAddon? Instance { get; private set; }
    public IClientApi? Api => _clientApi;

    protected override string Name => "EnemySyncingAddon";
    protected override string Version => "1.0.0";
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    private IClientApi? _clientApi;
    private IClientAddonNetworkSender<EnemySyncPacketId>? _clientSender;
    private ushort _localPlayerId = ushort.MaxValue;
    public ushort LocalPlayerId => _localPlayerId;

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
        receiver.RegisterPacketHandler<EnemyChildStatesPacket>(EnemySyncPacketId.EnemyChildStates, HandleEnemyChildStates);
        receiver.RegisterPacketHandler<BossSyncRequestPacket>(EnemySyncPacketId.BossSyncRequest, HandleBossSyncRequest);
        receiver.RegisterPacketHandler<PlayerCocoonPacket>(EnemySyncPacketId.PlayerCocoon, HandlePlayerCocoon);
        receiver.RegisterPacketHandler<CocoonDamagePacket>(EnemySyncPacketId.CocoonDamage, HandleCocoonDamage);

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
        CocoonedPlayers.Clear();
        BossSyncManager.ClearScenePathCache();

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
        _localPlayerId = packet.PlayerId;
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
            EnemySyncPacketId.EnemyChildStates => new EnemyChildStatesPacket(),
            EnemySyncPacketId.BossSyncRequest => new BossSyncRequestPacket(),
            EnemySyncPacketId.PlayerCocoon => new PlayerCocoonPacket(),
            EnemySyncPacketId.CocoonDamage => new CocoonDamagePacket(),
            _ => throw new ArgumentException("Unknown packet ID")
        };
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
            return cachedPrefab;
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
                    exactValid = go;
                }
            }
        }

        var resolved = exactInvalid ?? exactValid;

        // Fallback search: some boss spawns (hazards, projectiles) don't have HealthManager
        // Search all GameObjects to find the prefab in the asset pool
        if (resolved == null) {
            exactInvalid = null;
            exactValid = null;
            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>()) {
                if (go == null) continue;
                string goClean = GetPrefabNameFromName(go.name);
                bool isInvalidScene = !go.scene.IsValid();

                if (go.name == cleanName || goClean == cleanName) {
                    if (isInvalidScene) {
                        exactInvalid = go;
                        break;
                    } else if (exactValid == null) {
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

    public EnemyAvatar? FindEnemyAvatar(string name, bool autoSpawn = false, Vector3? spawnPos = null) {
        if (string.IsNullOrEmpty(name)) return null;
        if (EnemyAvatar.ActiveAvatars.TryGetValue(name, out var avatar) && avatar != null) {
            return avatar;
        }

        foreach (var av in EnemyAvatar.ActiveAvatars.Values) {
            if (av != null && av.gameObject != null) {
                if (av.enemyName == name || av.gameObject.name == name) {
                    return av;
                }
            }
        }

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (scene.IsValid()) {
            foreach (var root in scene.GetRootGameObjects()) {
                if (root == null) continue;
                foreach (var av in root.GetComponentsInChildren<EnemyAvatar>(true)) {
                    if (av != null && av.gameObject != null) {
                        if (av.enemyName == name || av.gameObject.name == name) {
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
            Debug.Log($"[EnemySync] Received BossSyncRequest for '{packet.EnemyName}'. Sending child + FSM states.");
            ea.SendChildStates();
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
            HeroController.instance.acceptingInput = true;

            HeroController.instance.gameObject.layer = originalHeroLayer > 0 ? originalHeroLayer : 9;
            var heroBoxObj = HeroController.instance.transform.Find("HeroBox")?.gameObject;
            if (heroBoxObj != null) {
                heroBoxObj.layer = originalHeroBoxLayer > 0 ? originalHeroBoxLayer : 17;
            }

            foreach (var r in HeroController.instance.GetComponentsInChildren<Renderer>(true)) {
                if (r != null && r.gameObject.name != "LocalCocoonVisual") {
                    r.enabled = originalEnabledRenderers.Contains(r);
                }
            }
            originalEnabledRenderers.Clear();

            if (HeroController.instance.TryGetComponent<Rigidbody2D>(out var rb)) {
                rb.bodyType = RigidbodyType2D.Dynamic;
            }

            var mainCollider = HeroController.instance.GetComponent<Collider2D>();
            if (mainCollider != null) mainCollider.enabled = true;

            var heroBox = HeroController.instance.transform.Find("HeroBox")?.GetComponent<Collider2D>();
            if (heroBox != null) heroBox.enabled = true;

            HeroController.instance.cState.invulnerable = false;
            HeroController.instance.cState.hazardDeath = false;
            HeroController.instance.cState.hazardRespawning = false;
            HeroController.instance.cState.recoiling = false;
            HeroController.instance.cState.transitioning = false;
            HeroController.instance.cState.onGround = true;
            HeroController.instance.RegainControl();

            ResetHeroSpriteFlash();

            if (heal) {
                HeroController.instance.playerData.health = 1;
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

            originalEnabledRenderers.Clear();
            foreach (var r in hc.GetComponentsInChildren<Renderer>(true)) {
                if (r != null && r.gameObject.name != "LocalCocoonVisual") {
                    if (r.enabled) {
                        originalEnabledRenderers.Add(r);
                        r.enabled = false;
                    }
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

    public void SpawnRemoteCocoon(GameObject remotePlayerGo, ushort ownerId) {
        DestroyRemoteCocoon(remotePlayerGo);
        var sprite = GetCocoonSprite();
        if (sprite == null) return;

        foreach (var r in remotePlayerGo.GetComponentsInChildren<Renderer>(true)) {
            if (r.gameObject.name != "RemoteCocoonVisual") {
                r.enabled = false;
            }
        }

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

        foreach (var r in remotePlayerGo.GetComponentsInChildren<Renderer>(true)) {
            r.enabled = true;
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

        var ea = FindEnemyAvatar(packet.EnemyName, autoSpawn: true, spawnPos: pos);
        if (ea != null) {
            if (ea.isBoss) {
                if (ea.isController || (ea.controllerId == LocalPlayerId && LocalPlayerId != ushort.MaxValue)) {
                    // Maintain local boss controller authority!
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
                    if (packet.ControllerId < LocalPlayerId) {
                        Debug.Log($"[EnemySync] Yielding FOV position control of '{packet.EnemyName}' to player {packet.ControllerId} (lower player ID)");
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
            }
        }
    }

    private void HandleEnemyAnimation(EnemyAnimationPacket packet) {
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null && !ea.isController) {
            if (ea.isBoss) {
                if (HeroController.instance != null && HeroController.instance.cState.dead) return;
                if (ea.spawnDelayTimer > 0f) return;
            } else {
                // FOV filtering for puppet enemy animations: only play if within local camera FOV (<= 35 units)
                if (HeroController.instance != null) {
                    float dist = Vector2.Distance(HeroController.instance.transform.position, ea.transform.position);
                    if (dist > 35.0f) return;
                }
            }

            var animator = ea.GetComponent<tk2dSpriteAnimator>();
            if (animator != null) {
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
                        if (packet.ControllerId != LocalPlayerId) {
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
        if (string.IsNullOrEmpty(packet.EnemyName) || DeadEnemies.Contains(packet.EnemyName)) return;
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            if (ea.isBoss) {
                if (HeroController.instance != null && HeroController.instance.cState.dead) return;
                if (ea.spawnDelayTimer > 0f) return;
                if (ea.isController && !packet.FsmName.StartsWith("scene:")) return;
            }
            Vector2 pos = new Vector2(packet.Position.X, packet.Position.Y);
            ea.SetFsmState(packet.FsmName, packet.StateName, pos, packet.ScaleX);
        } else {
            GameObject? targetObj = GameObject.Find(packet.EnemyName);
            if (targetObj == null && packet.FsmName.StartsWith("scene:")) {
                string scenePath = packet.FsmName.Substring(6);
                int colonIdx = scenePath.LastIndexOf(':');
                if (colonIdx > 0) {
                    scenePath = scenePath.Substring(0, colonIdx);
                }
                targetObj = BossSyncManager.FindGameObjectByScenePath(scenePath);
            }
            if (targetObj != null) {
                if (packet.Position != null) {
                    targetObj.transform.position = new Vector3(packet.Position.X, packet.Position.Y, targetObj.transform.position.z);
                    if (targetObj.TryGetComponent<Rigidbody2D>(out var rb)) {
                        rb.position = new Vector2(packet.Position.X, packet.Position.Y);
                    }

                }
                if (packet.ScaleX != 0f) {
                    var ls = targetObj.transform.localScale;
                    targetObj.transform.localScale = new Vector3(packet.ScaleX, ls.y, ls.z);
                }

                string fsmNameOnly = packet.FsmName;
                if (fsmNameOnly.StartsWith("scene:")) {
                    int colonIdx = fsmNameOnly.LastIndexOf(':');
                    if (colonIdx > 0) {
                        fsmNameOnly = fsmNameOnly.Substring(colonIdx + 1);
                    }
                }
                foreach (var fsm in targetObj.GetComponents<PlayMakerFSM>()) {
                    if (fsm != null && (fsm.FsmName == fsmNameOnly || fsmNameOnly.Contains(fsm.FsmName))) {
                        Patch_FsmEnterState.IsRemoteExecuting = true;
                        try {
                            fsm.SetState(packet.StateName);
                        } catch (Exception ex) {
                            Debug.LogWarning($"[EnemySync] Ignored error forcing scene FSM '{fsmNameOnly}' to state '{packet.StateName}': {ex.Message}");
                        } finally {
                            Patch_FsmEnterState.IsRemoteExecuting = false;
                        }
                    }
                }
            }
        }
    }

    private void HandleEnemyChildStates(EnemyChildStatesPacket packet) {
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null && !ea.isController) {
            if (ea.isBoss) {
                if (HeroController.instance != null && HeroController.instance.cState.dead) return;
                if (ea.spawnDelayTimer > 0f) return;
            }
            ea.ApplyChildActiveStates(packet.InactiveChildren);
        }
    }

    private void HandleEnemyTakeDamage(EnemyTakeDamagePacket packet) {
        var ea = FindEnemyAvatar(packet.EnemyName);
        if (ea != null) {
            if (ea.isBoss && ea.spawnDelayTimer > 0f) return;
            var go = ea.gameObject;

            Patches.HealthPatches.IsApplyingRemoteDamage = true;
            try {
                if (ea.isController) {
                    if (go.TryGetComponent<EnemyHitHandler>(out var hitHandler)) {
                        hitHandler.DoNotSend = true;
                    }

                    var hit = new HitInstance {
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
                        IsHeroDamage = true
                    };

                    var hm = go.GetComponent<HealthManager>();
                    if (hm != null) {
                        hm.TakeDamage(hit);
                    } else {
                        go.SendMessage("Hit", hit, SendMessageOptions.DontRequireReceiver);
                    }

                    // Permanent target retention: Controller receiving damage from another player does NOT transfer control to attacker
                } else {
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
                    } catch { }
                }
            } finally {
                Patches.HealthPatches.IsApplyingRemoteDamage = false;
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
            string cleanName = GetPrefabNameFromName(packet.EnemyName);
            foreach (var hmInScene in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None)) {
                if (hmInScene != null && hmInScene.gameObject != null) {
                    if (hmInScene.gameObject.name == packet.EnemyName || GetPrefabNameFromName(hmInScene.gameObject.name) == cleanName || hmInScene.gameObject.name == cleanName) {
                        ea = hmInScene.gameObject.GetComponent<EnemyAvatar>() ?? hmInScene.gameObject.AddComponent<EnemyAvatar>();
                        ea.enemyName = packet.EnemyName;
                        break;
                    }
                }
            }
        }

        bool isBoss = (ea != null && ea.isBoss);
        bool isBossOrHazardOrSummon = isBoss || (ea != null && ea.IsHazardOrSummonOrProjectile()) || packet.EnemyName.Contains("Summon") || packet.EnemyName.Contains("Stalactite") || packet.EnemyName.Contains("_fs_");

        if (!isBossOrHazardOrSummon) {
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
            ea.noRespondCounter = -1f;
            ea.ReEnableFSMs(restoreLastState: false);
            var hm = ea.GetComponent<HealthManager>();
            if (hm != null) {
                hm.hp = 0;
                hm.Die(0f, AttackTypes.Generic, NailElements.None, null, true, 0f, false, false);
            } else {
                ea.gameObject.SetActive(false);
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

        // First, check if a matching enemy already exists natively (spawned by the boss FSM on our side)
        var existingEa = FindEnemyAvatar(packet.PrefabName);
        if (existingEa == null) {
            existingEa = FindEnemyAvatar(packet.UniqueName);
        }

        if (existingEa != null) {
            if (!string.IsNullOrEmpty(packet.UniqueName) && existingEa.enemyName != packet.UniqueName) {
                existingEa.enemyName = packet.UniqueName;
                existingEa.gameObject.name = packet.UniqueName;
            }
            if (spawnerId != ushort.MaxValue) {
                existingEa.SetTargetAndControllerLocal(spawnerId, spawnerId);
                existingEa.ReEnableFSMs();
                Debug.Log($"[EnemySync] Matched existing native minion '{existingEa.enemyName}' to spawner player {spawnerId}");
            }
            Vector3 pos = new Vector3(packet.Position.X, packet.Position.Y, existingEa.transform.position.z);
            existingEa.targetPosition = pos;
            existingEa.transform.position = pos;
            existingEa.gameObject.SetActive(true);
            if (existingEa.TryGetComponent<Rigidbody2D>(out var existingRb)) {
                existingRb.position = pos;
                if (packet.Velocity != null) {
                    existingRb.linearVelocity = new Vector2(packet.Velocity.X, packet.Velocity.Y);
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

        var prefab = FindPrefab(packet.PrefabName);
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
                    // Keep Dynamic with velocity so the summon moves naturally until position sync takes over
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
            ea.targetPosition = spawnPos;
            ea.transform.position = spawnPos;

            if (proj.GetComponentInChildren<HealthManager>(true) != null) {
                if (proj.GetComponent<EnemyHitHandler>() == null) proj.AddComponent<EnemyHitHandler>();
            }

            EnemyAvatar.ActiveAvatars[packet.UniqueName] = ea;

            foreach (var fsm in proj.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (fsm != null && fsm.Fsm != null) {
                    fsm.enabled = true;
                    try {
                        fsm.Fsm.Start();
                    } catch { }
                }
            }

            ea.ReEnableFSMs();
            Debug.Log($"[EnemySync] Instantiated summon/projectile '{packet.UniqueName}' from prefab '{packet.PrefabName}' at {spawnPos}");
        }
    }
}
