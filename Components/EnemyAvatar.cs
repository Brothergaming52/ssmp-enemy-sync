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
        if (!string.IsNullOrEmpty(_enemyName) && ActiveAvatars.TryGetValue(_enemyName, out var ea) && ea == this) {
            ActiveAvatars.Remove(_enemyName);
        }
    }

    private void OnEnable() {
        lastSentActiveState = null;
        lastSentPosition = null;
    }

    private void OnDisable() {
        if (isController && (enemyName.Contains("Summon") || enemyName.Contains("Stalactite"))) {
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
    private float settleTimer = 0.5f;

    private string puppetControlFsmState = "";
    private string lastSentInactiveCsv = "";
    private float lastChildStateSendTime = 0f;

    private float migrationCooldown = 0f;
    private const float MigrationCooldownDuration = 5f;

    private bool hasStartedMovingNatively = false;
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

    public readonly Dictionary<string, PlayMakerFSM> TrackedExternalFsms = new Dictionary<string, PlayMakerFSM>();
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
            lower.Contains("drip") || lower.Contains("spear") || lower.Contains("claw")) {
            return true;
        }
        return false;
    }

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
                Debug.Log($"[EnemySync] Disabled FSMs on puppet enemy '{enemyName}' (non-boss, target locked to {TargetPlayerId})");
            }
        }
    }

    private void Start() {
        enemyName = gameObject.name;
        ActiveAvatars[enemyName] = this;
        hm = GetComponent<HealthManager>();
        isBoss = hm != null && hm.hp > 100;

        targetPosition = transform.position;
        targetScaleX = transform.localScale.x;
        targetActive = gameObject.activeSelf;

        isController = false;
        controllerId = ushort.MaxValue;
        TargetPlayerId = ushort.MaxValue;

        hasStartedMovingNatively = false;

        Debug.Log($"[EnemySync] Enemy '{enemyName}' spawned locally (isBoss: {isBoss}, HP: {(hm != null ? hm.hp : -1)})");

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
        if (GameManager.instance == null || GameManager.instance.GameState != GlobalEnums.GameState.PLAYING || HeroController.instance == null) {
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
            isController = false;
            return;
        }

        bool isLocalPaused = (GameManager.instance != null && GameManager.instance.isPaused);
        if (isLocalPaused && isController) {
            ushort otherPlayerId = ushort.MaxValue;
            foreach (var player in ClientAddon.Instance.GetPlayersInScene()) {
                if (player.Id != ClientAddon.Instance.LocalPlayerId) {
                    otherPlayerId = player.Id;
                    break;
                }
            }
            if (otherPlayerId != ushort.MaxValue) {
                SetTargetAndController(TargetPlayerId != ushort.MaxValue ? TargetPlayerId : otherPlayerId, otherPlayerId);
            } else {
                ReleaseControl();
            }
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

        isController = (controllerId == ClientAddon.Instance.LocalPlayerId);

        if (rb != null && hasCachedBodyType) {
            if (isController || controllerId == ushort.MaxValue || spawnDelayTimer > 0f) {
                if (!wasController) {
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

        if (TargetPlayer != null) {
            Patches.TargetPatches.RedirectAllFsmTargetVariables(gameObject, TargetPlayer);
        }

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
                if (HeroController.instance != null && !IsPlayerDead(HeroController.instance.gameObject)) {
                    float dist = Vector2.Distance(HeroController.instance.transform.position, transform.position);
                    if (dist <= 35.0f) {
                        TryClaimEnemy();
                    }
                }
            }
        }
    }

    private void SyncAsController() {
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

            if (TargetPlayerId != ushort.MaxValue || isBoss || IsHazardOrSummonOrProjectile()) {
                bool positionChanged = !lastSentPosition.HasValue || Vector2.Distance(lastSentPosition.Value, currentPos) > 0.05f;
                shouldSend = activeChanged || positionChanged;
            } else {
                bool movedRange = !lastSentPosition.HasValue || Vector2.Distance(lastSentPosition.Value, currentPos) >= 1.0f;
                shouldSend = activeChanged || movedRange;
            }

            if (shouldSend) {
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

        if (!isBoss && !IsHazardOrSummonOrProjectile() && !isControllerValid) {
            Debug.Log($"[EnemySync] Controller for non-boss enemy '{enemyName}' no longer valid/active. Resetting to unclaimed.");
            controllerId = ushort.MaxValue;
            TargetPlayerId = ushort.MaxValue;
            noRespondCounter = 0f;
            if (rb != null && hasCachedBodyType) {
                rb.bodyType = originalBodyType;
            }
        }
    }

    public bool IsControllerDeadOrInvalid() {
        if (controllerId == ushort.MaxValue) return true;
        if (ClientAddon.Instance == null) return true;
        if (controllerId == ClientAddon.Instance.LocalPlayerId) {
            return HeroController.instance == null || IsPlayerDead(HeroController.instance.gameObject);
        } else {
            var player = ClientAddon.Instance.GetPlayer(controllerId);
            return player == null || !player.IsInLocalScene || player.PlayerObject == null || IsPlayerDead(player.PlayerObject);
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

            if (rb != null) {
                if (rb.bodyType != RigidbodyType2D.Kinematic) {
                    rb.bodyType = RigidbodyType2D.Kinematic;
                }
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            Vector3 diff = targetPosition - transform.position;
            float threshold = isBoss ? 15.0f : 25.0f;
            if (diff.magnitude > threshold || isStunned) {
                if (rb != null) rb.position = targetPosition;
                transform.position = targetPosition;
            } else {
                float effectiveLerpRate = (TargetPlayerId == ushort.MaxValue && !isBoss) ? 12.0f : 25.0f;
                Vector3 nextPos = Vector3.Lerp(transform.position, targetPosition, Time.deltaTime * effectiveLerpRate);
                if (rb != null) rb.MovePosition(nextPos);
                transform.position = nextPos;
            }
        }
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
                } else {
                    TargetPlayer = null;
                }
            }
        }
    }

    public void TriggerBossClaim() {
        if (!isBoss) return;
        if (!hasSentSyncRequest) {
            hasSentSyncRequest = true;
            hasStartedMovingNatively = true;
            Debug.Log($"[EnemySync] Boss '{enemyName}' trigger sequence initiated. Requesting sync subscription.");
            var reqPacket = new BossSyncRequestPacket { EnemyName = enemyName, Subscribe = true };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.BossSyncRequest, reqPacket);
        }
        if (controllerId == ushort.MaxValue) {
            ushort localId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue;
            if (localId != ushort.MaxValue) {
                Debug.Log($"[EnemySync] Local player {localId} triggered boss '{enemyName}' first! Claiming control.");
                SetTargetAndController(localId, localId);
            }
        }
    }

    private void UpdateBossTargeting() {
        if (ClientAddon.Instance == null) return;
        if (!isController) return;

        bool targetInvalid = false;
        if (TargetPlayer == null) {
            targetInvalid = true;
        } else {
            if (TargetPlayerId == ClientAddon.Instance.LocalPlayerId) {
                if (IsPlayerDeadOrCocooned(HeroController.instance.gameObject) || Vector2.Distance(HeroController.instance.transform.position, transform.position) > 50.0f) {
                    targetInvalid = true;
                }
            } else {
                var player = ClientAddon.Instance.GetPlayer(TargetPlayerId);
                if (player == null || !player.IsInLocalScene || player.PlayerObject == null || IsPlayerDeadOrCocooned(player.PlayerObject) || Vector2.Distance(player.PlayerObject.transform.position, transform.position) > 50.0f) {
                    targetInvalid = true;
                }
            }
        }

        if (targetInvalid) {
            SelectBossTarget();
        } else {
            bossTargetTimer -= Time.deltaTime;
            if (bossTargetTimer <= 0f) {
                bossTargetTimer = UnityEngine.Random.Range(15f, 20f);
                SelectBossTarget();
            }
        }
    }

    private void SelectBossTarget() {
        if (ClientAddon.Instance == null) return;
        if (!isController) return;

        var candidates = new List<ushort>();

        if (HeroController.instance != null && !IsPlayerDeadOrCocooned(HeroController.instance.gameObject)) {
            float dist = Vector2.Distance(HeroController.instance.transform.position, transform.position);
            if (dist <= 40.0f) {
                candidates.Add(ClientAddon.Instance.LocalPlayerId);
            }
        }

        foreach (var player in ClientAddon.Instance.GetPlayersInScene()) {
            if (player.PlayerObject != null && !IsPlayerDeadOrCocooned(player.PlayerObject)) {
                float dist = Vector2.Distance(player.PlayerObject.transform.position, transform.position);
                if (dist <= 40.0f) {
                    candidates.Add(player.Id);
                }
            }
        }

        if (candidates.Count > 0) {
            candidates.Sort();
            ushort selectedTargetId = candidates[UnityEngine.Random.Range(0, candidates.Count)];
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

        if (controllerId == ushort.MaxValue) {
            ushort localId = ClientAddon.Instance.LocalPlayerId;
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
        if (TargetPlayerId != targetId || controllerId != ctrlId) {
            Debug.Log($"[EnemySync] SetTargetAndController on '{enemyName}': Target = {targetId}, Controller = {ctrlId}");
        }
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
        targetPosition = new Vector3(pos.x, pos.y, transform.position.z);
        noRespondCounter = 0f;
    }

    public void SendAnimation(string clipName) {
        if (TargetPlayerId == ushort.MaxValue && !isBoss) return;

        var packet = new EnemyAnimationPacket {
            EnemyName = enemyName,
            ClipName = clipName
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyAnimation, packet);
    }

    public static bool IsProjectileOrSpawn(GameObject projectile, bool isBossContext = false) {
        if (projectile == null) return false;

        string rawName = projectile.name.ToLower();

        // 1. Explicit exclusion list for pure visual, audio, or particle effects
        if (rawName.Contains("particle") || rawName.Contains("hit effect") || rawName.Contains("spatter") ||
            rawName.Contains("dust") || rawName.Contains("flash") || rawName.Contains("slash") ||
            rawName.Contains("thunk") || rawName.Contains("audio") || rawName.Contains("sound") ||
            rawName.Contains("impact") || rawName.Contains("smoke") || rawName.Contains("puff") ||
            rawName.Contains("spark") || rawName.Contains("shatter")) {
            return false;
        }

        // 2. Boss or active boss context
        if (isBossContext || (ClientAddon.Instance?.GetActiveBoss() != null)) {
            return true;
        }

        // 3. HealthManager check (minions, summons, breakable hazards, secondary enemies)
        if (projectile.GetComponentInChildren<HealthManager>(true) != null) {
            return true;
        }

        // 4. Explicit keyword entries check
        bool explicitMatch = rawName.Contains("summon") || rawName.Contains("minion") || rawName.Contains("rock") ||
                            rawName.Contains("stalactite") || rawName.Contains("spike") || rawName.Contains("hazard") ||
                            rawName.Contains("blob") || rawName.Contains("beam") || rawName.Contains("laser") ||
                            rawName.Contains("fire") || rawName.Contains("flame") || rawName.Contains("acid") ||
                            rawName.Contains("pillar") || rawName.Contains("crystal") || rawName.Contains("orb") ||
                            rawName.Contains("projectile") || rawName.Contains("wave") || rawName.Contains("thorn") ||
                            rawName.Contains("drip") || rawName.Contains("spear") || rawName.Contains("claw") ||
                            rawName.Contains("stun") || rawName.Contains("daze") || rawName.Contains("ring") || rawName.Contains("confus") ||
                            rawName.Contains("spit") || rawName.Contains("shot") || rawName.Contains("bullet") || rawName.Contains("goo") ||
                            rawName.Contains("bomb") || rawName.Contains("ball") || rawName.Contains("spore") || rawName.Contains("venom") ||
                            rawName.Contains("slime") || rawName.Contains("mud") || rawName.Contains("grub") || rawName.Contains("fly") ||
                            rawName.Contains("hatchling") || rawName.Contains("dirt") || rawName.Contains("proj") || rawName.Contains("attack");
        if (explicitMatch) return true;

        // 5. Dynamic Component & Behavioral Inspection:
        // A) DamageHero component check (standard Hollow Knight hero damaging script)
        var damageHero = projectile.GetComponentInChildren<DamageHero>(true);
        if (damageHero != null) return true;

        // B) Check for any MonoBehaviour with "damage", "hazard", or "projectile" in component type name
        foreach (var comp in projectile.GetComponentsInChildren<MonoBehaviour>(true)) {
            if (comp == null) continue;
            string compTypeName = comp.GetType().Name.ToLower();
            if (compTypeName.Contains("damage") || compTypeName.Contains("hazard") || compTypeName.Contains("projectile") ||
                compTypeName.Contains("spawner") || compTypeName.Contains("minion") || compTypeName.Contains("summon")) {
                return true;
            }
        }

        // C) Collider2D (Trigger or Enemy/Projectile layer) + Rigidbody2D or PlayMakerFSM check
        var col = projectile.GetComponentInChildren<Collider2D>(true);
        if (col != null) {
            bool isTrigger = col.isTrigger;
            int layer = col.gameObject.layer;
            bool isEnemyOrProjLayer = (layer == 11 || layer == 17 || layer == 22 || layer == 13 || layer == 14);

            var rb = projectile.GetComponentInChildren<Rigidbody2D>(true);
            bool hasMovement = (rb != null && (rb.bodyType != RigidbodyType2D.Static || rb.linearVelocity.sqrMagnitude > 0.001f));

            var fsm = projectile.GetComponentInChildren<PlayMakerFSM>(true);
            bool hasFsm = (fsm != null);

            if ((isTrigger || isEnemyOrProjLayer) && (hasMovement || hasFsm)) {
                return true;
            }
        }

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

        ushort assignedControllerId = controllerId != ushort.MaxValue ? controllerId : (ClientAddon.Instance != null ? ClientAddon.Instance.LocalPlayerId : (ushort)0);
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

        var packet = new SpawnProjectilePacket {
            PrefabName = baseName,
            UniqueName = uniqueName,
            Position = new SSMP.Math.Vector2(projectile.transform.position.x, projectile.transform.position.y),
            Rotation = new SSMP.Math.Vector3(projectile.transform.eulerAngles.x, projectile.transform.eulerAngles.y, projectile.transform.eulerAngles.z),
            Velocity = new SSMP.Math.Vector2(vel.x, vel.y)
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
        if (fsmKey.StartsWith("scene:")) {
            ApplyExternalFsmState(fsmKey, stateName, pos, scaleX);
            return;
        }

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

        if (!fsmsCached) CacheFSMs();

        foreach (var fsm in fsms) {
            if (fsm != null && fsm.Fsm != null) {
                string currentKey = GetRelativePath(fsm.transform, transform) + ":" + fsm.FsmName;
                if (currentKey == fsmKey || fsm.FsmName == fsmKey) {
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

                    Patch_FsmEnterState.IsRemoteExecuting = true;
                    try {
                        fsm.Fsm.SetState(stateName);
                    } catch (Exception ex) {
                        Debug.LogWarning($"[EnemySync] Ignored exception forcing FSM '{fsmKey}' on '{enemyName}' to state '{stateName}': {ex.Message}");
                    } finally {
                        Patch_FsmEnterState.IsRemoteExecuting = false;
                    }
                    return;
                }
            }
        }
    }

    private GameObject? FindIncludingInactive(string scenePath) {
        if (string.IsNullOrEmpty(scenePath)) return null;

        string[] parts = scenePath.Split('/');
        if (parts.Length == 0) return null;

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (scene.IsValid()) {
            var rootObjects = scene.GetRootGameObjects();
            foreach (var root in rootObjects) {
                if (root != null && root.name == parts[0]) {
                    var current = root.transform;
                    bool found = true;
                    for (int i = 1; i < parts.Length; i++) {
                        var child = current.Find(parts[i]);
                        if (child == null) {
                            found = false;
                            break;
                        }
                        current = child;
                    }
                    if (found) {
                        return current.gameObject;
                    }
                }
            }
        }
        return BossSyncManager.FindGameObjectByScenePath(scenePath);
    }

    private void ApplyExternalFsmState(string fsmKey, string stateName, Vector2? pos = null, float? scaleX = null) {
        var parts = fsmKey.Split(new[] { ':' }, 3);
        if (parts.Length < 3) return;
        string scenePath = parts[1];
        string fsmName = parts[2];

        PlayMakerFSM? targetFsm = null;
        if (TrackedExternalFsms.TryGetValue(fsmKey, out var cachedFsm) && cachedFsm != null && cachedFsm.Fsm != null) {
            targetFsm = cachedFsm;
        } else {
            var go = FindIncludingInactive(scenePath);
            if (go != null) {
                foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
                    if (fsm != null && fsm.Fsm != null && fsm.FsmName == fsmName) {
                        targetFsm = fsm;
                        TrackedExternalFsms[fsmKey] = fsm;
                        break;
                    }
                }
            }
        }

        if (targetFsm != null) {
            var targetGo = targetFsm.gameObject;
            if (pos.HasValue && targetGo != null) {
                Vector3 newPos = new Vector3(pos.Value.x, pos.Value.y, targetGo.transform.position.z);
                targetGo.transform.position = newPos;
                if (targetGo.TryGetComponent<Rigidbody2D>(out var rbody)) {
                    rbody.position = new Vector2(pos.Value.x, pos.Value.y);
                    rbody.linearVelocity = Vector2.zero;
                }


            }
            if (scaleX.HasValue && targetGo != null) {
                var ls = targetGo.transform.localScale;
                targetGo.transform.localScale = new Vector3(scaleX.Value, ls.y, ls.z);
            }

            if (targetGo != null && (stateName.Contains("Antic") || stateName.Contains("Telegraph") || stateName.Contains("Warning") || stateName.Contains("Pause") || stateName.Contains("Summon") || stateName.Contains("Spawn") || stateName.Contains("Appear") || stateName.Contains("Activate") || stateName.Contains("Init") || stateName.Contains("Start") || stateName.Contains("Roar") || stateName.Contains("Burst"))) {
                targetGo.SetActive(true);
                foreach (var tr in targetGo.GetComponentsInChildren<Transform>(true)) {
                    if (tr != null) {
                        tr.gameObject.SetActive(true);
                    }
                }
            }

            Patch_FsmEnterState.IsRemoteExecuting = true;
            try {
                targetFsm.Fsm.SetState(stateName);
            } catch (Exception ex) {
                Debug.LogWarning($"[EnemySync] Ignored exception forcing external FSM '{fsmKey}' on '{targetGo?.name}' to state '{stateName}': {ex.Message}");
            } finally {
                Patch_FsmEnterState.IsRemoteExecuting = false;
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

        foreach (var kvp in TrackedExternalFsms) {
            var fsm = kvp.Value;
            if (fsm == null || fsm.Fsm == null || fsm.gameObject == null) continue;
            string stateName = fsm.Fsm.ActiveStateName;
            if (string.IsNullOrEmpty(stateName)) continue;

            if (stateName == "Land" || stateName == "Idle" || stateName == "End" || stateName == "Dormant" || stateName == "Destroy") continue;

            lastSentFsmStates[kvp.Key] = stateName;
            var extPos = fsm.gameObject.transform.position;
            var packet = new EnemyFsmStatePacket {
                EnemyName = enemyName,
                FsmName = kvp.Key,
                StateName = stateName,
                Position = new SSMP.Math.Vector2(extPos.x, extPos.y),
                ScaleX = fsm.gameObject.transform.localScale.x
            };
            ClientAddon.Instance.SendPacket(EnemySyncPacketId.EnemyFsmState, packet);
        }
    }

    public void SendChildStates() {
        if (!isController) return;

        if (Time.time - lastChildStateSendTime < 0.25f) return;

        var csv = GetInactiveChildrenCsv();
        if (csv == lastSentInactiveCsv) return;

        lastSentInactiveCsv = csv;
        lastChildStateSendTime = Time.time;

        var packet = new EnemyChildStatesPacket {
            EnemyName = enemyName,
            InactiveChildren = csv
        };
        ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyChildStates, packet);
    }

    public string GetInactiveChildrenCsv() {
        var inactivePaths = new List<string>();
        GetInactiveChildPathsRecursive(transform, "", inactivePaths);
        return string.Join(",", inactivePaths);
    }

    private void GetInactiveChildPathsRecursive(Transform t, string parentPath, List<string> inactivePaths) {
        for (int i = 0; i < t.childCount; i++) {
            var child = t.GetChild(i);
            string childPath = string.IsNullOrEmpty(parentPath) ? child.name : parentPath + "/" + child.name;
            if (!child.gameObject.activeSelf) {
                inactivePaths.Add(childPath);
            }
            GetInactiveChildPathsRecursive(child, childPath, inactivePaths);
        }
    }

    public void ApplyChildActiveStates(string inactiveChildrenCsv) {
        var inactiveSet = new HashSet<string>();
        if (!string.IsNullOrEmpty(inactiveChildrenCsv)) {
            var paths = inactiveChildrenCsv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in paths) {
                inactiveSet.Add(p.Trim());
            }
        }
        SetChildStatesRecursive(transform, "", inactiveSet);
    }

    private void SetChildStatesRecursive(Transform t, string parentPath, HashSet<string> inactiveSet) {
        for (int i = 0; i < t.childCount; i++) {
            var child = t.GetChild(i);
            string childPath = string.IsNullOrEmpty(parentPath) ? child.name : parentPath + "/" + child.name;

            bool shouldBeActive = !inactiveSet.Contains(childPath);
            if (child.gameObject.activeSelf != shouldBeActive) {
                child.gameObject.SetActive(shouldBeActive);
            }
            SetChildStatesRecursive(child, childPath, inactiveSet);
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
            // FOV-only position controller moved > 20u away with no combat target: release control so others can take position control
            ReleaseControl();
            return;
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
