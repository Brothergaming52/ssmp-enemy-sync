namespace EnemySyncRevamped.Core;

public enum GroupRole : byte {
    /// <summary>Nobody simulates it for others; every client runs it on its own.</summary>
    Unowned = 0,
    /// <summary>This client runs the enemy's AI and sends its state to everyone.</summary>
    Owner = 1,
    /// <summary>Another client owns it; the local copy follows the owner's state.</summary>
    Puppet = 2
}

public enum OwnershipAction : byte {
    None = 0,
    Claim = 1,

    /// <summary>Give it up and hand it to a teammate near it.</summary>
    Release = 2,

    /// <summary>Give it up: the enemy is not active, so nobody needs to run it.</summary>
    ReleaseInactive = 3
}

public struct OwnershipInput {
    /// <summary>Local hero exists, is alive, not cocooned and the game is not paused.</summary>
    public bool HeroCanFight;

    /// <summary>The enemy's object is active in the scene.</summary>
    public bool EnemyActive;

    public float DistanceToHero;

    /// <summary>For puppets: the owner seems unable to fight it (far, cocooned, silent or gone).</summary>
    public bool OwnerAway;

    /// <summary>For puppets: the owner has sent nothing for seconds (stalled, crashed, or its copy is gone).</summary>
    public bool OwnerSilent;

    public double Now;
}

public struct OwnershipTimers {
    public double FarSince;
    public double InactiveSince;

    public static OwnershipTimers Create() => new() { FarSince = -1, InactiveSince = -1 };
}

/// <summary>
/// Client-side rules for when to ask for, or give up, ownership of an enemy.
/// The server has the final word; this only decides when to ask.
/// </summary>
public sealed class OwnershipPolicy {
    public float ClaimRadius = 18f;
    public float StealRadius = 12f;
    public float ReleaseRadius = 40f;
    public float ReleaseDelay = 5f;
    public float InactiveReleaseDelay = 2f;

    public OwnershipAction Decide(GroupRole role, in OwnershipInput input, ref OwnershipTimers timers) {
        switch (role) {
            case GroupRole.Owner:
                return DecideAsOwner(input, ref timers);
            case GroupRole.Unowned:
                timers = OwnershipTimers.Create();
                if (input.HeroCanFight && input.EnemyActive && input.DistanceToHero <= ClaimRadius) {
                    return OwnershipAction.Claim;
                }
                return OwnershipAction.None;
            case GroupRole.Puppet:
                timers = OwnershipTimers.Create();
                // A silent owner leaves the enemy frozen on every screen: anyone in normal claim range takes it.
                float reach = input.OwnerSilent ? ClaimRadius : StealRadius;
                if (input.HeroCanFight && input.EnemyActive && (input.OwnerAway || input.OwnerSilent) && input.DistanceToHero <= reach) {
                    return OwnershipAction.Claim;
                }
                return OwnershipAction.None;
            default:
                return OwnershipAction.None;
        }
    }

    private OwnershipAction DecideAsOwner(in OwnershipInput input, ref OwnershipTimers timers) {
        if (!input.HeroCanFight) return OwnershipAction.Release;

        if (!input.EnemyActive) {
            if (timers.InactiveSince < 0) timers.InactiveSince = input.Now;
            else if (input.Now - timers.InactiveSince >= InactiveReleaseDelay) return OwnershipAction.ReleaseInactive;
            return OwnershipAction.None;
        }
        timers.InactiveSince = -1;

        if (input.DistanceToHero > ReleaseRadius) {
            if (timers.FarSince < 0) timers.FarSince = input.Now;
            else if (input.Now - timers.FarSince >= ReleaseDelay) return OwnershipAction.Release;
        } else {
            timers.FarSince = -1;
        }
        return OwnershipAction.None;
    }
}
