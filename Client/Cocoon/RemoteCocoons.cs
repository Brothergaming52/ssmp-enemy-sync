using System.Collections.Generic;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Core.Client;
using EnemySyncRevamped.Protocol;
using UnityEngine;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Cocoons of teammates. The cocoon is a separate object that follows the teammate; it is not
/// parented to SSMP's player object, because SSMP reuses those objects for other players and
/// re-enables their children (the cause of players staying stuck as cocoons before).
/// Every view is removed when the teammate stands up, leaves the room or disconnects, and when
/// we change rooms or disconnect.
/// </summary>
internal static class RemoteCocoons {
    private static readonly Vector3 Offset = new(0f, 0.5f, -0.05f);

    private sealed class View {
        public GameObject Root = null!;
        public CocoonVisual Visual = null!;
        public Renderer? HiddenRenderer;
        public GameObject? PlayerObject;
        public float LastLocalStrikeAt = -100f;
    }

    private static readonly Dictionary<ushort, View> Views = new();
    private static readonly List<ushort> Scratch = new();

    public static int Count => Players.Statuses.CocoonedCount;

    public static void OnState(CocoonStatePacket packet) {
        var change = Players.Statuses.Apply(packet, Players.LocalId);
        ushort id = packet.PlayerId;
        switch (change) {
            case CocoonStatusTracker.Change.Ignored:
                return;
            case CocoonStatusTracker.Change.StoodUp:
                RemoveView(id);
                return;
        }

        if (!Players.Statuses.TryGetCocoon(id, out ushort hp, out ushort max)) {
            RemoveView(id);
            return;
        }
        if (!Views.TryGetValue(id, out var view)) return;
        view.Visual.SetHealth(max > 0 ? (float)hp / max : 1f);
        // Someone else struck it: show it here too (our own strikes already played feedback).
        if (change == CocoonStatusTracker.Change.Struck && Time.unscaledTime - view.LastLocalStrikeAt > 0.3f) {
            view.Visual.Punch(1f, 90f);
            CocoonFeedback.Strike(view.Root.transform.position, 90f);
        }
    }

    public static void Update() {
        if (!EnemySync.Active) {
            if (Views.Count > 0) ClearAll();
            return;
        }

        foreach (ushort id in Players.Statuses.CocoonedPlayers) {
            if (!Views.ContainsKey(id)) Scratch.Add(id);
        }
        foreach (ushort id in Scratch) TryCreateView(id);
        Scratch.Clear();

        foreach (var pair in Views) {
            var view = pair.Value;
            var obj = Players.GetRemote(pair.Key)?.PlayerObject;
            if (view.Root == null || obj == null || !obj.activeInHierarchy || obj != view.PlayerObject
                || !Players.Statuses.TryGetCocoon(pair.Key, out _, out _)) {
                Scratch.Add(pair.Key);
                continue;
            }
            view.Root.transform.position = obj.transform.position + Offset;
            if (view.HiddenRenderer != null && view.HiddenRenderer.enabled) view.HiddenRenderer.enabled = false;
        }
        foreach (ushort id in Scratch) RemoveView(id);
        Scratch.Clear();
    }

    private static void TryCreateView(ushort id) {
        var obj = Players.GetRemote(id)?.PlayerObject;
        if (obj == null || !obj.activeInHierarchy || !Players.Statuses.TryGetCocoon(id, out ushort hp, out ushort max)) return;

        var renderer = obj.GetComponent<Renderer>();
        var visual = CocoonVisual.Create($"EnemySync Cocoon {id}", null, obj.transform.position + Offset, renderer);
        visual.SetHealth(max > 0 ? (float)hp / max : 1f);

        var root = visual.gameObject;
        root.layer = 11; // Enemies layer: the hero's attacks can strike it.
        var collider = root.AddComponent<BoxCollider2D>();
        collider.isTrigger = true;
        collider.size = new Vector2(1.2f, 2f);
        var hitbox = root.AddComponent<RemoteCocoonHitbox>();
        hitbox.OwnerPlayerId = id;
        hitbox.Visual = visual;

        Renderer? hidden = null;
        if (renderer != null && renderer.enabled) {
            renderer.enabled = false;
            hidden = renderer;
        }

        Views[id] = new View { Root = root, Visual = visual, HiddenRenderer = hidden, PlayerObject = obj };
    }

    public static void NoteLocalStrike(ushort id) {
        if (Views.TryGetValue(id, out var view)) view.LastLocalStrikeAt = Time.unscaledTime;
    }

    private static void RemoveView(ushort id) {
        if (!Views.TryGetValue(id, out var view)) return;
        Views.Remove(id);
        if (view.HiddenRenderer != null) view.HiddenRenderer.enabled = true;
        if (view.Root != null) Object.Destroy(view.Root);
    }

    /// <summary>A teammate left our room or disconnected.</summary>
    public static void OnPlayerGone(ushort id) {
        Players.Statuses.Forget(id);
        RemoveView(id);
    }

    public static void ClearAll() {
        Scratch.Clear();
        Scratch.AddRange(Views.Keys);
        foreach (ushort id in Scratch) RemoveView(id);
        Scratch.Clear();
        Players.Statuses.ClearStates();
    }
}

/// <summary>Lets the local hero's attacks strike a teammate's cocoon.</summary>
internal sealed class RemoteCocoonHitbox : MonoBehaviour, IHitResponder {
    public ushort OwnerPlayerId;
    public CocoonVisual? Visual;
    private float _lastStrikeAt = -100f;

    public IHitResponder.HitResponse Hit(HitInstance damageInstance) {
        bool fromLocalHero = damageInstance.IsHeroDamage || damageInstance.RepresentingTool != null
                             || Players.IsLocalHeroObject(damageInstance.Source);
        if (!fromLocalHero || Players.IsRemotePlayerObject(damageInstance.Source)) return IHitResponder.Response.None;
        if (!EnemySync.Active || !Players.LocalHeroCanFight) return IHitResponder.Response.None;

        float now = Time.unscaledTime;
        if (now - _lastStrikeAt < 0.15f) return IHitResponder.Response.GenericHit;
        _lastStrikeAt = now;

        int damage = CocoonRules.StrikeDamage(damageInstance.DamageDealt, damageInstance.Multiplier);
        Net.Send(PacketId.CocoonHit, new CocoonHitPacket {
            TargetPlayerId = OwnerPlayerId,
            Damage = (ushort)Mathf.Clamp(damage, 1, ushort.MaxValue),
            Direction = damageInstance.Direction
        });

        if (Visual != null) Visual.Punch(1f, damageInstance.Direction);
        CocoonFeedback.Strike(transform.position, damageInstance.Direction);
        RemoteCocoons.NoteLocalStrike(OwnerPlayerId);
        return IHitResponder.Response.GenericHit;
    }
}
