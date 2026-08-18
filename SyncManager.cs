using System;
using UnityEngine;
using EnemySyncing.Components;

namespace EnemySyncing;

public class SyncManager : MonoBehaviour {
    public static SyncManager? Instance { get; private set; }

    public static float SuicideHoldTimer = 0f;

    private GameObject? suicideUiGo;
    private UnityEngine.UI.Text? cocoonUiText;
    private UnityEngine.UI.Text? suicideHintText;
    private static Font? _defaultFont;

    private void Awake() {
        if (Instance != null && Instance != this) {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    public static Font GetDefaultFont() {
        if (_defaultFont != null) return _defaultFont;
        try {
            _defaultFont = Font.CreateDynamicFontFromOSFont("Arial", 28);
        } catch { }
        if (_defaultFont == null) {
            foreach (var font in Resources.FindObjectsOfTypeAll<Font>()) {
                if (font != null) {
                    _defaultFont = font;
                    break;
                }
            }
        }
        return _defaultFont ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
    }

    private void Update() {
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return;

        // Continuous position lock & input suppression while cocooned
        if (ClientAddon.IsLocalPlayerCocooned && HeroController.instance != null) {
            if (ClientAddon.AreAllPlayersCocooned()) {
                Debug.Log("[EnemySync] All players in scene are cocooned or no survivors left. Triggering team wipe.");
                ClientAddon.TriggerNativeDeath();
                return;
            }

            var hc = HeroController.instance;
            hc.acceptingInput = false;

            // Lock position & switch to Kinematic after native physics/hazard settling has completed
            if (ClientAddon.LocalCocoonSafePosition != Vector3.zero) {
                hc.transform.position = ClientAddon.LocalCocoonSafePosition;
                if (hc.TryGetComponent<Rigidbody2D>(out var rb)) {
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    rb.linearVelocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                }
            }

            // Allow ESC key while cocooned so player can open pause menu / disconnect anytime
            if (Input.GetKeyDown(KeyCode.Escape)) {
                hc.acceptingInput = true;
            }
        }

        // Suicide detection and UI handling (only while cocooned)
        if (ClientAddon.IsLocalPlayerCocooned) {
            bool isPressed = false;
            if (Input.GetKey(KeyCode.Tab) || Input.GetKey(KeyCode.M) || Input.GetKey(KeyCode.Escape)) {
                isPressed = true;
            }
            if (InputHandler.Instance != null && InputHandler.Instance.inputActions != null) {
                var openMap = InputHandler.Instance.inputActions.OpenInventoryMap;
                var quickMap = InputHandler.Instance.inputActions.QuickMap;
                if ((openMap != null && (openMap.WasPressed || openMap.IsPressed)) ||
                    (quickMap != null && (quickMap.WasPressed || quickMap.IsPressed))) {
                    isPressed = true;
                }
            }

            if (isPressed) {
                SuicideHoldTimer += Time.deltaTime;
                if (SuicideHoldTimer >= 1.5f) {
                    SuicideHoldTimer = 0f;
                    Debug.Log("[EnemySync] Respawn hold threshold met. Triggering suicide respawn.");
                    ClientAddon.TriggerNativeDeath();
                }
            } else {
                SuicideHoldTimer = 0f;
            }

            UpdateSuicideUi();
        } else {
            SuicideHoldTimer = 0f;
            HideSuicideUi();
        }

        // Fallback scan: Ensure all active HealthManagers in scene have EnemyAvatar attached
        foreach (var hm in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None)) {
            if (hm != null && hm.gameObject != null && hm.gameObject.activeInHierarchy) {
                if (hm.gameObject.GetComponent<EnemyHitHandler>() == null) {
                    hm.gameObject.AddComponent<EnemyHitHandler>();
                }
                if (hm.gameObject.GetComponent<EnemyAvatar>() == null) {
                    var ea = hm.gameObject.AddComponent<EnemyAvatar>();
                    string pathName = hm.gameObject.name.Contains("_fs_") || hm.gameObject.name.StartsWith("scene:")
                        ? hm.gameObject.name
                        : Boss.BossSyncManager.GetFullScenePath(hm.transform);
                    ea.enemyName = pathName;
                }
            }
        }

        ScanAndSyncSceneHazards();
        CheckAndRestoreMissingEnemies();
        UpdateBossTargetUsernameTags();
    }

    private float hazardScanTimer = 0f;
    private void ScanAndSyncSceneHazards() {
        hazardScanTimer += Time.deltaTime;
        if (hazardScanTimer < 1.0f) return;
        hazardScanTimer = 0f;

        if (ClientAddon.Instance == null || !ClientAddon.Instance.IsSceneOwner) return;

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (!scene.IsValid()) return;

        foreach (var root in scene.GetRootGameObjects()) {
            if (root == null || !root.activeInHierarchy) continue;
            foreach (var tr in root.GetComponentsInChildren<Transform>(true)) {
                if (tr == null || tr.gameObject == null) continue;
                var go = tr.gameObject;

                // ONLY auto-attach EnemyAvatar to standalone scene hazard root objects (spikes, saws, stalactites)
                if (go.GetComponent<DamageHero>() != null) {
                    if (EnemyAvatar.IsBackgroundOrAmbientObject(go)) continue;

                    // If this object is a child of an enemy or health manager (e.g. Stab Hit, Slash Hit, attack range), SKIP IT!
                    if (go.transform.parent != null && (go.GetComponentInParent<HealthManager>() != null || go.transform.parent.GetComponentInParent<EnemyAvatar>() != null)) {
                        continue;
                    }

                    string gName = go.name.ToLower();
                    if (gName.Contains("hit") || gName.Contains("stab") || gName.Contains("slash") ||
                        gName.Contains("attack") || gName.Contains("bite") || gName.Contains("punch") ||
                        gName.Contains("range") || gName.Contains("detector") || gName.Contains("trigger") ||
                        gName.Contains("alert") || gName.Contains("helper") || gName.Contains("parry") ||
                        gName.Contains("patrol") || gName.Contains("turn") || gName.Contains("sight")) {
                        continue;
                    }

                    if (go.GetComponent<EnemyAvatar>() == null) {
                        var ea = go.AddComponent<EnemyAvatar>();
                        ea.enemyName = go.name;
                        ea.controllerId = ClientAddon.Instance.LocalPlayerId;
                        ea.TargetPlayerId = ClientAddon.Instance.LocalPlayerId;
                        ea.isController = true;
                    }
                }
            }
        }
    }


    private float restorationTimer = 0f;

    private void CheckAndRestoreMissingEnemies() {
        restorationTimer += Time.deltaTime;
        if (restorationTimer < 3.0f) return;
        restorationTimer = 0f;

        if (ClientAddon.Instance == null) return;

        var activeSceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;

        foreach (var kvp in ClientAddon.Instance.LastKnownPositions) {
            string enemyName = kvp.Key;
            Vector3 pos = kvp.Value;

            // Never auto-spawn projectiles or ephemeral spawns in background check!
            if (enemyName.Contains("_fs_")) continue;

            // Skip if enemy is confirmed dead by Scene Owner
            if (ClientAddon.DeadEnemies.Contains(enemyName)) continue;
            if (!string.IsNullOrEmpty(activeSceneName) && ClientAddon.SceneDeadEnemies.TryGetValue(activeSceneName, out var deadSet) && deadSet.Contains(enemyName)) continue;

            string lowerName = enemyName.ToLower();
            if (lowerName.Contains("fader") || lowerName.Contains("fade") || lowerName.Contains("canvas") || lowerName.Contains("hud") || lowerName.Contains("camera")) continue;

            // Strict Anti-Duplication check: Check if enemy already exists in ActiveAvatars or scene
            var ea = ClientAddon.Instance.FindEnemyAvatar(enemyName, autoSpawn: false);
            if (ea != null) {
                if (ea.gameObject != null && !ea.gameObject.activeSelf) {
                    // Enemy was disabled locally but is alive according to network state — restore it!
                    Debug.Log($"[EnemySync] Background routine restored missing enemy '{enemyName}'");
                    ea.gameObject.SetActive(true);
                    ea.ReEnableFSMs();
                }
            }
        }
    }


    private static readonly System.Collections.Generic.Dictionary<Component, Color> OriginalTextColors = new System.Collections.Generic.Dictionary<Component, Color>();

    private void UpdateBossTargetUsernameTags() {
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return;

        var activeBoss = Boss.BossSyncManager.GetActiveBoss();

        // ONLY activate red username indicator if a boss is actively fighting (claimed, past intro, with valid target)
        bool isBossActiveAndEngaged = activeBoss != null &&
                                     activeBoss.isBoss &&
                                     activeBoss.gameObject != null &&
                                     activeBoss.gameObject.activeInHierarchy &&
                                     activeBoss.controllerId != ushort.MaxValue &&
                                     activeBoss.hasStartedMovingNatively &&
                                     activeBoss.TargetPlayerId != ushort.MaxValue;

        ushort targetId = isBossActiveAndEngaged ? activeBoss!.TargetPlayerId : ushort.MaxValue;

        var players = new System.Collections.Generic.List<(ushort Id, string Username, GameObject Obj)>();

        // Local player
        ushort localId = ClientAddon.Instance.LocalPlayerId;
        string localName = ClientAddon.Instance.Api.ClientManager.Username ?? "";
        if (HeroController.instance != null && HeroController.instance.gameObject != null) {
            players.Add((localId, localName, HeroController.instance.gameObject));
        }

        // Remote players
        foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
            GameObject? pObj = p.PlayerObject;
            if (pObj == null) {
                try {
                    var containerProp = p.GetType().GetProperty("PlayerContainer");
                    if (containerProp != null) pObj = containerProp.GetValue(p) as GameObject;
                } catch { }
            }
            if (pObj != null) {
                players.Add((p.Id, p.Username ?? "", pObj));
            }
        }

        foreach (var (pId, pName, pObj) in players) {
            bool isTarget = (targetId != ushort.MaxValue && pId == targetId);

            // Search only player object and immediate parent (player container), NOT scene root canvas!
            Transform pTr = pObj.transform;
            var searchTransforms = new System.Collections.Generic.List<Transform> { pTr };
            if (pTr.parent != null && !pTr.parent.name.Contains("Scene") && !pTr.parent.name.Contains("Root")) {
                searchTransforms.Add(pTr.parent);
            }

            foreach (var tr in searchTransforms) {
                // Ensure nametag GameObject and its renderers are active/enabled if not cocooned
                bool isPlayerCocooned = (pId == localId) ? ClientAddon.IsLocalPlayerCocooned : (ClientAddon.Instance != null && ClientAddon.Instance.CocoonedPlayers.Contains(pId));
                if (!isPlayerCocooned) {
                    var usernameChild = tr.Find("Username");
                    if (usernameChild != null) {
                        if (!usernameChild.gameObject.activeSelf) usernameChild.gameObject.SetActive(true);
                        foreach (var r in usernameChild.GetComponentsInChildren<Renderer>(true)) {
                            if (r != null && !r.enabled) r.enabled = true;
                        }
                    }
                }

                // 1. Check UI Text components on player nametags
                foreach (var uiText in tr.GetComponentsInChildren<UnityEngine.UI.Text>(true)) {
                    if (uiText == null) continue;
                    string gName = uiText.gameObject.name.ToLower();
                    if (gName.Contains("suicide") || gName.Contains("cocoon") || gName.Contains("hud") || gName.Contains("health")) continue;

                    bool isNameTag = gName.Contains("name") || gName.Contains("tag") || gName.Contains("label") || gName.Contains("username") ||
                                    (!string.IsNullOrEmpty(pName) && uiText.text != null && uiText.text.Contains(pName));
                    if (!isNameTag) continue;

                    if (!OriginalTextColors.ContainsKey(uiText)) {
                        Color orig = uiText.color;
                        OriginalTextColors[uiText] = (orig == Color.red) ? Color.white : orig;
                    }
                    uiText.color = isTarget ? Color.red : OriginalTextColors[uiText];
                }

                // 2. Check 3D TextMesh components on player nametags
                foreach (var textMesh in tr.GetComponentsInChildren<TextMesh>(true)) {
                    if (textMesh == null) continue;
                    string gName = textMesh.gameObject.name.ToLower();
                    bool isNameTag = gName.Contains("name") || gName.Contains("tag") || gName.Contains("label") || gName.Contains("username") ||
                                    (!string.IsNullOrEmpty(pName) && textMesh.text != null && textMesh.text.Contains(pName));
                    if (!isNameTag) continue;

                    if (!OriginalTextColors.ContainsKey(textMesh)) {
                        Color orig = textMesh.color;
                        OriginalTextColors[textMesh] = (orig == Color.red) ? Color.white : orig;
                    }
                    textMesh.color = isTarget ? Color.red : OriginalTextColors[textMesh];
                }

                // 3. Dynamic check for TextMeshPro / TMP_Text components via Reflection
                foreach (var comp in tr.GetComponentsInChildren<Component>(true)) {
                    if (comp == null) continue;
                    string cName = comp.GetType().Name;
                    if (cName.Contains("TextMeshPro") || cName.Contains("TMP_Text")) {
                        try {
                            var colorProp = comp.GetType().GetProperty("color");
                            if (colorProp != null && colorProp.CanWrite) {
                                if (!OriginalTextColors.ContainsKey(comp)) {
                                    var val = colorProp.GetValue(comp);
                                    Color orig = (val is Color cVal) ? cVal : Color.white;
                                    OriginalTextColors[comp] = (orig == Color.red) ? Color.white : orig;
                                }
                                colorProp.SetValue(comp, isTarget ? Color.red : OriginalTextColors[comp]);
                            }
                        } catch { }
                    }
                }
            }
        }
    }


    private void UpdateSuicideUi() {
        if (suicideUiGo == null) {
            suicideUiGo = new GameObject("SuicideUiPrompt");
            var canvas = suicideUiGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10000;

            var scaler = suicideUiGo.AddComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            suicideUiGo.AddComponent<UnityEngine.UI.GraphicRaycaster>();

            // 1. Center Cocoon Text
            var textGo = new GameObject("CenterText");
            textGo.transform.SetParent(suicideUiGo.transform, false);
            cocoonUiText = textGo.AddComponent<UnityEngine.UI.Text>();

            var rect = textGo.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.offsetMin = new Vector2(0f, 60f);
            rect.offsetMax = new Vector2(0f, -60f);

            cocoonUiText.font = GetDefaultFont();
            cocoonUiText.fontSize = 34;
            cocoonUiText.alignment = TextAnchor.LowerCenter;
            cocoonUiText.supportRichText = true;

            var shadow = textGo.AddComponent<UnityEngine.UI.Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.95f);
            shadow.effectDistance = new Vector2(2f, -2f);

            // 2. Bottom-Right Corner Suicide Hint Text
            var hintGo = new GameObject("SuicideHintText");
            hintGo.transform.SetParent(suicideUiGo.transform, false);
            suicideHintText = hintGo.AddComponent<UnityEngine.UI.Text>();

            var hintRect = hintGo.GetComponent<RectTransform>();
            hintRect.anchorMin = new Vector2(1f, 0f);
            hintRect.anchorMax = new Vector2(1f, 0f);
            hintRect.pivot = new Vector2(1f, 0f);
            hintRect.anchoredPosition = new Vector2(-60f, 60f);
            hintRect.sizeDelta = new Vector2(600f, 80f);

            suicideHintText.font = GetDefaultFont();
            suicideHintText.fontSize = 28;
            suicideHintText.alignment = TextAnchor.LowerRight;
            suicideHintText.supportRichText = true;

            var hintShadow = hintGo.AddComponent<UnityEngine.UI.Shadow>();
            hintShadow.effectColor = new Color(0f, 0f, 0f, 0.95f);
            hintShadow.effectDistance = new Vector2(2f, -2f);
        }

        if (cocoonUiText != null) {
            cocoonUiText.text = $"<color=#ffd24a><b>COCOONED! (HP: {ClientAddon.LocalPlayerCocoonHp}/25)</b></color>\n<size=26>Awaiting revive from teammates...</size>";
        }

        if (suicideHintText != null) {
            string btnName = ClientAddon.GetQuickMapButtonName();
            if (SuicideHoldTimer > 0f) {
                int progress = Mathf.Clamp(Mathf.RoundToInt((SuicideHoldTimer / 1.5f) * 100f), 0, 100);
                suicideHintText.text = $"HOLD <color=#ff6666><b>[{btnName.ToUpper()}]</b></color> TO SUICIDE ({progress}%)";
            } else {
                suicideHintText.text = $"HOLD <color=#ff6666><b>[{btnName.ToUpper()}]</b></color> TO SUICIDE";
            }
        }
    }

    private void HideSuicideUi() {
        if (suicideUiGo != null) {
            Destroy(suicideUiGo);
            suicideUiGo = null;
            cocoonUiText = null;
            suicideHintText = null;
        }
    }
}
