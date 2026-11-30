using System;
using EnemySyncRevamped.Core.Client;

namespace EnemySyncRevamped.Tests.Simulation;

/// <summary>
/// A fake Hornet. Health changes only through the paths the game has (damage, heal, take health),
/// each passing through the same hook points the mod patches, and <see cref="DisplayedHealth"/>
/// models the health display: it only updates when the game's own functions run.
/// </summary>
public sealed class SimHero : IHeroBody {
    private readonly SimClient _client;

    public SimHero(SimClient client) {
        _client = client;
    }

    public bool Exists => true;
    public bool Dead { get; private set; }
    public float X { get; private set; }
    public float Y { get; private set; }
    public float VelY;
    public bool OnGround => Y <= 0f;
    public bool InHazard;
    public bool OnSafeGround => OnGround && !InHazard && !Dead;

    public double InvulnerableUntil = -1;
    public bool Protected => _client.Now < InvulnerableUntil;

    public int Health { get; private set; } = 5;
    public int BlueHealth => 0;
    public int MaxHealth { get; set; } = 5;

    /// <summary>What the masks on screen show.</summary>
    public int DisplayedHealth { get; private set; } = 5;

    public bool AcceptingInput { get; private set; } = true;
    public bool Frozen { get; private set; }
    public bool SpriteHidden { get; private set; }
    public bool CocoonVisible { get; private set; }
    public int StrikeFeedbackCount { get; private set; }
    public int BreakFeedbackCount { get; private set; }
    public int CocoonPunches { get; private set; }

    /// <summary>The game's damage entry (HeroController.TakeDamage), including the mod's hooks.</summary>
    public void TakeDamage(int amount, bool terrainHazard = false) {
        if (Dead) return;
        if (_client.Cocoon.BlockHeroDamage(terrainHazard, amount)) return;
        if (Protected && !_client.Cocoon.KillInProgress) return;
        TakeHealthInternal(amount);
        if (!Dead) InvulnerableUntil = _client.Now + 1.0;
    }

    /// <summary>The game's health loss (PlayerData.TakeHealth), including the mod's hook.</summary>
    private void TakeHealthInternal(int amount) {
        if (_client.Cocoon.InterceptHealthLoss(amount)) return;
        Health = Math.Max(0, Health - amount);
        DisplayedHealth = Health;
        if (Health == 0) Die();
    }

    private void Die() {
        if (Dead) return;
        Dead = true;
        AcceptingInput = false;
        _client.OnHeroDied();
    }

    public void Respawn() {
        Dead = false;
        Health = MaxHealth;
        DisplayedHealth = Health;
        AcceptingInput = true;
        Frozen = false;
        SpriteHidden = false;
        InvulnerableUntil = -1;
        Y = 0;
    }

    public void Update(float dt) {
        if (Dead || Frozen || OnGround) return;
        VelY -= 30f * dt;
        Y = Math.Max(0f, Y + VelY * dt);
        if (OnGround) VelY = 0;
    }

    #region IHeroBody

    public void RelinquishControl() => AcceptingInput = false;

    public void RegainControl() {
        // The mod refuses this while cocooned (HeroController.RegainControl patch).
        if (_client.Cocoon.BlocksRegainControl) return;
        AcceptingInput = true;
    }

    public void AddHealth(int amount) {
        Health = Math.Min(MaxHealth, Health + amount);
        DisplayedHealth = Health;
    }

    public void TakeHealth(int amount) => TakeHealthInternal(amount);

    public void Teleport(float x, float y) {
        X = x;
        Y = y;
    }

    public void SetFrozen(bool frozen) {
        Frozen = frozen;
        if (frozen) VelY = 0;
    }

    public void HoldAt(float x, float y) {
        X = x;
        Y = y;
    }

    public void SetSpriteHidden(bool hidden) => SpriteHidden = hidden;
    public void ShowCocoon() => CocoonVisible = true;
    public void RemoveCocoon(bool burst) => CocoonVisible = false;
    public void CocoonStruck(float direction, float healthFraction) => CocoonPunches++;
    public void PlayStrikeFeedback(float direction) => StrikeFeedbackCount++;
    public void PlayBreakFeedback() => BreakFeedbackCount++;

    public void Kill() => TakeDamage(999);

    public void ForceDeath() {
        Health = 0;
        DisplayedHealth = 0;
        Die();
    }

    public bool TryGetHazardRespawn(out float x, out float y) {
        x = 0;
        y = 0;
        return true;
    }

    #endregion

    public void SetHealth(int health) {
        Health = health;
        DisplayedHealth = health;
    }

    public void SetMaxHealth(int max) {
        MaxHealth = max;
        SetHealth(max);
    }
}
