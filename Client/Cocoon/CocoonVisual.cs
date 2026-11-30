using System;
using UnityEngine;
using Random = UnityEngine.Random;

namespace EnemySyncRevamped.Client;

/// <summary>
/// The cocoon sprite with hit feedback: a squash, a white flash, a shake and flying silk
/// shards on every strike, and growing wobble and a warmer tint as it gets close to breaking.
/// </summary>
internal sealed class CocoonVisual : MonoBehaviour {
    private const float PixelsPerUnit = 100f;

    private static Sprite? _sprite;
    private static Sprite? _shardSprite;
    private static Material? _flashMaterial;
    private static bool _flashMaterialSearched;

    private Transform _pivot = null!;
    private SpriteRenderer _body = null!;
    private SpriteRenderer? _flash;
    private float _baseScale = 1.5f;
    private float _punch;
    private float _shake;
    private float _flashAmount;
    private float _health = 1f;
    private float _seed;

    public static CocoonVisual Create(string name, Transform? parent, Vector3 position, Renderer? sortingReference) {
        var root = new GameObject(name);
        if (parent != null) {
            root.transform.SetParent(parent, false);
            root.transform.localPosition = position;
        } else {
            root.transform.position = position;
        }

        var visual = root.AddComponent<CocoonVisual>();
        visual._seed = Random.value * 10f;

        var pivot = new GameObject("Pivot");
        pivot.transform.SetParent(root.transform, false);
        visual._pivot = pivot.transform;

        visual._body = pivot.AddComponent<SpriteRenderer>();
        visual._body.sprite = GetSprite();

        var flashMaterial = GetFlashMaterial();
        if (flashMaterial != null) {
            var flash = new GameObject("Flash");
            flash.transform.SetParent(pivot.transform, false);
            visual._flash = flash.AddComponent<SpriteRenderer>();
            visual._flash.sprite = visual._body.sprite;
            visual._flash.sharedMaterial = flashMaterial;
            visual._flash.color = new Color(1f, 1f, 1f, 0f);
        }

        visual.ApplySorting(sortingReference);
        visual.Update();
        return visual;
    }

    private void ApplySorting(Renderer? reference) {
        int layer = reference != null ? reference.sortingLayerID : 0;
        int order = reference != null ? reference.sortingOrder + 1 : 30;
        _body.sortingLayerID = layer;
        _body.sortingOrder = order;
        if (_flash != null) {
            _flash.sortingLayerID = layer;
            _flash.sortingOrder = order + 1;
        }
    }

    public void SetHealth(float fraction) {
        _health = Mathf.Clamp01(fraction);
    }

    /// <summary>A teammate struck the cocoon.</summary>
    public void Punch(float strength, float hitDirection) {
        _punch = 1f;
        _shake = 0.09f * Mathf.Clamp(strength, 0.5f, 2f);
        _flashAmount = 1f;
        SpawnShards(5, hitDirection, 1f);
    }

    /// <summary>The cocoon broke open (revive).</summary>
    public void Burst() {
        SpawnShards(14, 90f, 1.6f);
    }

    private void Update() {
        float dt = Time.deltaTime;
        float t = Time.time;
        _punch = Mathf.MoveTowards(_punch, 0f, dt * 6f);
        _shake = Mathf.MoveTowards(_shake, 0f, dt * 0.6f);
        _flashAmount = Mathf.MoveTowards(_flashAmount, 0f, dt * 7f);

        float breathe = 1f + Mathf.Sin(t * 2.2f + _seed) * 0.025f;
        float squash = Mathf.Sin(_punch * Mathf.PI * 0.5f);
        _pivot.localScale = new Vector3(
            _baseScale * breathe * (1f + 0.22f * squash),
            _baseScale * breathe * (1f - 0.15f * squash),
            1f);

        Vector2 jitter = _shake > 0f ? Random.insideUnitCircle * _shake : Vector2.zero;
        float wobble = (1f - _health) * 5f * Mathf.Sin(t * 9f + _seed);
        _pivot.localPosition = new Vector3(jitter.x, jitter.y, 0f);
        _pivot.localRotation = Quaternion.Euler(0f, 0f, wobble);

        var tint = Color.Lerp(new Color(1f, 0.62f, 0.5f), Color.white, _health);
        _body.color = Color.Lerp(tint, new Color(1f, 1f, 0.9f), _flashAmount * 0.5f);
        if (_flash != null) _flash.color = new Color(1f, 1f, 1f, _flashAmount * 0.85f);
    }

    private void SpawnShards(int count, float hitDirection, float speedScale) {
        var sprite = GetShardSprite();
        Vector3 origin = _pivot.position;
        float baseAngle = hitDirection;
        for (int i = 0; i < count; i++) {
            var go = new GameObject("Cocoon Shard");
            go.transform.position = origin + (Vector3)(Random.insideUnitCircle * 0.3f);
            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingLayerID = _body.sortingLayerID;
            renderer.sortingOrder = _body.sortingOrder + 2;
            float angle = (baseAngle + Random.Range(-70f, 70f)) * Mathf.Deg2Rad;
            float speed = Random.Range(4f, 9f) * speedScale;
            var shard = go.AddComponent<CocoonShard>();
            shard.Velocity = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * speed + Vector2.up * 2f;
            shard.Spin = Random.Range(-720f, 720f);
            go.transform.localScale = Vector3.one * Random.Range(0.6f, 1.3f);
        }
    }

    public static Sprite GetSprite() {
        if (_sprite != null) return _sprite;
        try {
            var assembly = typeof(CocoonVisual).Assembly;
            string? resource = Array.Find(assembly.GetManifestResourceNames(), n => n.EndsWith("Hornet_death.png", StringComparison.OrdinalIgnoreCase));
            if (resource != null) {
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream != null) {
                    var bytes = new byte[stream.Length];
                    int read = 0;
                    while (read < bytes.Length) {
                        int n = stream.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    var texture = new Texture2D(2, 2);
                    if (texture.LoadImage(bytes)) {
                        _sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), PixelsPerUnit);
                        return _sprite;
                    }
                }
            }
        } catch (Exception e) {
            Log.WarnOnce("cocoon-sprite", $"Could not load the cocoon image: {e.Message}");
        }

        // Fallback: a soft white oval.
        var fallback = new Texture2D(32, 48);
        for (int y = 0; y < 48; y++) {
            for (int x = 0; x < 32; x++) {
                float dx = (x - 16f) / 14f;
                float dy = (y - 24f) / 22f;
                fallback.SetPixel(x, y, dx * dx + dy * dy <= 1f ? new Color(0.92f, 0.95f, 1f, 0.9f) : Color.clear);
            }
        }
        fallback.Apply();
        _sprite = Sprite.Create(fallback, new Rect(0, 0, 32, 48), new Vector2(0.5f, 0.5f), 32f);
        return _sprite;
    }

    private static Sprite GetShardSprite() {
        if (_shardSprite != null) return _shardSprite;
        var texture = new Texture2D(4, 4);
        for (int y = 0; y < 4; y++) {
            for (int x = 0; x < 4; x++) texture.SetPixel(x, y, new Color(0.95f, 0.95f, 1f, 1f));
        }
        texture.Apply();
        _shardSprite = Sprite.Create(texture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 40f);
        return _shardSprite;
    }

    /// <summary>A shader that draws the sprite as a solid white silhouette, for the hit flash.</summary>
    private static Material? GetFlashMaterial() {
        if (_flashMaterialSearched) return _flashMaterial;
        _flashMaterialSearched = true;
        try {
            var shader = Shader.Find("GUI/Text Shader");
            if (shader != null) _flashMaterial = new Material(shader);
        } catch {
            _flashMaterial = null;
        }
        return _flashMaterial;
    }
}

/// <summary>A small silk fragment flying off a struck cocoon.</summary>
internal sealed class CocoonShard : MonoBehaviour {
    public Vector2 Velocity;
    public float Spin;
    private float _age;
    private SpriteRenderer? _renderer;

    private const float Lifetime = 0.55f;

    private void Start() {
        _renderer = GetComponent<SpriteRenderer>();
    }

    private void Update() {
        float dt = Time.deltaTime;
        _age += dt;
        Velocity += Vector2.down * 22f * dt;
        transform.position += (Vector3)(Velocity * dt);
        transform.Rotate(0f, 0f, Spin * dt);
        if (_renderer != null) {
            var c = _renderer.color;
            c.a = Mathf.Clamp01(1f - _age / Lifetime);
            _renderer.color = c;
        }
        if (_age >= Lifetime) Destroy(gameObject);
    }
}
