using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Sound and impact effects for cocoon strikes. Uses the game's own enemy-hit sound and nail
/// impact effect when they are loaded, and a built-in synthesized sound otherwise, so there is
/// always feedback. Plays through the game's sound effects mixer so the volume settings apply.
/// </summary>
internal static class CocoonFeedback {
    private static AudioSource? _source;
    private static AudioClip? _gameStrike;
    private static AudioClip? _gameBreak;
    private static AudioClip? _synthStrike;
    private static AudioClip? _synthBreak;
    private static GameObject? _impactPrefab;
    private static bool _impactFailed;
    private static string _searchedScene = string.Empty;

    public static void Strike(Vector3 position, float direction) {
        SearchGameAssets();
        Play(_gameStrike != null ? _gameStrike : SynthStrike(), 0.9f, UnityEngine.Random.Range(0.9f, 1.1f));
        SpawnImpact(position, direction);
    }

    public static void Break(Vector3 position) {
        SearchGameAssets();
        Play(_gameBreak != null ? _gameBreak : SynthBreak(), 1f, 1f);
        SpawnImpact(position, 90f);
    }

    private static void Play(AudioClip clip, float volume, float pitch) {
        try {
            EnsureSource();
            if (_source == null) return;
            if (_source.outputAudioMixerGroup == null) _source.outputAudioMixerGroup = FindSfxGroup();
            _source.pitch = pitch;
            _source.PlayOneShot(clip, volume);
        } catch (Exception e) {
            Log.WarnOnce("cocoon-audio", $"Could not play cocoon sound: {e.Message}");
        }
    }

    private static void EnsureSource() {
        if (_source != null) return;
        var go = new GameObject("EnemySync Cocoon Audio");
        Object.DontDestroyOnLoad(go);
        _source = go.AddComponent<AudioSource>();
        _source.playOnAwake = false;
        _source.spatialBlend = 0f;
        _source.outputAudioMixerGroup = FindSfxGroup();
    }

    private static AudioMixerGroup? FindSfxGroup() {
        var hero = Players.Hero;
        if (hero == null) return null;
        foreach (var source in hero.GetComponentsInChildren<AudioSource>(true)) {
            if (source != null && source.outputAudioMixerGroup != null) return source.outputAudioMixerGroup;
        }
        return null;
    }

    /// <summary>Looks for the game's sounds/effects once per room until found.</summary>
    private static void SearchGameAssets() {
        string scene = SceneManager.GetActiveScene().name;
        if (scene == _searchedScene) return;
        _searchedScene = scene;
        if (_gameStrike != null && _gameBreak != null && _impactPrefab != null) return;

        // These fields are private in the game, so they are read through reflection.
        try {
            if (_gameBreak == null || _impactPrefab == null) {
                foreach (var cocoon in Resources.FindObjectsOfTypeAll<HealthCocoon>()) {
                    if (cocoon == null) continue;
                    var fields = Traverse.Create(cocoon);
                    if (_gameBreak == null) _gameBreak = fields.Field("deathSound").GetValue<AudioClip>();
                    if (_impactPrefab == null) {
                        var effects = fields.Field("slashEffects").GetValue<GameObject[]>();
                        if (effects != null) {
                            foreach (var effect in effects) {
                                if (effect != null) {
                                    _impactPrefab = effect;
                                    break;
                                }
                            }
                        }
                    }
                    if (_gameBreak != null && _impactPrefab != null) break;
                }
            }

            if (_gameStrike == null) {
                foreach (var effects in Resources.FindObjectsOfTypeAll<EnemyDeathEffects>()) {
                    if (effects == null) continue;
                    var clip = Traverse.Create(effects).Field("enemyDamageAudio").Field("Clip").GetValue<AudioClip>();
                    if (clip != null) {
                        _gameStrike = clip;
                        break;
                    }
                }
            }

            if (_impactPrefab == null) {
                foreach (var hm in Resources.FindObjectsOfTypeAll<HealthManager>()) {
                    if (hm == null) continue;
                    var prefab = Traverse.Create(hm).Field("strikeNailPrefab").GetValue<GameObject>();
                    if (prefab != null) {
                        _impactPrefab = prefab;
                        break;
                    }
                }
            }
        } catch (Exception e) {
            Log.WarnOnce("cocoon-assets", $"Could not look up game hit effects: {e.Message}");
        }
    }

    private static void SpawnImpact(Vector3 position, float direction) {
        if (_impactPrefab == null || _impactFailed) return;
        try {
            var effect = Object.Instantiate(_impactPrefab, position, Quaternion.Euler(0f, 0f, direction));
            effect.SetActive(true);
            Object.Destroy(effect, 1.5f);
        } catch (Exception e) {
            _impactFailed = true;
            Log.WarnOnce("cocoon-impact", $"Game impact effect unavailable, using built-in effects only: {e.Message}");
        }
    }

    private static AudioClip SynthStrike() {
        if (_synthStrike != null) return _synthStrike;
        _synthStrike = Synthesize("EnemySync Cocoon Strike", 0.14f, (t, noise) => {
            double thump = Math.Sin(2 * Math.PI * 140 * t) * Math.Exp(-t * 24);
            double crack = Math.Sin(2 * Math.PI * 2100 * t) * Math.Exp(-t * 90) * 0.35;
            return (noise * 0.5 * Math.Exp(-t * 45) + thump * 0.8 + crack) * 0.6;
        });
        return _synthStrike;
    }

    private static AudioClip SynthBreak() {
        if (_synthBreak != null) return _synthBreak;
        _synthBreak = Synthesize("EnemySync Cocoon Break", 0.45f, (t, noise) => {
            double thump = Math.Sin(2 * Math.PI * 85 * t) * Math.Exp(-t * 9);
            double tear = noise * Math.Exp(-t * 11) * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 23 * t));
            return (thump * 0.9 + tear * 0.7) * 0.6;
        });
        return _synthBreak;
    }

    private static AudioClip Synthesize(string name, float seconds, Func<double, double, double> wave) {
        const int rate = 44100;
        int samples = Mathf.Max(1, (int)(rate * seconds));
        var data = new float[samples];
        var random = new System.Random(1234);
        for (int i = 0; i < samples; i++) {
            double t = (double)i / rate;
            double noise = random.NextDouble() * 2 - 1;
            data[i] = (float)Math.Max(-1, Math.Min(1, wave(t, noise)));
        }
        var clip = AudioClip.Create(name, samples, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
