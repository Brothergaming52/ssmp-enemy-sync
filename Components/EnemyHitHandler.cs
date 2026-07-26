using UnityEngine;
using EnemySyncing.Networking;

namespace EnemySyncing.Components;

public class EnemyHitHandler : MonoBehaviour {
    private HealthManager? hm;
    public bool DoNotSend = false;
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
                var hpPacket = new EnemyHpPacket {
                    EnemyName = !string.IsNullOrEmpty(ea.enemyName) ? ea.enemyName : gameObject.name,
                    Hp = hm.hp
                };
                ClientAddon.Instance?.SendPacket(EnemySyncPacketId.EnemyHp, hpPacket);
            }
        }
    }

    public void ProcessHit(HitInstance hitInstance) {
        if (hm == null) return;

        if (!DoNotSend) {
            string targetName = (ea != null && !string.IsNullOrEmpty(ea.enemyName)) ? ea.enemyName : gameObject.name;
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
