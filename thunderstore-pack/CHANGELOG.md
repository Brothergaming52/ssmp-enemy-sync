# Changelog

## 1.0.0 (2026-11-30)

First release of Enemy Sync Revamped, a fork of [BasicEnemySync](https://thunderstore.io/c/hollow-knight-silksong/p/Brothergaming52/BasicEnemySync/) 1.0.1 by Brothergaming52. The way enemies are synced was rebuilt. It does not work together with BasicEnemySync: every player needs Enemy Sync Revamped.

### Fixed, compared to BasicEnemySync 1.0.1

- Bosses and enemies killed by one player vanished for the others without their death animation, reward or arena door, leaving players stuck. Every player's game now runs the enemy's real death.
- Arena and gauntlet enemies sometimes never appeared after their intro, so the arena never finished.
- Enemies disappeared although nobody had killed them, for example after resting at a bench and coming back.
- Enemies flew away, up out of the map or out of arenas, mostly when players entered a room together. Entering one by one is no longer needed.
- Enemies could stay invisible or impossible to hit on one player's screen.
- Boss minions (for example Moss Mother's) could be missing on one screen, hit a player while invisible, or ignore a teammate's hits.
- Bosses could freeze for everyone after the player running them paused, went down, left or disconnected.
- A boss's grab, roar or control lock aimed at one player could also catch other players.
- Hits, deaths and health updates were lost when several happened close together.
- After a revive, the health display could show more masks than the player really had.
- Players could stay visible as cocoons on other screens after a team wipe.

### Added

- Enemies make the same random choices on every screen (attacks, falling rocks, number of minions). Host setting `RandomSync`.
- Summoned and spawned enemies are shared, including for players who arrive mid-fight.
- When the player running an enemy can no longer fight it, a nearby teammate takes over without the fight resetting.
- Hitting a cocoon gives feedback: it squashes, flashes, shakes and makes a sound, and bursts open on revive.
- Hazards move a cocoon back to safe ground. Revived players get 2 seconds of protection.
- Host settings for enemy health scaling, cocoon health, revive health, boss target switching and random sync.
- Automated tests, including simulations of several players on a bad connection.
