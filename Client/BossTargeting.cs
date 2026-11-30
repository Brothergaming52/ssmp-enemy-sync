using System.Collections.Generic;
using EnemySyncRevamped.Core;
using EnemySyncRevamped.Protocol;
using TMPro;
using UnityEngine;

namespace EnemySyncRevamped.Client;

/// <summary>
/// Large enemies switch between players every so often instead of chasing only their owner.
/// Only the owner redirects its FSMs' references to the hero; everyone shows the current
/// target's name in red.
/// </summary>
internal static class BossTargeting {
    private static readonly List<ushort> Candidates = new();
    private static readonly System.Random Random = new();

    private static ushort _taggedPlayer = ProtocolInfo.NoPlayer;
    private static TextMeshPro? _taggedText;
    private static Color _taggedOriginalColor;
    private static float _nextTagUpdate;

    public static void UpdateOwner(SyncedEnemy root) {
        var core = root.Core;
        if (core == null) return;
        if (!core.IsLarge || !EnemySync.Settings.BossTargetRotation || !root.gameObject.activeInHierarchy) {
            if (core.TargetId != ProtocolInfo.NoPlayer) Restore(root);
            return;
        }

        Players.FightCandidates(Candidates);
        if (Candidates.Count < 2) {
            // Alone: the game's own targeting is exactly right.
            if (core.TargetId != ProtocolInfo.NoPlayer) Restore(root);
            return;
        }

        double now = EnemySync.Host.Now;
        if (!Candidates.Contains(core.TargetId) || now >= core.NextRetargetAt) {
            Candidates.Remove(core.TargetId);
            core.TargetId = Candidates[Random.Next(Candidates.Count)];
            core.NextRetargetAt = now + 12 + Random.NextDouble() * 6;
            Log.Verbose($"'{core.Key}' now targets player {core.TargetId}");
        }

        var target = Players.GetPlayerObject(core.TargetId);
        if (target != null) Redirect(root, target);
    }

    /// <summary>Point every hero reference in the boss FSMs back at the local hero.</summary>
    public static void Restore(SyncedEnemy root) {
        if (root.Core != null) root.Core.TargetId = ProtocolInfo.NoPlayer;
        var hero = Players.HeroObject;
        if (hero != null) Redirect(root, hero);
    }

    private static void Redirect(SyncedEnemy root, GameObject target) {
        var hero = Players.HeroObject;
        if (hero == null) return;
        foreach (var fsm in root.FsmComponents) {
            if (fsm == null) continue;
            var variables = fsm.FsmVariables?.GameObjectVariables;
            if (variables == null) continue;
            foreach (var variable in variables) {
                if (variable == null) continue;
                var value = variable.Value;
                if (value == null || value == target) continue;
                // On the owner's machine, an enemy FSM can only know the local hero, or a
                // teammate we put there earlier.
                if (value == hero || Players.IsRemotePlayerObject(value)) variable.Value = target;
            }
        }
    }

    /// <summary>Shows the name of whoever the boss in this room is chasing in red.</summary>
    public static void UpdateNametags() {
        if (!EnemySync.Active) return;
        float now = Time.unscaledTime;
        if (now < _nextTagUpdate) return;
        _nextTagUpdate = now + 0.25f;

        ushort target = ProtocolInfo.NoPlayer;
        foreach (var root in EnemySync.Client.Roots) {
            if (!root.IsLarge || root.IsDeadNet || !root.Body.IsActive) continue;
            ushort id = root.EffectiveRole == GroupRole.Owner ? root.TargetId
                : root.EffectiveRole == GroupRole.Puppet ? root.RemoteTargetId
                : ProtocolInfo.NoPlayer;
            if (id != ProtocolInfo.NoPlayer) {
                target = id;
                break;
            }
        }

        if (target == _taggedPlayer && (target == ProtocolInfo.NoPlayer || _taggedText != null)) return;
        ClearTag();
        if (target == ProtocolInfo.NoPlayer) return;

        var text = FindNameTag(target);
        if (text == null) return;
        _taggedPlayer = target;
        _taggedText = text;
        _taggedOriginalColor = text.color;
        text.color = Color.red;
    }

    private static TextMeshPro? FindNameTag(ushort playerId) {
        GameObject? owner = playerId == Players.LocalId ? Players.HeroObject : Players.GetRemote(playerId)?.PlayerContainer;
        if (owner == null) return null;
        foreach (var text in owner.GetComponentsInChildren<TextMeshPro>(true)) {
            if (text != null && text.gameObject.name == "Username") return text;
        }
        return null;
    }

    private static void ClearTag() {
        if (_taggedText != null && _taggedText.color == Color.red) _taggedText.color = _taggedOriginalColor;
        _taggedText = null;
        _taggedPlayer = ProtocolInfo.NoPlayer;
    }

    public static void Reset() {
        ClearTag();
    }
}
