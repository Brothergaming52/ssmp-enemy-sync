# Changelog

All notable changes to the **SSMP Enemy Syncing Addon** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [2.0.0] - 2026-11-30

Complete rebuild of the enemy sync. Not compatible with 1.x: every player must update.

### Fixed
- Boss and enemy kills by one player not reaching the other (enemy vanished without death animation, reward or arena unlock, leaving players stuck). Every client now runs the game's own death code for every shared enemy.
- Enemies flying away, up out of the map or out of arenas (e.g. during a rolling attack or a stun), mostly when players entered a room together. A copy's physics is now switched off only while it is actually following its owner's position, and copies no longer guess ahead along the owner's velocity. Players no longer need to enter rooms one by one.
- Boss minions (e.g. Moss Mother's) missing on one screen, hitting a player while invisible, or ignoring a teammate's hits and never hurting them. Each game rolled its own number of minions, and copies that did not match were kept as local enemies or paired with the wrong minion.
- Arena and gauntlet enemies not appearing after their intro, and arenas not finishing. Deaths of enemies that had not spawned yet on a client are applied as soon as they appear, so every client's arena counts them.
- Enemies staying invisible or impossible to hit on one screen when their "appear" state arrived late or was missed. State changes are replayed in order (a late one is waited for briefly), and the owner also sends whether the enemy is shown and can be hit.
- Enemies disappearing although nobody killed them (e.g. after resting at a bench). The addon no longer disables enemies from network messages and forgets a room's state once everyone has left it.
- Bosses freezing for everyone after a handover (owner paused, went down, left or disconnected). PlayMaker raises a state's exit (FINISHED, waits, animation ends) only once; a copy now remembers the exits it held back while following the owner and sends them again when it stops following, after catching up with the owner's last state.
- An enemy's grabs, roar stuns, control locks, pushes, silk drains and scripted hits taking the wrong player: they now apply only on the game of the player the enemy is after (its owner's player, or the teammate it targets during boss target rotation). Releases always go through.
- Teammates' hits damaging an enemy that was blocking or invincible on the owner's side; deaths reported by a player who lost ownership while the report was in flight being dropped; an older cocoon status arriving late overwriting a newer one; enemies killed as a side effect of applying another enemy's death not reporting it.
- Released enemies passing through "nobody owns it" (each game running its own copy): they now go straight to the nearest standing teammate. A silent owner's enemies are taken over from normal claim range.
- A player who arrived later and then took over a spawner reusing IDs of dead spawns.
- Deaths, hits, HP and state changes being silently dropped when two happened in the same network tick (all messages are now sent as collections).
- Kills by a non-host player getting stuck at 0 HP (the old "scene owner verification" never actually killed the enemy).
- Scene ownership never being reassigned when its holder left the room or disconnected.
- Cocoon health display showing more masks than the real health after a revive. Health is no longer written directly; the game's own heal/damage functions are used.
- Players staying visible as cocoons on other screens after a team wipe (cocoon visuals were attached to SSMP's reused player objects).
- Performance cost of scanning every enemy each frame and every scene object each second.

### Added
- Enemies created during play (summons, spawners) are shared. The owner of the spawning enemy announces each spawn; other clients pair their own copy with it, remove spawns the owner does not have, and create the ones their game did not make. The server keeps the living spawns, so players entering the room get them, and a spawn the owner's game removes without a death is removed everywhere. When the spawner changes owner, the new owner's spawns win.
- Random-number sync: the owner sends a random seed with every FSM state, and copies run that state with the same seed, so enemies' random choices (attacks, positions, number of minions) match on every screen. Host setting `RandomSync`.
- Server-side authority for enemy ownership, deaths and room state (runs in the host's game). Ownership is versioned, so late or duplicated messages can never undo a newer state.
- Remote copies act out the owner's PlayMaker FSM states, so enemy attacks and projectiles exist on every screen and can hit every player.
- Ownership hand-over when the owner walks away, goes down, pauses, leaves or disconnects; a sleeping boss goes to whoever wakes it.
- Players entering a room get its current state (owners, deaths, HP, FSM states, downed teammates).
- Cocoon hit feedback: squash, flash, shake, silk fragments and hit/break sounds (the game's own sounds when available).
- Hazards move a cocoon back to safe ground; 2 seconds of protection after a revive.
- BepInEx config file with host-controlled gameplay settings (enemy health scaling, cocoon health, revive health, boss target rotation, random sync).
- Unit tests for the network protocol and server authority, and multiplayer simulations: the real sync code, several simulated players and a bad network (delay, loss, duplicates, reordering) playing boss fights, arenas (entering together or one arriving late), summons (including a Moss Mother-like boss whose minions differ in each game), room changes, revives and team wipes against a fake game with simple physics.

### Changed
- All client sync logic lives in game-independent classes (`Core/Client`), so it can be tested; the Unity side only connects it to the game.

### Removed
- Projectile/hazard network spawning and the "missing enemy auto-spawner" (projectiles now come from each client's own copy of the enemy).
- Per-frame scene-wide hazard scanning and name-based heuristics.

---

## [1.0.1] - 2026-08-18

### Added
- **Native BepInEx Plugin Loader (`EnemySyncingPlugin`)**:
  - Registered as `bg52.enemysync.ssmp` with dependency on `ssmp`.
  - Enables automatic addon discovery and seamless 1-click installation via Thunderstore / r2modman into `BepInEx/plugins/`.
- **Boss Target HUD Indicators**:
  - Dynamically changes the active boss's target player nametag to **Red** across UI Text, 3D TextMesh, and TextMeshPro components.
  - Reverts back to original color when the boss switches targets or dies.
- **Corpse Snapshot & Death Synchronization**:
  - Added corpse position, rotation, and knockback velocity synchronization on enemy defeat.
- **Scene Owner Death Verification**:
  - Added `VerifyEnemyDieRequest` and `SceneOwnerNotify` packets to prevent phantom duplicate spawns and desyncs.
- **Enhanced Projectile Synchronization**:
  - Added projectile animation clip and `ScaleX` scale synchronization across network.
- **Anti-Duplication Watchdog**:
  - Background entity monitor to restore disabled alive entities and clean up dead entities across scenes.

### Changed
- Overhauled PlayMaker FSM distance and position overrides (`GetDistance`, `GetXDistance`, `GetYDistance`, `GetPosition`) for precise target tracking.
- Improved Downed Cocoon mechanics, suicide keybind prompt UI, and team wipe resolution.

### Fixed
- Fixed desync where enemies would fail to register deaths from non-host clients.
- Fixed boss targeting becoming stuck after player death or scene transitions.

---

## [1.0.0] - 2026-07-26

### Added
- **Initial Release of SSMP Enemy Syncing Addon**:
  - Real-time position, rotation, and animation state synchronization for enemies and mini-bosses.
  - Multi-phase boss state synchronization and PlayMaker FSM action mirroring.
  - Proximity and FOV dynamic enemy authority claiming system.
  - Host fallback simulation for unclaimed or out-of-range enemies.
  - Co-op Downed Cocoon & Teammate Revive mechanics.
  - Quick Map hold-to-give-up suicide action for trapped cocooned players.
  - Team wipe check and coordinated respawns.
