using System;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace EnemySyncRevamped.Client;

/// <summary>Screen text while downed (health and give-up hint), and a hint when a teammate is down.</summary>
internal static class CocoonHud {
    private static GameObject? _canvas;
    private static Text? _center;
    private static Text? _corner;
    private static Font? _font;
    private static string _buttonName = "TAB";
    private static float _nextButtonLookup;

    public static void Update() {
        bool downed = EnemySync.Active && LocalCocoon.IsCocooned;
        bool teammateDown = EnemySync.Active && !LocalCocoon.IsDown && RemoteCocoons.Count > 0;
        if (!downed && !teammateDown) {
            Hide();
            return;
        }

        Ensure();
        if (_center == null || _corner == null) return;

        if (downed) {
            _center.text = $"<color=#ffd24a><b>DOWNED</b></color>  <size=26>cocoon {LocalCocoon.CurrentHp}/{LocalCocoon.MaxHp}</size>\n" +
                           "<size=24>A teammate can free you by striking your cocoon</size>";
            int progress = Mathf.RoundToInt(LocalCocoon.GiveUpProgress * 100f);
            string suffix = progress > 0 ? $" ({progress}%)" : string.Empty;
            _corner.text = $"Hold <color=#ff6666><b>[{ButtonName()}]</b></color> to give up{suffix}";
        } else {
            _center.text = "<size=24><color=#ffd24a>A teammate is down</color> — strike their cocoon to revive them</size>";
            _corner.text = string.Empty;
        }
    }

    private static string ButtonName() {
        float now = Time.unscaledTime;
        if (now < _nextButtonLookup) return _buttonName;
        _nextButtonLookup = now + 1f;
        _buttonName = "TAB";
        try {
            var handler = InputHandler.Instance;
            var action = handler != null ? handler.inputActions?.QuickMap : null;
            if (action == null || handler == null) return _buttonName;
            bool controller = handler.lastActiveController == InControl.BindingSourceType.DeviceBindingSource;
            foreach (var binding in action.Bindings) {
                if (binding == null || string.IsNullOrEmpty(binding.Name)) continue;
                bool isDevice = binding.BindingSourceType == InControl.BindingSourceType.DeviceBindingSource;
                if (isDevice == controller) {
                    _buttonName = binding.Name.ToUpperInvariant();
                    break;
                }
            }
        } catch {
            // Keep the default name.
        }
        return _buttonName;
    }

    private static void Ensure() {
        if (_canvas != null) return;
        _canvas = new GameObject("EnemySync Cocoon HUD");
        Object.DontDestroyOnLoad(_canvas);
        var canvas = _canvas.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10000;
        var scaler = _canvas.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;

        _center = CreateText("Center", 32, TextAnchor.LowerCenter);
        var centerRect = _center.rectTransform;
        centerRect.anchorMin = new Vector2(0f, 0f);
        centerRect.anchorMax = new Vector2(1f, 0f);
        centerRect.pivot = new Vector2(0.5f, 0f);
        centerRect.anchoredPosition = new Vector2(0f, 140f);
        centerRect.sizeDelta = new Vector2(0f, 120f);

        _corner = CreateText("Corner", 26, TextAnchor.LowerRight);
        var cornerRect = _corner.rectTransform;
        cornerRect.anchorMin = new Vector2(1f, 0f);
        cornerRect.anchorMax = new Vector2(1f, 0f);
        cornerRect.pivot = new Vector2(1f, 0f);
        cornerRect.anchoredPosition = new Vector2(-60f, 60f);
        cornerRect.sizeDelta = new Vector2(700f, 60f);
    }

    private static Text CreateText(string name, int size, TextAnchor anchor) {
        var go = new GameObject(name);
        go.transform.SetParent(_canvas!.transform, false);
        var text = go.AddComponent<Text>();
        text.font = GetFont();
        text.fontSize = size;
        text.alignment = anchor;
        text.supportRichText = true;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.color = Color.white;
        var shadow = go.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.95f);
        shadow.effectDistance = new Vector2(2f, -2f);
        return text;
    }

    private static Font? GetFont() {
        if (_font != null) return _font;
        try {
            _font = Font.CreateDynamicFontFromOSFont("Arial", 28);
        } catch {
            _font = null;
        }
        if (_font == null) {
            foreach (string builtin in new[] { "LegacyRuntime.ttf", "Arial.ttf" }) {
                try {
                    _font = Resources.GetBuiltinResource<Font>(builtin);
                    if (_font != null) break;
                } catch {
                    // Not present in this Unity version.
                }
            }
        }
        if (_font == null) {
            foreach (var font in Resources.FindObjectsOfTypeAll<Font>()) {
                if (font != null) {
                    _font = font;
                    break;
                }
            }
        }
        return _font;
    }

    private static void Hide() {
        if (_canvas == null) return;
        Object.Destroy(_canvas);
        _canvas = null;
        _center = null;
        _corner = null;
    }
}
