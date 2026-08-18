using UnityEngine;
using EnemySyncing.Networking;

namespace EnemySyncing.Components;

public class EnemyHitHandler : MonoBehaviour {
    private HealthManager? hm;
    public bool DoNotSend = false;
    /// <summary>
    /// When true, the next HP change detected in Update() will NOT send an EnemyHpPacket
    /// because HandleEnemyTakeDamage already sent one. Reset after one suppression.
    /// </summary>
    public bool SuppressNextHpSync = false;
    private EnemyAvatar? ea;
    private int lastHp;

    public float damageMultiplier = 1f;

    private void Start() {
        hm = GetComponent<HealthManager>();
        ea = GetComponent<EnemyAvatar>();
        if (hm != null) {
            lastHp = hm.hp;
        }
    }

    private void Update() {
        if (hm == null || ea == null) return;
        if (ClientAddon.Instance == null || ClientAddon.Instance.Api == null || !ClientAddon.Instance.Api.NetClient.IsConnected) return;

        // Dynamically scale damage multiplier based on players in the scene
        int playerCount = 1;
        if (ClientAddon.Instance != null) {
            int remoteCount = 0;
            foreach (var p in ClientAddon.Instance.GetPlayersInScene()) {
                remoteCount++;
            }
            playerCount += remoteCount;
        }
        damageMultiplier = 1f / playerCount;

        // Only controller sends authoritative HP updates
        if (ea != null && ea.isController) {
            if (hm.hp != lastHp) {
                lastHp = hm.hp;

                // If HandleEnemyTakeDamage already sent the HP packet for this change,
                // skip the duplicate send.
                if (SuppressNextHpSync) {
                    SuppressNextHpSync = false;
                    return;
                }

                string nameKey = (ea != null && !string.IsNullOrEmpty(ea.enemyName)) ? ea.enemyName : Boss.BossSyncManager.GetFullScenePath(transform);
                var hpPacket = new EnemyHpPacket {
                    EnemyName = nameKey,
                    Hp = hm.hp
                };
                ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyHp, hpPacket);
            }
        }
    }

    public void ProcessHit(HitInstance hitInstance) {
        if (hm == null) return;

        if (!DoNotSend) {
            string targetName = (ea != null && !string.IsNullOrEmpty(ea.enemyName)) ? ea.enemyName : Boss.BossSyncManager.GetFullScenePath(transform);
            var dmgPacket = new EnemyTakeDamagePacket {
                EnemyName = targetName,
                AttackerPlayerId = ClientAddon.Instance?.LocalPlayerId ?? ushort.MaxValue,
                DamageDealt = hitInstance.DamageDealt,
                Direction = hitInstance.Direction,
                AttackType = (int)hitInstance.AttackType,
                Multiplier = hitInstance.Multiplier,
                MagnitudeMultiplier = hitInstance.MagnitudeMultiplier,
                NailElement = (int)hitInstance.NailElement,
                NonLethal = hitInstance.NonLethal,
                CriticalHit = hitInstance.CriticalHit,
                CanWeakHit = hitInstance.CanWeakHit,
                DamageScalingLevel = hitInstance.DamageScalingLevel,
                SpecialType = (int)hitInstance.SpecialType
            };
            ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyTakeDamage, dmgPacket);
        } else {
            DoNotSend = false;
        }
    }
}
