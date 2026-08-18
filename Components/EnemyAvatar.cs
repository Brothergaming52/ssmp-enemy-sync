using System;
using System.Collections.Generic;
using UnityEngine;
using SSMP.Math;
using Math_Vector2 = SSMP.Math.Vector2;
using Math_Vector3 = SSMP.Math.Vector3;
using EnemySyncing.Networking;
using EnemySyncing.Boss;

using Vector2 = UnityEngine.Vector2;
using Vector3 = UnityEngine.Vector3;

namespace EnemySyncing.Components;

public class EnemyAvatar : MonoBehaviour {
    public static readonly Dictionary<string, EnemyAvatar> ActiveAvatars = new Dictionary<string, EnemyAvatar>();

    public bool isController;
    public bool isBoss;
    private string _enemyName = string.Empty;
    public string enemyName {
        get => _enemyName;
        set {
            if (_enemyName != value) {
                if (!string.IsNullOrEmpty(_enemyName) && ActiveAvatars.TryGetValue(_enemyName, out var ea) && ea == this) {
                    ActiveAvatars.Remove(_enemyName);
                }
                _enemyName = value;
                if (!string.IsNullOrEmpty(_enemyName)) {
                    ActiveAvatars[_enemyName] = this;
                }
            }
        }
    }

    private void OnDestroy() {
        if (isController && (enemyName.Contains("_fs_") || IsHazardOrSummonOrProjectile())) {
            var posPacket = new EnemyPositionPacket {
                EnemyName = enemyName,
                Position = new Math_Vector2(transform.position.x, transform.position.y),
                ScaleX = transform.localScale.x,
                Active = false,
                ControllerId = controllerId
            };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyPosition, posPacket);

            var diePacket = new EnemyDiePacket {
                EnemyName = enemyName
            };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyDie, diePacket);
        }

        if (!string.IsNullOrEmpty(_enemyName)) {
            if (ActiveAvatars.TryGetValue(_enemyName, out var ea) && ea == this) {
                ActiveAvatars.Remove(_enemyName);
            }
            if (ClientAddon.Instance != null) {
                ClientAddon.Instance.LastKnownPositions.Remove(_enemyName);
                ClientAddon.Instance.LastKnownScales.Remove(_enemyName);
                ClientAddon.Instance.LastKnownActiveStates.Remove(_enemyName);
                ClientAddon.Instance.LastKnownControllers.Remove(_enemyName);
                ClientAddon.Instance.LastKnownTargets.Remove(_enemyName);
            }
        }
    }


    private void OnEnable() {
        lastSentActiveState = null;
        lastSentPosition = null;
        puppetSpawnTime = Time.time;
    }

    private void OnDisable() {
        if (isController) {
            var posPacket = new EnemyPositionPacket {
                EnemyName = enemyName,
                Position = new Math_Vector2(transform.position.x, transform.position.y),
                ScaleX = transform.localScale.x,
                Active = false,
                ControllerId = controllerId
            };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyPosition, posPacket);
            lastSentActiveState = false;
        }
    }

    public ushort controllerId = ushort.MaxValue;
    public GameObject? TargetPlayer;
    public ushort TargetPlayerId = ushort.MaxValue;

    public Vector3 targetPosition;
    public float targetScaleX = 1f;
    public bool targetActive = true;

    public float lerpSpeed = 10f;
    public float noRespondCounter = 0f;

    public float spawnDelayTimer = 0f;
    private readonly Dictionary<string, string> lastSentFsmStates = new Dictionary<string, string>();

    private bool fsmDisabledForPuppet = false;
    private bool wasController = false;
    private bool hasSentSyncRequest = false;
    private Vector3 spawnPosition;
    private bool isSpawnPositionCaptured = false;
    public Vector3 originalScenePosition;
    public bool hasOriginalScenePosition = false;
    public float lastPosUpdateReceivedTime = 0f;
    private float settleTimer = 0.5f;

    private string puppetControlFsmState = "";
    public float puppetSpawnTime = 0f;

    private float migrationCooldown = 0f;
    private const float MigrationCooldownDuration = 5f;

    public bool hasStartedMovingNatively = false;
    private const float MaxTimerStep = 0.1f;

    private HealthManager? hm;
    private Rigidbody2D? rb;
    private RigidbodyType2D originalBodyType = RigidbodyType2D.Dynamic;
    private bool hasCachedBodyType = false;
    private float syncTimer = 0f;
    private const float SyncInterval = 0.05f; // 20 updates per second

    private Vector2? lastSentPosition = null;
    private bool? lastSentActiveState = null;

    private float bossTargetTimer = 0f;
    private int lastKnownPlayerCount = 0;

    private PlayMakerFSM[] fsms = new PlayMakerFSM[0];
    private bool fsmsCached = false;

    private void CacheFSMs() {
        fsms = GetComponentsInChildren<PlayMakerFSM>(true);
        fsmsCached = true;
    }

    public void ReEnableFSMs(bool restoreLastState = true) {
        if (!fsmsCached) CacheFSMs();
        foreach (var fsm in fsms) {
            if (fsm != null) {
                fsm.enabled = true;
                if (restoreLastState && fsm.Fsm != null) {
                    string fsmKey = GetRelativePath(fsm.transform, transform) + ":" + fsm.FsmName;
                    if (lastSentFsmStates.TryGetValue(fsmKey, out var stateName) && !string.IsNullOrEmpty(stateName)) {
                        Patch_FsmEnterState.IsRemoteExecuting = true;
                        try {
                            fsm.Fsm.SetState(stateName);
                        } catch { }
                        finally {
                            Patch_FsmEnterState.IsRemoteExecuting = false;
                        }
                    }
                }
            }
        }
    }

    public static bool IsGameplayOrDamageLayer(GameObject go) {
        if (go == null) return false;

        int layer = go.layer;

        // 1. Explicitly ignore background, particle, cinematic & UI layers
        // Layer 5 = UI, Layer 18 = Particle, Layer 20 = Cinematic, Layer 23 = Far BG, Layer 24 = Mid BG, Layer 25 = Near BG, Layer 27 = HUD
        if (layer == 5 || layer == 18 || layer == 20 || layer == 23 || layer == 24 || layer == 25 || layer == 27) {
            return false;
        }

        // 2. Known gameplay, enemy, projectile, hazard, and trigger layers
        // Layer 11 = Enemies
        // Layer 13 = Attack / Hero Attack
        // Layer 14 = Projectiles / Enemy Attacks
        // Layer 17 = Enemy Detector / Sensors / Damage Triggers
        // Layer 22 = Debris / Interactive / Hazards
        // Layer 26 = SubBouncer / Bouncer / Damage Zones
        if (layer == 11 || layer == 13 || layer == 14 || layer == 17 || layer == 22 || layer == 26) {
            return true;
        }

        // 3. For Default (0) or Terrain (8) layers, inspect child colliders & damage components
        var col = go.GetComponentInChildren<Collider2D>(true);
        if (col != null) {
            int colLayer = col.gameObject.layer;
            if (colLayer == 11 || colLayer == 13 || colLayer == 14 || colLayer == 17 || colLayer == 22 || colLayer == 26) {
                return true;
            }
        }

        // 4. Direct damage component check on Default/Terrain layer
        if (go.GetComponentInChildren<DamageHero>(true) != null || go.GetComponentInChildren<HealthManager>(true) != null) {
            return true;
        }

        return false;
    }

    public static bool IsBackgroundOrAmbientObject(GameObject go) {
        if (go == null) return true;
        if (!IsGameplayOrDamageLayer(go)) return true;

        string nameLower = go.name.ToLower();

        // 0. Door, gate, and environmental lock exclusions (NEVER sync arena doors or gates!)
        if (nameLower.Contains("door") || nameLower.Contains("gate") || nameLower.Contains("lock") ||
            nameLower.Contains("barrier") || nameLower.Contains("fence") || nameLower.Contains("portcullis")) {
            return true;
        }

        // 1. Direct telegraph & hazard overrides (must NOT be filtered out even if they contain particle/effect)
        if (nameLower.Contains("indicator") || nameLower.Contains("warning") || nameLower.Contains("telegraph") ||
            nameLower.Contains("hazard") || nameLower.Contains("spike") || nameLower.Contains("stalactite") ||
            nameLower.Contains("rock") || nameLower.Contains("boulder") || nameLower.Contains("damage")) {
            return false;
        }

        // 2. Ambient fauna, insects & decorative creatures (dragonfly, flies, bg bugs)
        if (nameLower.Contains("dragonfly") || nameLower.Contains("butterfly") || nameLower.Contains("moth") ||
            nameLower.Contains("beetle") || nameLower.Contains("bird") || nameLower.Contains("ambient_bug") ||
            nameLower.Contains("decor_bug") || nameLower.Contains("bg_bug")) {
            return true;
        }

        // 3. Environment decor, props, background scenery
        if (nameLower.Contains("background") || nameLower.StartsWith("bg_") || nameLower.Contains("decor") ||
            nameLower.Contains("foliage") || nameLower.Contains("curtain") || nameLower.Contains("statue") ||
            nameLower.Contains("banner") || nameLower.Contains("chain_decor") || nameLower.Contains("leaf_bg") ||
            nameLower.Contains("grass_bg")) {
            return true;
        }

        // 4. System visual, audio, camera, UI, HUD
        if (nameLower.Contains("camera") || nameLower.Contains("canvas") || nameLower.Contains("hud") ||
            nameLower.Contains("ui_") || nameLower.Contains("menu") || nameLower.Contains("fader") ||
            nameLower.Contains("audio") || nameLower.Contains("music") || nameLower.Contains("sound") ||
            nameLower.Contains("jingle") || nameLower.Contains("light_beam_bg")) {
            return true;
        }

        return false;
    }

    public static bool IsHazardOrDamageOrTelegraph(GameObject go) {
        if (go == null) return false;
        if (!IsGameplayOrDamageLayer(go)) return false;
        if (IsBackgroundOrAmbientObject(go)) return false;

        // If this object is a child of an enemy or health manager (e.g. Stab Hit, Slash Hit, attack range), it is NOT a hazard!
        if (go.transform.parent != null && (go.GetComponentInParent<HealthManager>() != null || go.transform.parent.GetComponentInParent<EnemyAvatar>() != null)) {
            return false;
        }

        string nameLower = go.name.ToLower();
        if (nameLower.Contains("hit") || nameLower.Contains("stab") || nameLower.Contains("slash") ||
            nameLower.Contains("attack") || nameLower.Contains("bite") || nameLower.Contains("punch") ||
            nameLower.Contains("range") || nameLower.Contains("detector") || nameLower.Contains("trigger") ||
            nameLower.Contains("alert") || nameLower.Contains("helper") || nameLower.Contains("parry") ||
            nameLower.Contains("patrol") || nameLower.Contains("turn") || nameLower.Contains("sight")) {
            return false;
        }


        // 1. Telegraphy & Warning Indicators
        if (nameLower.Contains("indicator") || nameLower.Contains("warning") || nameLower.Contains("telegraph") ||
            nameLower.Contains("reticle") || nameLower.Contains("target_marker") || nameLower.Contains("danger_zone") ||
            nameLower.Contains("anticipation") || nameLower.Contains("threat") || nameLower.Contains("alert") ||
            nameLower.Contains("falling_indicator") || nameLower.Contains("rock_indicator") || nameLower.Contains("drop_indicator") ||
            nameLower.Contains("ground_effect") || nameLower.Contains("floor_warning") || nameLower.Contains("aim")) {
            return true;
        }

        // 2. Hazards, Traps & Damage Objects
        if (nameLower.Contains("hazard") || nameLower.Contains("spike") || nameLower.Contains("stalactite") ||
            nameLower.Contains("rock") || nameLower.Contains("boulder") || nameLower.Contains("bomb") ||
            nameLower.Contains("mine") || nameLower.Contains("saw") || nameLower.Contains("blade") ||
            nameLower.Contains("trap") || nameLower.Contains("lava") || nameLower.Contains("acid") ||
            nameLower.Contains("fire") || nameLower.Contains("flame") || nameLower.Contains("laser") ||
            nameLower.Contains("beam") || nameLower.Contains("shockwave") || nameLower.Contains("thorn") ||
            nameLower.Contains("spear") || nameLower.Contains("claw") || nameLower.Contains("drip") ||
            nameLower.Contains("pit") || nameLower.Contains("icicle") || nameLower.Contains("spit") ||
            nameLower.Contains("shot") || nameLower.Contains("bullet") || nameLower.Contains("blast") ||
            nameLower.Contains("lightning") || nameLower.Contains("zap") || nameLower.Contains("electric") ||
            nameLower.Contains("rubble") || nameLower.Contains("debris") || nameLower.Contains("damage")) {
            return true;
        }

        // 3. Components Check: DamageHero, HealthManager, or Damage FSMs
        if (go.GetComponentInChildren<DamageHero>(true) != null) return true;
        if (go.GetComponentInChildren<HealthManager>(true) != null) return true;

        foreach (var comp in go.GetComponentsInChildren<MonoBehaviour>(true)) {
            if (comp == null) continue;
            string compTypeName = comp.GetType().Name.ToLower();
            if (compTypeName.Contains("damage") || compTypeName.Contains("hazard") || compTypeName.Contains("telegraph") || compTypeName.Contains("indicator")) {
                return true;
            }
        }

        return false;
    }

    public bool IsHazardOrSummonOrProjectile() {
        if (isBoss) return true;
        if (enemyName.Contains("_fs_")) return true;
        string lower = enemyName.ToLower();
        if (lower.Contains("summon") || lower.Contains("minion") || lower.Contains("stalactite") ||
            lower.Contains("rock") || lower.Contains("spike") || lower.Contains("hazard") ||
            lower.Contains("blob") || lower.Contains("beam") || lower.Contains("laser") ||
            lower.Contains("fire") || lower.Contains("flame") || lower.Contains("acid") ||
            lower.Contains("pillar") || lower.Contains("crystal") || lower.Contains("orb") ||
            lower.Contains("projectile") || lower.Contains("wave") || lower.Contains("thorn") ||
            lower.Contains("drip") || lower.Contains("spear") || lower.Contains("claw") ||
            lower.Contains("indicator") || lower.Contains("warning") || lower.Contains("telegraph") ||
            lower.Contains("sign") || lower.Contains("target") || lower.Contains("crosshair") ||
            lower.Contains("ray") || lower.Contains("mark") || lower.Contains("ground_effect") || lower.Contains("floor_warning")) {
            return true;
        }
        return false;
    }

    public float lastTargetConfirmTime = 0f;

    private void HandlePuppetFsms() {
        if (spawnDelayTimer > 0f) return;

        if (!isBoss && !IsHazardOrSummonOrProjectile()) {
            if (TargetPlayerId == ushort.MaxValue) {
                if (fsmDisabledForPuppet) {
                    fsmDisabledForPuppet = false;
                    ReEnableFSMs();
                }
                return;
            }

            if (!fsmDisabledForPuppet) {
                fsmDisabledForPuppet = true;
                if (!fsmsCached) CacheFSMs();
                foreach (var fsm in fsms) {
                    if (fsm != null) {
                        fsm.enabled = false;
                    }
                }
                Debug.Log($"[EnemySync] Disabled FSMs on puppet enemy '{enemyName}' during active combat (controller = {controllerId}, target = {TargetPlayerId})");
            }
        }
    }

    private void Awake() {
        if (string.IsNullOrEmpty(_enemyName)) {
            if (gameObject.name.Contains("_fs_") || gameObject.name.StartsWith("scene:")) {
                enemyName = gameObject.name;
            } else {
                enemyName = BossSyncManager.GetFullScenePath(transform);
            }
        }
    }

    private void Start() {
        if (!string.IsNullOrEmpty(enemyName) && !ActiveAvatars.ContainsKey(enemyName)) {
            ActiveAvatars[enemyName] = this;
        }
        hm = GetComponent<HealthManager>();
        isBoss = hm != null && hm.hp > 100;

        if (!hasOriginalScenePosition) {
            originalScenePosition = transform.position;
            hasOriginalScenePosition = true;
        }

        targetPosition = transform.position;
        targetScaleX = transform.localScale.x;
        targetActive = gameObject.activeSelf;

        if (enemyName.Contains("_fs_")) {
            string[] parts = enemyName.Split(new[] { "_fs_" }, StringSplitOptions.None);
            if (parts.Length >= 2) {
                string[] idParts = parts[1].Split('_');
                if (idParts.Length >= 1 && ushort.TryParse(idParts[0], out var parsedId)) {
                    controllerId = parsedId;
                    TargetPlayerId = parsedId;
                }
            }
        }

        // Apply last known state if available
        if (ClientAddon.Instance != null) {
            bool stateRestored = false;
            if (ClientAddon.Instance.LastKnownControllers.TryGetValue(enemyName, out var ctrlId)) {
                controllerId = ctrlId;
                stateRestored = true;
            }
            if (ClientAddon.Instance.LastKnownTargets.TryGetValue(enemyName, out var targetId)) {
                TargetPlayerId = targetId;
                stateRestored = true;
            }

            bool shouldRestoreVisuals = !isBoss;

            if (shouldRestoreVisuals && ClientAddon.Instance.LastKnownPositions.TryGetValue(enemyName, out var pos)) {
                targetPosition = pos;
                transform.position = pos;
                stateRestored = true;
            }
            if (shouldRestoreVisuals && ClientAddon.Instance.LastKnownScales.TryGetValue(enemyName, out var scaleX)) {
                targetScaleX = scaleX;
                var ls = transform.localScale;
                transform.localScale = new Vector3(scaleX, ls.y, ls.z);
                stateRestored = true;
            }
            if (shouldRestoreVisuals && ClientAddon.Instance.LastKnownActiveStates.TryGetValue(enemyName, out var active)) {
                targetActive = active;
                gameObject.SetActive(active);
                stateRestored = true;
            }

            if (stateRestored) {
                Debug.Log($"[EnemySync] Enemy '{enemyName}' restored state from cache: Controller = {controllerId}, Target = {TargetPlayerId}, Position = {targetPosition}");
            }
        }

        if (controllerId != ushort.MaxValue && ClientAddon.Instance != null) {
            isController = (controllerId == ClientAddon.Instance.LocalPlayerId);
        }

        if (isController) {
            hasStartedMovingNatively = true;
            fsmDisabledForPuppet = false;
        }

        Debug.Log($"[EnemySync] Enemy '{enemyName}' spawned locally (isBoss: {isBoss}, HP: {(hm != null ? hm.hp : -1)}, isController: {isController}, controller: {controllerId})");

        rb = GetComponent<Rigidbody2D>();
        if (rb != null) {
            originalBodyType = rb.bodyType;
            hasCachedBodyType = true;
        }

        if (isBoss) {
            bossTargetTimer = UnityEngine.Random.Range(15f, 20f);
            spawnDelayTimer = 5.0f;
            lastKnownPlayerCount = 0;
            if (ClientAddon.Instance != null) {
                foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                    lastKnownPlayerCount++;
                }
            }
            isSpawnPositionCaptured = false;
            settleTimer = 0.5f;
        }
    }


    private void Update() {
        if (GameManager.instance == null || HeroController.instance == null) {
            return;
        }

        bool isLocalPaused = (GameManager.instance != null && GameManager.instance.isPaused);
        if (isLocalPaused && isController) {
            ushort otherPlayerId = ushort.MaxValue;
            if (ClientAddon.Instance != null) {
                foreach (var player in ClientAddon.Instance.GetPlayersInScene()) {
                    if (player.Id != ClientAddon.Instance.LocalPlayerId) {
                        otherPlayerId = player.Id;
                        break;
                    }
                }
            }
            if (otherPlayerId != ushort.MaxValue) {
                SetTargetAndController(TargetPlayerId != ushort.MaxValue ? TargetPlayerId : otherPlayerId, otherPlayerId);
            } else {
                ReleaseControl();
            }
            return;
        }

        if (GameManager.instance == null || GameManager.instance.GameState != GlobalEnums.GameState.PLAYING) {
            return;
        }

        if (migrationCooldown > 0f) {
            migrationCooldown -= Time.deltaTime;
        }

        if (!isBoss && IsHazardOrSummonOrProjectile()) {
            var activeBoss = BossSyncManager.GetActiveBoss();
            if (activeBoss != null && activeBoss.controllerId != ushort.MaxValue) {
                if (controllerId != activeBoss.controllerId || TargetPlayerId != activeBoss.TargetPlayerId) {
                    SetTargetAndControllerLocal(activeBoss.TargetPlayerId, activeBoss.controllerId);
                }
            }
        }

        if (TargetPlayer == null && TargetPlayerId != ushort.MaxValue) {
            ResolveTargetPlayer();
        }

        if (isBoss) {
            if (!isSpawnPositionCaptured) {
                settleTimer -= Time.deltaTime;
                if (settleTimer <= 0f) {
                    spawnPosition = transform.position;
                    isSpawnPositionCaptured = true;
                    Debug.Log($"[EnemySync] Boss '{enemyName}' settled at spawn position {spawnPosition}");
                }
            }

            if (isSpawnPositionCaptured && !hasStartedMovingNatively) {
                float rbSpeed = rb != null ? rb.linearVelocity.magnitude : 0f;
                float dist = Vector3.Distance(transform.position, spawnPosition);
                bool triggered = (controllerId != ushort.MaxValue) || (dist > 1.0f) || (rbSpeed > 0.5f);

                if (triggered) {
                    if (spawnDelayTimer > 0f) {
                        spawnDelayTimer -= Mathf.Min(Time.deltaTime, MaxTimerStep);
                    } else {
                        hasStartedMovingNatively = true;
                        Debug.Log($"[EnemySync] Boss '{enemyName}' intro grace period elapsed. Starting sync.");
                    }
                }
            }

            if (hasStartedMovingNatively && !hasSentSyncRequest) {
                TriggerBossClaim();
            }
        }

        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) {
            isController = true;
            controllerId = ushort.MaxValue;
            return;
        }

        if (isBoss && HeroController.instance != null && IsPlayerDead(HeroController.instance.gameObject)) {
            controllerId = ushort.MaxValue;
            TargetPlayerId = ushort.MaxValue;
            isController = false;
            wasController = false;
            if (fsmDisabledForPuppet) {
                fsmDisabledForPuppet = false;
                ReEnableFSMs();
            }
            return;
        }

        isController = (controllerId != ushort.MaxValue && ClientAddon.Instance != null && controllerId == ClientAddon.Instance.LocalPlayerId);

        if (rb != null && hasCachedBodyType) {
            if (isController || controllerId == ushort.MaxValue || spawnDelayTimer > 0f) {
                if (!wasController || rb.bodyType != originalBodyType) {
                    if (rb.bodyType != originalBodyType) {
                        rb.bodyType = originalBodyType;
                    }
                }
            } else {
                if (rb.bodyType != RigidbodyType2D.Kinematic) {
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    rb.linearVelocity = Vector2.zero;
                }
            }
        }
        wasController = isController;

        if (isController) {
            noRespondCounter = 0f;
            if (fsmDisabledForPuppet) {
                fsmDisabledForPuppet = false;
                ReEnableFSMs();
            }
            if (!isBoss || hasStartedMovingNatively) {
                SyncAsController();
            }
        } else if (controllerId != ushort.MaxValue) {
            if (!isBoss || hasStartedMovingNatively) {
                HandlePuppetFsms();
                SyncAsPuppet();
            } else {
                if (fsmDisabledForPuppet) {
                    fsmDisabledForPuppet = false;
                    ReEnableFSMs();
                }
                if (migrationCooldown > 0f) migrationCooldown -= Time.deltaTime;
                noRespondCounter = 0f;
            }
        } else {
            noRespondCounter = 0f;
            if (fsmDisabledForPuppet) {
                fsmDisabledForPuppet = false;
                ReEnableFSMs();
            }
            if (isBoss) {
                if (hasStartedMovingNatively) {
                    TriggerBossClaim();
                }
            } else {
                if (HeroController.instance != null && !IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
                    float dist = Vector2.Distance(HeroController.instance.transform.position, transform.position);
                    if (dist <= 15.0f) {
                        TryClaimEnemy();
                    }
                }
            }
        }
    }

    private void SyncAsController() {
        if (!isBoss && !IsHazardOrSummonOrProjectile() && TargetPlayerId == ushort.MaxValue) {
            float distToLocalHero = HeroController.instance != null ? Vector3.Distance(transform.position, HeroController.instance.transform.position) : 999f;
            if (distToLocalHero > 25.0f) {
                bool playerNearby = false;
                if (ClientAddon.Instance != null) {
                    foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                        if (p.PlayerObject != null && Vector3.Distance(transform.position, p.PlayerObject.transform.position) <= 25.0f) {
                            playerNearby = true;
                            break;
                        }
                    }
                }
                if (!playerNearby) {
                    Debug.Log($"[EnemySync] Local player walked away (>25u) from unclaimed FOV enemy '{enemyName}'. Auto-releasing control.");
                    ReleaseControl();
                    return;
                }
            }
        }

        float dynamicInterval = SyncInterval;
        if (!isBoss && ClientAddon.Instance != null) {
            float closestDist = float.MaxValue;
            if (HeroController.instance != null) {
                closestDist = Vector3.Distance(transform.position, HeroController.instance.transform.position);
            }
            foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                if (p.PlayerObject != null) {
                    float d = Vector3.Distance(transform.position, p.PlayerObject.transform.position);
                    if (d < closestDist) closestDist = d;
                }
            }
            if (closestDist > 30.0f) {
                dynamicInterval = 0.25f;
            }
        }

        syncTimer -= Time.deltaTime;
        if (syncTimer <= 0f) {
            syncTimer = dynamicInterval;

            bool shouldSend = false;
            Vector2 currentPos = new Vector2(transform.position.x, transform.position.y);
            bool currentActive = gameObject.activeInHierarchy;
            bool activeChanged = !lastSentActiveState.HasValue || lastSentActiveState.Value != currentActive;

            bool positionChanged = !lastSentPosition.HasValue || Vector2.Distance(lastSentPosition.Value, currentPos) > 0.05f;
            bool heartbeatNeeded = !isBoss && (Time.time - lastSentPositionTime > 1.5f);
            shouldSend = activeChanged || positionChanged || heartbeatNeeded;

            if (shouldSend) {
                lastSentPositionTime = Time.time;
                lastSentActiveState = currentActive;
                lastSentPosition = currentPos;

                var posPacket = new EnemyPositionPacket {
                    EnemyName = enemyName,
                    Position = new Math_Vector2(currentPos.x, currentPos.y),
                    ScaleX = transform.localScale.x,
                    Active = currentActive,
                    ControllerId = controllerId
                };
                ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyPosition, posPacket);
            }
        }

        if (isController || controllerId == ushort.MaxValue) {
            if (isBoss) {
                UpdateBossTargeting();
            } else {
                if (!IsHazardOrSummonOrProjectile()) {
                    UpdateNormalTargeting();
                }
            }
        }
    }

    private float lastSentPositionTime = 0f;

    private void SyncAsPuppet() {
        ResolveTargetPlayer();

        bool isControllerValid = !IsControllerDeadOrInvalid();
        if (isControllerValid) {
            noRespondCounter = 0f;
        } else {
            noRespondCounter += Time.deltaTime;
        }

        if (migrationCooldown > 0f) migrationCooldown -= Time.deltaTime;

        if (isBoss && migrationCooldown <= 0f && noRespondCounter > 5f && !isControllerValid) {
            if (HeroController.instance != null && !IsPlayerDead(HeroController.instance.gameObject)) {
                ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
                if (localId != ushort.MaxValue) {
                    Debug.Log($"[EnemySync] Puppet client detected boss controller dead/disconnected. Transferring boss '{enemyName}' control to local player {localId}!");
                    migrationCooldown = MigrationCooldownDuration;
                    SetTargetAndController(localId, localId);
                }
            }
        }

        if (!isBoss && IsHazardOrSummonOrProjectile() && !isController) {
            if (lastPosUpdateReceivedTime > 0f && (Time.time - lastPosUpdateReceivedTime > 2.5f)) {
                if (hasOriginalScenePosition && Vector3.Distance(targetPosition, originalScenePosition) > 0.1f) {
                    targetPosition = originalScenePosition;
                    if (rb != null) rb.position = originalScenePosition;
                    transform.position = originalScenePosition;
                    Debug.Log($"[EnemySync] Resetting idle hazard '{enemyName}' back to original scene position {originalScenePosition}");
                }
            }
        }

        if (!isBoss && !IsHazardOrSummonOrProjectile()) {
            bool isCtrlDead = IsControllerDeadOrInvalid();

            if (isCtrlDead) {
                if (HeroController.instance != null && !IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
                    float localDist = Vector2.Distance(HeroController.instance.transform.position, transform.position);
                    if (localDist <= 15.0f) {
                        Debug.Log($"[EnemySync] Puppet enemy '{enemyName}' has dead/inactive controller {controllerId}. Local player claiming authority & re-enabling FSMs.");
                        fsmDisabledForPuppet = false;
                        ReEnableFSMs();
                        if (rb != null && hasCachedBodyType) {
                            rb.bodyType = originalBodyType;
                        }
                        SetTargetAndController(ushort.MaxValue, ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue);
                        return;
                    }
                }

                Debug.Log($"[EnemySync] Controller for non-boss enemy '{enemyName}' no longer valid/active. Resetting to unclaimed & re-enabling FSMs.");
                controllerId = ushort.MaxValue;
                TargetPlayerId = ushort.MaxValue;
                noRespondCounter = 0f;
                fsmDisabledForPuppet = false;
                ReEnableFSMs();
                if (rb != null && hasCachedBodyType) {
                    rb.bodyType = originalBodyType;
                }
            }
        }
    }



    public bool IsControllerDeadOrInvalid() {
        if (controllerId == ushort.MaxValue) return true;
        if (ClientAddon.Instance == null) return true;
        if (controllerId == ClientAddon.Instance.LocalPlayerId) {
            return HeroController.instance == null || IsPlayerDead(HeroController.instance.gameObject) || ClientAddon.IsLocalPlayerCocooned;
        } else {
            var player = ClientAddon.Instance.GetPlayer(controllerId);
            if (player == null || !player.IsInLocalScene) return true;
            if (ClientAddon.Instance.CocoonedPlayers.Contains(controllerId)) return true;
            return false;
        }
    }

    private void LateUpdate() {
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return;

        if (spawnDelayTimer > 0f) return;
        if (hm != null && hm.hp <= 0) return;

        if (isBoss && HeroController.instance != null && IsPlayerDead(HeroController.instance.gameObject)) {
            return;
        }

        if (isBoss && !hasStartedMovingNatively) {
            return;
        }

        if (!isController && controllerId != ushort.MaxValue) {
            var ls = transform.localScale;
            transform.localScale = new Vector3(targetScaleX, ls.y, ls.z);

            if (gameObject.activeSelf != targetActive) {
                gameObject.SetActive(targetActive);
            }

            bool isStunned = (puppetControlFsmState == "Stunned" || puppetControlFsmState == "Stun Recover" ||
                              puppetControlFsmState == "In Combo" || puppetControlFsmState == "Stun Start" ||
                              puppetControlFsmState == "Stun Knockback" || puppetControlFsmState == "Stunned Airborne" ||
                              puppetControlFsmState == "Stun");

            bool isProjectile = enemyName.Contains("_fs_");

            if (rb != null && !isProjectile) {
                if (rb.bodyType != RigidbodyType2D.Kinematic) {
                    rb.bodyType = RigidbodyType2D.Kinematic;
                }
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            if (!isProjectile) {
                foreach (var childRb in GetComponentsInChildren<Rigidbody2D>(true)) {
                    if (childRb != null) {
                        if (childRb.bodyType != RigidbodyType2D.Kinematic) {
                            childRb.bodyType = RigidbodyType2D.Kinematic;
                        }
                        childRb.linearVelocity = Vector2.zero;
                        childRb.angularVelocity = 0f;
                    }
                }
            }

            Vector3 diff = targetPosition - transform.position;
            float threshold = isBoss ? 15.0f : 25.0f;
            Vector3 finalPos;
            bool isHazard = IsHazardOrSummonOrProjectile();

            if (isHazard || isProjectile) {
                float lerpRate = Mathf.Max(25.0f, diff.magnitude * 15.0f);
                finalPos = Vector3.Lerp(transform.position, targetPosition, Time.deltaTime * lerpRate);
            } else if (diff.magnitude > threshold || isStunned) {
                finalPos = ClampPositionToTerrain(transform.position, targetPosition);
            } else {
                float effectiveLerpRate = 25.0f;
                Vector3 nextPos = Vector3.Lerp(transform.position, targetPosition, Time.deltaTime * effectiveLerpRate);
                finalPos = ClampPositionToTerrain(transform.position, nextPos);
            }

            if (rb != null && rb.bodyType != RigidbodyType2D.Dynamic) {
                rb.position = finalPos;
            }
            transform.position = finalPos;
        }
    }


    public static readonly int TerrainLayerMask = (1 << 8);

    public Vector3 ClampPositionToTerrain(Vector3 currentPos, Vector3 targetPos) {
        if (gameObject == null) return targetPos;
        if (IsHazardOrSummonOrProjectile()) return targetPos;

        string stateLower = puppetControlFsmState.ToLower();
        string nameLower = enemyName.ToLower();

        if (stateLower.Contains("dig") || stateLower.Contains("burrow") || stateLower.Contains("underground") ||
            stateLower.Contains("submerge") || stateLower.Contains("wall") || stateLower.Contains("ceiling") ||
            stateLower.Contains("phase") || stateLower.Contains("teleport") || stateLower.Contains("vanish") ||
            stateLower.Contains("hide") || stateLower.Contains("disappear") || stateLower.Contains("dive") ||
            nameLower.Contains("wall") || nameLower.Contains("burrow")) {
            return targetPos;
        }

        Vector2 start2D = new Vector2(currentPos.x, currentPos.y);
        Vector2 target2D = new Vector2(targetPos.x, targetPos.y);
        Vector2 dir = target2D - start2D;
        float dist = dir.magnitude;

        if (dist > 0.05f) {
            var hit = Physics2D.Linecast(start2D, target2D, TerrainLayerMask);
            if (hit.collider != null && hit.collider.gameObject != gameObject && !hit.collider.transform.IsChildOf(transform) && hit.fraction > 0f && !hit.collider.isTrigger) {
                Vector2 clamped2D = hit.point + hit.normal * 0.2f;
                return new Vector3(clamped2D.x, clamped2D.y, targetPos.z);
            }
        }

        return targetPos;
    }

    private void ResolveTargetPlayer() {
        if (TargetPlayerId == ushort.MaxValue) {
            TargetPlayer = null;
            return;
        }

        if (ClientAddon.Instance != null) {
            if (TargetPlayerId == ClientAddon.Instance.LocalPlayerId) {
                TargetPlayer = HeroController.instance?.gameObject;
            } else {
                var player = ClientAddon.Instance.GetPlayer(TargetPlayerId);
                if (player != null && player.IsInLocalScene) {
                    TargetPlayer = player.PlayerObject;
                    if (TargetPlayer == null) {
                        try {
                            var containerProp = player.GetType().GetProperty("PlayerContainer");
                            if (containerProp != null) TargetPlayer = containerProp.GetValue(player) as GameObject;
                        } catch { }
                    }
                } else {
                    TargetPlayer = null;
                }
            }
        }

        if (TargetPlayer != null) {
            Patches.TargetPatches.RedirectAllFsmTargetVariables(gameObject, TargetPlayer);
        }
    }

    public void TriggerBossClaim() {
        if (!isBoss) return;
        if (!hasSentSyncRequest) {
            hasSentSyncRequest = true;
            hasStartedMovingNatively = true;
            spawnDelayTimer = 0f;
            Debug.Log($"[EnemySync] Boss '{enemyName}' trigger sequence initiated. Requesting sync subscription.");
            var reqPacket = new BossSyncRequestPacket { EnemyName = enemyName, Subscribe = true };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.BossSyncRequest, reqPacket);
        }
        if (controllerId == ushort.MaxValue) {
            ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
            if (localId != ushort.MaxValue) {
                if (HeroController.instance != null && !IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
                    Debug.Log($"[EnemySync] Local player {localId} triggered boss '{enemyName}' first! Claiming control.");
                    SetTargetAndController(localId, localId);
                }
            }
        }
    }

    private void UpdateBossTargeting() {
        if (ClientAddon.Instance == null) return;
        if (!isController) return;

        ResolveTargetPlayer();

        bool targetInvalid = false;
        if (TargetPlayer == null && TargetPlayerId != ushort.MaxValue) {
            var p = ClientAddon.Instance.GetPlayer(TargetPlayerId);
            if (TargetPlayerId != ClientAddon.Instance.LocalPlayerId && (p == null || !p.IsInLocalScene)) {
                targetInvalid = true;
            }
        } else if (TargetPlayer != null) {
            if (TargetPlayerId == ClientAddon.Instance.LocalPlayerId) {
                if (IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
                    targetInvalid = true;
                }
            } else {
                var player = ClientAddon.Instance.GetPlayer(TargetPlayerId);
                if (player == null || !player.IsInLocalScene || player.PlayerObject == null || IsPlayerDeadOrCocooned(player.PlayerObject)) {
                    targetInvalid = true;
                }
            }
        }

        if (targetInvalid) {
            SelectBossTarget();
        } else {
            // Continuously re-enforce FSM target redirection on active boss so PlayMaker FSMs don't revert to local knight!
            if (TargetPlayer != null) {
                Patches.TargetPatches.RedirectAllFsmTargetVariables(gameObject, TargetPlayer);
            }

            bossTargetTimer -= Time.deltaTime;
            if (bossTargetTimer <= 0f) {
                bossTargetTimer = 15.0f;
                SelectBossTarget();
            }
        }
    }

    private void SelectBossTarget() {
        if (ClientAddon.Instance == null) return;
        if (!isController) return;

        var candidates = new List<ushort>();

        if (HeroController.instance != null && !IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
            candidates.Add(ClientAddon.Instance.LocalPlayerId);
        }

        foreach (var player in ClientAddon.Instance.GetPlayersInScene()) {
            if (player.PlayerObject != null && !IsPlayerDeadOrCocooned(player.PlayerObject)) {
                candidates.Add(player.Id);
            }
        }

        if (candidates.Count > 1) {
            // Filter out current target if another valid player exists so target rotates to another player
            var altCandidates = candidates.FindAll(id => id != TargetPlayerId);
            if (altCandidates.Count > 0) {
                candidates = altCandidates;
            }
        }

        if (candidates.Count > 0) {
            candidates.Sort();
            ushort selectedTargetId = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            bossTargetTimer = 15.0f;
            Debug.Log($"[EnemySync] Boss '{enemyName}' selected target: Target = {selectedTargetId}, Controller = {controllerId}");
            SetTargetAndController(selectedTargetId, controllerId);
        }
    }

    /// <summary>
    /// FOV Claim: Claim position control when enemy is in local player FOV / proximity (<= 35 units).
    /// BLOCKED FOR BOSSES AND HAZARDS/SUMMONS.
    /// </summary>
    public void TryClaimEnemy() {
        if (spawnDelayTimer > 0f) return;
        if (isBoss || IsHazardOrSummonOrProjectile()) return; // System guard: Bosses, summons, hazards NEVER use FOV claiming!
        if (enemyName.Contains("_fs_") || enemyName.Contains("Summon") || enemyName.Contains("Stalactite")) return;
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return;

        if (HeroController.instance == null || IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) return;

        float dist = Vector2.Distance(transform.position, HeroController.instance.transform.position);
        if (dist > 15.0f) return;

        ushort localId = ClientAddon.Instance.LocalPlayerId;
        if (localId == ushort.MaxValue) return;

        bool shouldClaim = false;

        if (controllerId == ushort.MaxValue) {
            shouldClaim = true;
        } else if (controllerId != localId) {
            bool isCtrlDead = IsControllerDeadOrInvalid();
            bool isUnresponsive = (lastPosUpdateReceivedTime > 0f && (Time.time - lastPosUpdateReceivedTime > 4.0f));
            if (isCtrlDead || isUnresponsive) {
                shouldClaim = true;
                Debug.Log($"[EnemySync] Local player is close ({dist:F1}u) to '{enemyName}' while current controller {controllerId} is dead/unresponsive. Taking over authority.");
            }
        }

        if (shouldClaim) {
            fsmDisabledForPuppet = false;
            ReEnableFSMs();
            if (rb != null && hasCachedBodyType) {
                rb.bodyType = originalBodyType;
            }
            SetTargetAndController(ushort.MaxValue, localId);
        }
    }



    public void SetTargetAndControllerLocal(ushort targetId, ushort ctrlId) {
        Vector3 preservedPos = transform.position;
        TargetPlayerId = targetId;
        controllerId = ctrlId;
        bool wasCtrl = isController;
        isController = (ctrlId == (ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue));
        ResolveTargetPlayer();
        noRespondCounter = 0f;
        migrationCooldown = 4.0f;

        if (isBoss) {
            bossTargetTimer = 15.0f;
            if (ctrlId != ushort.MaxValue) {
                spawnDelayTimer = 0f;
                hasStartedMovingNatively = true;
                if (!isController && !hasSentSyncRequest) {
                    hasSentSyncRequest = true;
                    var reqPacket = new BossSyncRequestPacket { EnemyName = enemyName, Subscribe = true };
                    ClientAddon.Instance?.SendPacket(EnemySyncPacketId.BossSyncRequest, reqPacket);
                }
            }
        }

        if (TargetPlayer != null) {
            Patches.TargetPatches.RedirectAllFsmTargetVariables(gameObject, TargetPlayer);
        }

        if (isController && !wasCtrl) {
            fsmDisabledForPuppet = false;
            ReEnableFSMs();

            // Preserve in-world synced position so taking control does NOT snap the enemy back to initial spawn point or reset position!
            transform.position = preservedPos;
            targetPosition = preservedPos;
            if (rb != null) {
                rb.position = preservedPos;
                if (hasCachedBodyType && rb.bodyType != originalBodyType) {
                    rb.bodyType = originalBodyType;
                }
            }
        }
    }

    public void SetTargetAndController(ushort targetId, ushort ctrlId) {
        if (TargetPlayerId == targetId && controllerId == ctrlId) return;

        Debug.Log($"[EnemySync] SetTargetAndController on '{enemyName}': Target = {targetId}, Controller = {ctrlId}");
        SetTargetAndControllerLocal(targetId, ctrlId);

        if (IsHazardOrSummonOrProjectile() && !isBoss) {
            return;
        }

        var packet = new EnemyTargetPacket {
            EnemyName = enemyName,
            TargetPlayerId = targetId,
            ControllerId = ctrlId
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyTarget, packet);
    }

    public void ReleaseControl() {
        if (controllerId == ushort.MaxValue && !isController) return;

        TargetPlayerId = ushort.MaxValue;
        controllerId = ushort.MaxValue;
        isController = false;
        TargetPlayer = null;
        fsmDisabledForPuppet = false;
        ReEnableFSMs();
        if (rb != null && hasCachedBodyType) {
            rb.bodyType = originalBodyType;
        }
        Debug.Log($"[EnemySync] Released control of enemy '{enemyName}'");

        var packet = new EnemyTargetPacket {
            EnemyName = enemyName,
            TargetPlayerId = ushort.MaxValue,
            ControllerId = ushort.MaxValue
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyTarget, packet);
    }

    public void UpdatePosition(Vector3 pos) {
        targetPosition = pos;
        noRespondCounter = 0f;
        lastPosUpdateReceivedTime = Time.time;
    }

    public void SendAnimation(string clipName) {
        if (TargetPlayerId == ushort.MaxValue && !isBoss && !IsHazardOrSummonOrProjectile()) return;

        var packet = new EnemyAnimationPacket {
            EnemyName = enemyName,
            ClipName = clipName
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyAnimation, packet);
    }

    public static bool IsProjectileOrSpawn(GameObject projectile, bool isBossContext = false) {
        if (projectile == null) return false;
        if (IsBackgroundOrAmbientObject(projectile)) return false;
        if (IsHazardOrDamageOrTelegraph(projectile)) return true;

        string rawName = projectile.name.ToLower();

        // 1. Explicit exclusion list for pure visual, audio, or particle effects
        if (rawName.Contains("particle") || rawName.Contains("hit effect") || rawName.Contains("spatter") ||
            rawName.Contains("dust") || rawName.Contains("thunk") || rawName.Contains("audio") || rawName.Contains("sound") ||
            rawName.Contains("impact") || rawName.Contains("smoke") || rawName.Contains("puff") ||
            rawName.Contains("spark") || rawName.Contains("shatter")) {
            return false;
        }

        // DO NOT track the boss itself or objects whose base name matches the main boss's name!
        string baseNameCheck = ClientAddon.GetPrefabNameFromName(projectile.name);
        var activeBoss = ClientAddon.Instance?.GetActiveBoss();
        if (activeBoss != null && (baseNameCheck == activeBoss.enemyName || baseNameCheck == ClientAddon.GetPrefabNameFromName(activeBoss.enemyName))) {
            return false;
        }

        if (isBossContext) return true;
        if (projectile.GetComponentInChildren<HealthManager>(true) != null) return true;

        return false;
    }

    private static int projectileCounter = 0;
    public void OnProjectileSpawned(GameObject projectile) {
        if (projectile == null) return;
        if (!isController) return;

        if (!IsProjectileOrSpawn(projectile, isBoss)) {
            return;
        }

        var projRb = projectile.GetComponent<Rigidbody2D>();
        var vel = projRb != null ? projRb.linearVelocity : Vector2.zero;

        ushort assignedControllerId = controllerId != ushort.MaxValue ? controllerId : (ClientAddon.Instance != null && ClientAddon.Instance.LocalPlayerId != ushort.MaxValue ? ClientAddon.Instance.LocalPlayerId : ushort.MaxValue);
        ushort assignedTargetPlayerId = TargetPlayerId != ushort.MaxValue ? TargetPlayerId : assignedControllerId;

        projectileCounter++;
        string baseName = ClientAddon.GetPrefabNameFromName(projectile.name);
        if (string.IsNullOrEmpty(baseName)) baseName = projectile.name.Replace("(Clone)", "").Trim();

        if (ClientAddon.Instance != null && !ClientAddon.Instance.PrefabCache.ContainsKey(baseName)) {
            ClientAddon.Instance.PrefabCache[baseName] = projectile;
        }

        string uniqueName = $"{baseName}_fs_{assignedControllerId}_{projectileCounter}";

        if (ActiveAvatars.TryGetValue(projectile.name, out var existing) && existing.gameObject == projectile) {
            ActiveAvatars.Remove(projectile.name);
        }

        projectile.name = uniqueName;

        var projEa = projectile.GetComponent<EnemyAvatar>() ?? projectile.AddComponent<EnemyAvatar>();
        projEa.enemyName = uniqueName;
        ActiveAvatars[uniqueName] = projEa;
        projEa.controllerId = assignedControllerId;
        projEa.TargetPlayerId = assignedTargetPlayerId;
        projEa.isController = (assignedControllerId == (ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue));

        Debug.Log($"[EnemySync] Spawner enemy '{enemyName}' spawned projectile/minion '{uniqueName}' at {projectile.transform.position}");

        var animator = projectile.GetComponent<tk2dSpriteAnimator>() ?? projectile.GetComponentInChildren<tk2dSpriteAnimator>(true);
        string currentClip = animator != null && animator.CurrentClip != null ? animator.CurrentClip.name : string.Empty;

        var packet = new SpawnProjectilePacket {
            PrefabName = baseName,
            UniqueName = uniqueName,
            Position = new SSMP.Math.Vector2(projectile.transform.position.x, projectile.transform.position.y),
            Rotation = new SSMP.Math.Vector3(projectile.transform.eulerAngles.x, projectile.transform.eulerAngles.y, projectile.transform.eulerAngles.z),
            Velocity = new SSMP.Math.Vector2(vel.x, vel.y),
            ScaleX = projectile.transform.localScale.x,
            ClipName = currentClip
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.SpawnProjectile, packet);
    }

    public string GetRelativePath(Transform child, Transform parent) {
        if (child == parent) return "";
        string path = child.name;
        Transform current = child.parent;
        while (current != null && current != parent) {
            path = current.name + "/" + path;
            current = current.parent;
        }
        return path;
    }

    public void SetFsmState(string fsmKey, string stateName, Vector2? pos = null, float? scaleX = null) {
        if (!isController && pos.HasValue && IsHazardOrSummonOrProjectile()) {
            Vector3 newPos = new Vector3(pos.Value.x, pos.Value.y, transform.position.z);
            transform.position = newPos;
            targetPosition = newPos;
            if (TryGetComponent<Rigidbody2D>(out var rbody)) {
                rbody.position = new Vector2(pos.Value.x, pos.Value.y);
            }
            if (!gameObject.activeSelf) {
                gameObject.SetActive(true);
            }
        }
        if (!isController && scaleX.HasValue && scaleX.Value != 0f) {
            var ls = transform.localScale;
            transform.localScale = new Vector3(scaleX.Value, ls.y, ls.z);
        }

        if (!fsmsCached || fsms == null || fsms.Length == 0) CacheFSMs();

        bool applied = false;
        void TryApplyState(PlayMakerFSM fsm) {
            if (fsm == null || fsm.Fsm == null) return;
            string relPath = GetRelativePath(fsm.transform, transform);
            string currentKey = relPath + ":" + fsm.FsmName;
            bool keyMatches = currentKey == fsmKey || 
                              fsm.FsmName == fsmKey || 
                              (fsmKey.StartsWith(":") && fsmKey.Substring(1) == fsm.FsmName) ||
                              (fsmKey.Contains(":") && fsmKey.EndsWith(":" + fsm.FsmName));

            if (keyMatches) {
                lastSentFsmStates[currentKey] = stateName;
                string currentState = fsm.Fsm.ActiveStateName;

                if (fsmKey == ":Control" || fsmKey.EndsWith(":Control")) {
                    puppetControlFsmState = stateName;
                }

                if (pos.HasValue && fsm.transform != transform) {
                    Vector3 childPos = new Vector3(pos.Value.x, pos.Value.y, fsm.transform.position.z);
                    fsm.transform.position = childPos;
                    if (fsm.TryGetComponent<Rigidbody2D>(out var childRb)) {
                        childRb.position = new Vector2(pos.Value.x, pos.Value.y);
                    }
                }

                bool isNormalEnemy = !isBoss && !IsHazardOrSummonOrProjectile();
                if (isNormalEnemy) {
                    string lowerState = stateName.ToLower();
                    bool isCriticalState = lowerState.Contains("stun") || lowerState.Contains("stagger") ||
                                           lowerState.Contains("die") || lowerState.Contains("death") ||
                                           lowerState.Contains("daze") || lowerState.Contains("knockback");
                    if (!isCriticalState && fsm.enabled && !string.IsNullOrEmpty(currentState)) {
                        applied = true;
                        return;
                    }
                }

                Patch_FsmEnterState.IsRemoteExecuting = true;
                try {
                    fsm.enabled = true;
                    fsm.Fsm.SetState(stateName);
                    applied = true;
                } catch (Exception ex) {
                    Debug.LogWarning($"[EnemySync] Ignored exception forcing FSM '{fsmKey}' on '{enemyName}' to state '{stateName}': {ex.Message}");
                } finally {
                    Patch_FsmEnterState.IsRemoteExecuting = false;
                }
            }
        }

        if (fsms != null) {
            foreach (var fsm in fsms) {
                TryApplyState(fsm);
                if (applied) return;
            }
        }

        if (!applied) {
            CacheFSMs();
            if (fsms != null) {
                foreach (var fsm in fsms) {
                    TryApplyState(fsm);
                    if (applied) return;
                }
            }
        }
    }

    public void SendAllFsmStates() {
        if (!isController || ClientAddon.Instance == null) return;

        var targetPacket = new EnemyTargetPacket {
            EnemyName = enemyName,
            TargetPlayerId = TargetPlayerId,
            ControllerId = controllerId
        };
        ClientAddon.Instance.SendPacket(EnemySyncPacketId.EnemyTarget, targetPacket);

        if (!fsmsCached) CacheFSMs();
        foreach (var fsm in fsms) {
            if (fsm == null || fsm.Fsm == null || fsm.gameObject == null) continue;
            string stateName = fsm.Fsm.ActiveStateName;
            if (string.IsNullOrEmpty(stateName)) continue;

            string fsmKey = GetRelativePath(fsm.transform, transform) + ":" + fsm.FsmName;
            lastSentFsmStates[fsmKey] = stateName;

            var fsmPos = fsm.gameObject.transform.position;
            var packet = new EnemyFsmStatePacket {
                EnemyName = enemyName,
                FsmName = fsmKey,
                StateName = stateName,
                Position = new SSMP.Math.Vector2(fsmPos.x, fsmPos.y),
                ScaleX = fsm.gameObject.transform.localScale.x
            };
            ClientAddon.Instance.SendPacket(EnemySyncPacketId.EnemyFsmState, packet);
        }
    }

    private void UpdateNormalTargeting() {
        if (ClientAddon.Instance == null) return;
        if (IsHazardOrSummonOrProjectile() || isBoss) return;
        if (!isController) return;

        ushort localId = ClientAddon.Instance.LocalPlayerId;

        bool isCocoonedOrDead = HeroController.instance == null || IsPlayerDeadOrCocooned(HeroController.instance.gameObject);
        float currentDist = HeroController.instance != null ? Vector2.Distance(transform.position, HeroController.instance.transform.position) : float.MaxValue;
        bool isFarAway = currentDist > 25.0f;

        if (isCocoonedOrDead) {
            // When controller becomes cocooned / dead: transfer target & control to another nearby player (<= 20u)
            ushort nextPlayerId = ushort.MaxValue;
            float minCloserDist = 20.0f;

            foreach (var player in ClientAddon.Instance.GetPlayersInScene()) {
                if (player.Id != localId && player.PlayerObject != null && !IsPlayerDeadOrCocooned(player.PlayerObject)) {
                    float d = Vector2.Distance(transform.position, player.PlayerObject.transform.position);
                    if (d <= minCloserDist) {
                        minCloserDist = d;
                        nextPlayerId = player.Id;
                    }
                }
            }

            if (nextPlayerId != ushort.MaxValue) {
                Debug.Log($"[EnemySync] Controller became cocooned/dead. Transferring '{enemyName}' control to nearby player {nextPlayerId}");
                SetTargetAndController(nextPlayerId, nextPlayerId);
            } else {
                Debug.Log($"[EnemySync] Controller became cocooned/dead with no nearby players. Releasing '{enemyName}' control");
                ReleaseControl();
            }
            return;
        }

        if (isFarAway && TargetPlayerId == ushort.MaxValue) {
            bool playerNearby = false;
            foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                if (p.PlayerObject != null && Vector3.Distance(transform.position, p.PlayerObject.transform.position) <= 25.0f) {
                    playerNearby = true;
                    break;
                }
            }
            if (!playerNearby) {
                ReleaseControl();
                return;
            }
        }
    }

    public bool IsPlayerDead(GameObject playerGo) {
        if (playerGo == null) return true;
        if (HeroController.instance != null && playerGo == HeroController.instance.gameObject) {
            var hc = HeroController.instance;
            return hc == null || hc.cState.dead;
        } else {
            var animator = playerGo.GetComponent<tk2dSpriteAnimator>();
            if (animator != null && animator.CurrentClip != null) {
                string clipName = animator.CurrentClip.name.ToLower();
                if (clipName.Contains("death") || clipName.Contains("defeat") || clipName.Contains("dead")) {
                    return true;
                }
            }
            return !playerGo.activeInHierarchy;
        }
    }

    public bool IsPlayerDeadOrCocooned(GameObject playerGo) {
        if (playerGo == null) return true;
        if (IsPlayerDead(playerGo)) return true;

        if (HeroController.instance != null && playerGo == HeroController.instance.gameObject) {
            return ClientAddon.IsLocalPlayerCocooned;
        } else {
            if (ClientAddon.Instance != null) {
                foreach (var player in ClientAddon.Instance.GetPlayersInScene()) {
                    if (player.PlayerObject == playerGo) {
                        return ClientAddon.Instance.CocoonedPlayers.Contains(player.Id);
                    }
                }
            }
            return false;
        }
    }
}
