<div align="center">

# ✦ SSMP Enemy Syncing Addon ✦

### Enemy, Boss & Revive Syncing for Hollow Knight: Silksong Multiplayer (SSMP)

[![Version](https://img.shields.io/badge/version-2.0.0-blueviolet?style=for-the-badge)](https://github.com/Brothergaming52/EnemySyncing/releases)
[![Game](https://img.shields.io/badge/game-Hollow%20Knight:%20Silksong-red?style=for-the-badge)](https://www.teamcherry.com.au/)
[![SSMP](https://img.shields.io/badge/SSMP-0.3.1-orange?style=for-the-badge&logo=github)](https://github.com/Extremelyd1/SSMP)

**Shared Enemies · Shared Boss Fights · Downed Cocoon & Teammate Revives**

---

</div>

## 🧩 What is it?

An addon for **[SSMP (Silksong Multiplayer)](https://github.com/Extremelyd1/SSMP)** that makes players in the same room share the same enemies and bosses: where they are, their health, their attacks and their deaths. It also adds a **downed cocoon**: instead of dying while a teammate is still standing, you become a cocoon that teammates can strike to revive you.

> [!WARNING]
> This mod is still in development. Back up your saves and report problems on the [GitHub Issues](https://github.com/Brothergaming52/EnemySyncing/issues) page.

---

## ✨ What's New in v2.0.0

Version 2.0.0 rebuilds the sync from the ground up. It fixes:

- **Boss kills not reaching the other player.** When a boss died for one player, it could vanish for the other without its death animation, its reward, or opening the arena, leaving them stuck. Every player now runs the game's own death for every enemy, so death animations, drops, journal entries, boss rewards, save flags and arena doors happen for everyone.
- **Enemies flying away.** Bosses and arena enemies could shoot up out of the map or out of the arena (during a rolling attack, a stun, or right after appearing), mostly when players entered a room together. Enemy physics is now only turned off while a copy is really following its owner, so this no longer happens. There is no need to enter rooms one by one.
- **Enemies not spawning in arenas.** Some enemies played their intro and never appeared, locking players in boss and gauntlet rooms. Arena waves now progress for every player, including enemies that a teammate killed before they appeared on your screen. An enemy can no longer stay invisible or impossible to hit on one screen because a message about its intro arrived late.
- **Enemies disappearing when nobody killed them** (for example after leaving a room to rest at a bench and coming back). The addon no longer hides or disables enemies on its own, and keeps no memory of enemies once everyone has left a room.
- **Missing or invisible minions (e.g. Moss Mother).** Each player's game rolls its own random numbers, so a boss could drop a different number of minions on each screen. Minions then went missing for one player, hit them while invisible, or ignored a teammate's attacks and never hurt them. Now the player running the boss decides which minions exist. Other screens remove extra ones and create missing ones, so every minion is the same enemy on every screen.
- **Bosses freezing after a handover.** When the player running a boss paused, went down, left or lost connection, the boss could freeze for everyone in the middle of a move. A copy now remembers the moves it held back while following the owner and carries on with them when it takes over.
- **Moves meant for another player grabbing you.** A copy of an enemy replays its owner's moves, and a grab, roar stun, control lock, push or silk drain aimed at the owner's player could take your hero instead, even from across the room. These now only affect you when the enemy is actually after you.
- **Teammates' hits ignoring shields and invincible phases.** A hit is now checked against the enemy's real state by the player running it.
- **Lost updates.** The previous version sent most messages in a way that kept only one of each kind per network tick, so deaths, hits and health updates were dropped whenever two happened close together. Every message is now delivered, and late or repeated messages are ignored safely.
- **Cocoon health mismatch.** After a revive the health display could show more masks than you really had. Health is now set through the game itself, so the display is always correct.
- **Players stuck as cocoons** on other players' screens after a team wipe. Cocoons are now cleared whenever a player stands up, leaves the room or disconnects.
- **No feedback when striking a cocoon.** Strikes now squash, flash and shake the cocoon, throw silk fragments and play a hit sound; the cocoon wobbles more as it nears breaking and bursts open on revive.

It also adds:

- **Shared summons.** Enemies created during play (a boss summoning minions, arena spawners) are now the same enemy for everyone: shared health, shared death. A player who arrives in the middle of a fight gets the minions that are already there.
- **Same random choices on every screen.** Enemies' random decisions (which attack, where rocks fall, how many minions drop) now come out the same for every player: the player running the enemy sends the random seed with each move.

---

## ⚡ How It Works

- **One player runs each enemy.** The server (the host's game) decides who "owns" each enemy: normally the first player to get close to it or hit it. The owner's game runs the enemy's AI and sends its position, health, actions and death to everyone else in the room. The host's game keeps the final say on ownership, so two players can never control the same enemy.
- **Everyone else sees a faithful copy.** Other players' copies follow the owner's position and act out the same moves, so attacks, projectiles and sounds happen on every screen and can hit every player.
- **Hits count for everyone.** Your hits feel instant on your screen and are sent to the owner, who applies them for real. Enemy health is shared.
- **Ownership moves when needed.** If the owner walks far away, goes down, pauses, leaves the room or disconnects, another player near the enemy takes over without the fight resetting. The new owner continues exactly where the boss was. A sleeping boss goes to whoever actually wakes it.
- **Bosses switch targets.** Large enemies switch which player they chase every 12–18 seconds. The player being chased has their name shown in red.
- **Co-op difficulty.** By default, each extra player in the room adds 100% enemy health (each hit does a share of its damage). This can be changed by the host.
- **Disconnected = single player.** When not connected to a server, the game behaves exactly as without the mod.

### 🕸️ Downed & Revive

1. **A lethal hit while a teammate is standing in the room** makes you a cocoon instead of killing you. You lose no health from that hit.
2. **Teammates strike your cocoon** (any attack) to break it. Each strike shows feedback for everyone.
3. **You are revived** with the configured number of masks and 2 seconds of protection.
4. **If everyone in the room is down**, or you hold the **Quick Map key** (`TAB` by default), you die normally and respawn at your bench.

Hazards (spikes, acid, pits) cannot finish off a cocoon: it is moved back to the last safe ground.

---

## 📥 Installation Guide

### Via Thunderstore / r2modman (Recommended)
1. Install **SSMP Enemy Syncing Addon** through the **Thunderstore Mod Manager** or **r2modman**.
2. Launch the game via the mod manager.

### Manual Installation
1. **Prerequisites:**
   - **Hollow Knight: Silksong**
   - **[BepInExPack for Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/BepInEx/BepInExPack_Silksong/)**
   - **[SSMP (Silksong Multiplayer)](https://github.com/Extremelyd1/SSMP)** 0.3.1
2. **Install the addon:** put `EnemySyncing.dll` in its own folder: `Hollow Knight Silksong\BepInEx\plugins\EnemySyncing\`.
3. **Every player, including the host, needs the same version installed.**

---

## ⚙️ Settings

Settings are in `BepInEx\config\bg52.enemysync.ssmp.cfg` (created on first launch). Settings marked *host* are taken from the host's file and applied to everyone.

| Setting | Default | Description |
|---|---|---|
| `ExtraEnemyHealthPerPlayer` *(host)* | `1` | Extra enemy health per additional player in the room. `1` = two players face twice the health, `0` = no scaling. |
| `CocoonEnabled` *(host)* | `true` | Turn the downed cocoon on or off. |
| `CocoonHealth` *(host)* | `25` | Damage a cocoon must take from teammates to revive the player. |
| `ReviveHealth` *(host)* | `1` | Masks a player has after being revived. |
| `BossTargetRotation` *(host)* | `true` | Large enemies switch between players. |
| `RandomSync` *(host)* | `true` | Enemies make the same random choices on every player's game. Turn off only if an enemy misbehaves with it. |
| `GiveUpHoldSeconds` | `1.5` | How long to hold the give-up key while downed. |
| `VerboseLogging` | `false` | Write detailed sync information to the BepInEx log (useful for bug reports). |

### Controls

| Action | Control |
|---|---|
| **Revive a teammate** | Strike their cocoon with any attack |
| **Give up while downed** | Hold the **Quick Map key** (default `TAB`, or its controller button) |

---

## ⚠️ Known Limitations

- **Random choices are shared for the moves of enemies that someone runs.** Enemies nobody runs yet (no player close to them), and enemy behaviour written as game code rather than as moves (some simple walkers and crawlers), still roll their own random numbers on each screen; their positions are corrected by the sync.
- **Summons a player's game did not make itself** appear on their screen about 1.5 seconds after the owner's, because the addon first waits for their own game to make it. With random choices shared this is rare.
- **Hazards that are not enemies** (falling rocks, projectiles) are made by each player's own game. With random choices shared they land in the same places; each player is only hurt by the ones they can see.
- **Bosses made of several separate parts** that pass damage to each other may, rarely, lose a hit when different players run the parts.
- **Different save progress:** if one player already beat a boss and the other has not, only the player whose save still has the boss can see and fight it.
- Each player gets their own drops and rewards from shared kills.

---

## 🛠️ Building from Source

### Requirements
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download) or later

### Steps

```bash
git clone https://github.com/Brothergaming52/EnemySyncing.git
cd EnemySyncing

# Build the addon
dotnet build EnemySyncing.csproj -c Release

# Run the tests (unit tests and multiplayer simulations)
dotnet test tests/EnemySyncing.Tests/EnemySyncing.Tests.csproj
```

The compiled addon is `bin/Release/netstandard2.1/EnemySyncing.dll`.

### Code layout

| Folder | Contents |
|---|---|
| `Core/` | All sync logic, free of game code: network packets, the server-side owner/death authority, the client enemy sync, spawned-enemy pairing and the cocoon rules. Covered by the tests. |
| `Client/` | The in-game side: connects that logic to the real game (enemy registration, smooth movement, cocoon visuals and sounds). |
| `Patches/` | Harmony patches on the game (enemy hits and deaths, FSM state changes, hero damage). |
| `tests/` | Unit tests, plus `Simulation/`: several simulated players, the real server and a bad network (delay, loss, duplicates, reordering) playing through boss fights, arenas, summons (including a Moss Mother-like boss whose minions differ on each screen), room changes and revives against a fake game with simple physics (gravity, floor, walls), including players entering rooms together or arriving mid-fight. |

---

## 🙌 Credits & Acknowledgements

- **Brothergaming52** – Creator & Lead Developer
- **FieryCGamingz** – Addon Tester & Quality Assurance

---

## ☕ Support the Project

<div align="center">

If this addon improved your Silksong co-op experience, consider supporting the development & testing team!

[![Brothergaming52 Ko-fi](https://img.shields.io/badge/Brothergaming52-Ko--fi-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white)](https://ko-fi.com/brothergaming52)
[![FieryCGamingz Ko-fi](https://img.shields.io/badge/FieryCGamingz%20(Tester)-Ko--fi-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white)](https://ko-fi.com/fierycgamingz)

**[ko-fi.com/brothergaming52](https://ko-fi.com/brothergaming52)** · **[ko-fi.com/fierycgamingz](https://ko-fi.com/fierycgamingz)**

</div>

---

## 📜 License

This project is licensed under the [MIT License](LICENSE).

---

<div align="center">

**Made with ❤️ by Brothergaming52**

[SSMP Project](https://github.com/Extremelyd1/SSMP) · [Ko-fi](https://ko-fi.com/brothergaming52) · [GitHub Repo](https://github.com/Brothergaming52/EnemySyncing)

</div>
