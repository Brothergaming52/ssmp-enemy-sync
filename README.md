# Enemy Sync Revamped

An addon for [SSMP](https://github.com/Extremelyd1/SSMP) (Silksong Multiplayer) that makes players in the same room fight the same enemies. Enemies move, attack, take damage and die the same way on everyone's screen. It also adds a downed state: if you take a lethal hit while a teammate is still standing, you become a cocoon that they can hit to bring you back.

## Based on BasicEnemySync

Enemy Sync Revamped is a fork of [BasicEnemySync](https://thunderstore.io/c/hollow-knight-silksong/p/Brothergaming52/BasicEnemySync/) by **[Brothergaming52](https://github.com/Brothergaming52)** ([source code](https://github.com/Brothergaming52/EnemySyncing)). Brothergaming52 built the first addon that brought shared enemies and the downed cocoon to Silksong co-op, and this project would not exist without that work. Thanks also to **FieryCGamingz**, who tested the original.

This fork rebuilds how enemies are synced, to fix problems players ran into (bosses vanishing for one player, arenas never finishing, enemies flying out of rooms, missing minions). It is published as a separate package so the original stays available as it is.

If you enjoy this addon, please consider supporting the original creator: [ko-fi.com/brothergaming52](https://ko-fi.com/brothergaming52) (and the original's tester: [ko-fi.com/fierycgamingz](https://ko-fi.com/fierycgamingz)).

## Features

- **Shared enemies and bosses.** Position, health, attacks and deaths are the same for everyone in the room.
- **Kills count for everyone.** When anyone kills an enemy, it dies on every screen, with its death animation, drops, journal entry, boss reward and arena door.
- **Everyone's hits count.** Hit an enemy and the damage applies for everyone. By default enemies get extra health for each extra player (the host can change or turn this off).
- **Shared summons.** Minions and other enemies created during a fight are the same enemy for everyone, including for a player who walks in mid-fight.
- **Same random choices.** Enemies pick the same attacks, drop rocks in the same places and summon the same number of minions on every screen.
- **Bosses switch targets.** Large enemies switch which player they chase every 12 to 18 seconds. The chased player's name turns red.
- **Grabs and roars only hit their target.** A boss grabbing or roaring at one player does not also grab or stun another player across the room.
- **Smooth handovers.** Each enemy is run by one player's game. If that player pauses, goes down, leaves the room or disconnects, a teammate's game takes over without the fight resetting.
- **Downed and revive.** Instead of dying while a teammate is standing, you become a cocoon. Teammates hit it to revive you.
- **Handles bad connections.** Late, lost or repeated network messages do not break the fight.
- **No effect when you play alone.** When you are not connected to an SSMP server, the game behaves exactly as without the addon.

## Requirements

- Hollow Knight: Silksong
- [BepInExPack for Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/BepInEx/BepInExPack_Silksong/)
- [SSMP](https://thunderstore.io/c/hollow-knight-silksong/p/SSMP/SSMP/) 0.3.1
- **Every player, including the host, needs Enemy Sync Revamped, and the same version of it.**
- Do not install it together with the original BasicEnemySync. If both are installed, Enemy Sync Revamped does not load.

## Installation

### With a mod manager (recommended)

1. Install [r2modman](https://thunderstore.io/package/ebkr/r2modman/) or the [Thunderstore Mod Manager](https://www.overwolf.com/app/thunderstore-thunderstore_mod_manager).
2. Choose **Hollow Knight: Silksong** and select or create a profile.
3. Search for **Enemy Sync Revamped** in the online mods and install it. SSMP and BepInEx are installed with it.
4. If BasicEnemySync is in the profile, uninstall it.
5. Start the game with **Start modded**.

### Manual installation

1. Download [BepInExPack for Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/BepInEx/BepInExPack_Silksong/) and extract it into the game folder, so that the `BepInEx` folder and `winhttp.dll` are next to `Hollow Knight Silksong.exe`. Start the game once and close it.
2. Install [SSMP](https://thunderstore.io/c/hollow-knight-silksong/p/SSMP/SSMP/) 0.3.1 by putting its files in `BepInEx\plugins\SSMP\`.
3. Create the folder `BepInEx\plugins\EnemySyncRevamped\` and put `EnemySyncRevamped.dll` in it.

The game folder is usually `C:\Program Files (x86)\Steam\steamapps\common\Hollow Knight Silksong`.

## Playing

1. One player hosts an SSMP server and the others join it, as usual with SSMP.
2. Go to the same room. Enemies there are shared automatically.

### Downed and revive

1. If you take a lethal hit while a teammate is standing in the same room, you become a cocoon instead of dying. You lose no health from that hit.
2. Teammates hit your cocoon with any attack to break it open.
3. You come back with 1 mask (the host can change this) and 2 seconds of protection.
4. If everyone in the room is down, or you hold the **Quick Map** key (`TAB` by default) to give up, you die normally and respawn at your bench.

Hazards such as spikes, acid and pits cannot finish off a cocoon: it is moved back to safe ground.

## Settings

The settings file is `BepInEx\config\leanzo.enemysyncrevamped.cfg`. It is created the first time you start the game with the addon. Settings marked *host* are taken from the host's file and used for everyone.

| Setting | Default | What it does |
|---|---|---|
| `ExtraEnemyHealthPerPlayer` *(host)* | `1` | Extra enemy health for each additional player in the room. `1` means two players face twice the health. `0` turns it off. |
| `CocoonEnabled` *(host)* | `true` | Turns the downed cocoon on or off. |
| `CocoonHealth` *(host)* | `25` | How much damage a cocoon must take from teammates to revive the player. |
| `ReviveHealth` *(host)* | `1` | Masks a player has after being revived. |
| `BossTargetRotation` *(host)* | `true` | Large enemies switch between players. |
| `RandomSync` *(host)* | `true` | Enemies make the same random choices on every screen. Only turn this off if an enemy behaves strangely with it. |
| `GiveUpHoldSeconds` | `1.5` | How long to hold the give-up key while downed. |
| `VerboseLogging` | `false` | Writes detailed sync information to the log. Useful when reporting a problem. |

### Controls

| Action | How |
|---|---|
| Revive a teammate | Hit their cocoon with any attack |
| Give up while downed | Hold the Quick Map key (`TAB` by default, or its controller button) |

## Known limitations

- **Different save progress.** If one player has already beaten a boss and the other has not, only the player whose save still has the boss can see and fight it.
- **Drops and rewards are per player.** Everyone gets their own drops and rewards from a shared kill.
- **Enemies nobody is near yet** run separately on each player's game until someone gets close. They line up as soon as one player's game takes them over.
- **Some simple enemies** (some walkers and crawlers) make their own movement decisions on each screen. Their position is still corrected to match.
- **Projectiles and falling rocks** are created by each player's own game. They usually land in the same places, but each player can only be hit by what is on their own screen.
- **A minion your game did not create itself** appears about 1.5 seconds late on your screen.
- **Bosses made of several separate parts** can occasionally lose a hit when different players' games run different parts.
- **Joining a fight already in progress** skips the boss music and title.
- **Testing.** The sync logic is covered by automated tests that simulate several players and bad connections, but it has had little testing in the real game so far. Please report problems.

## Reporting a problem

1. In the settings file, set `VerboseLogging = true`.
2. Play until the problem happens again.
3. Open an issue on [GitHub](https://github.com/LeanZo/enemy-sync-revamped/issues). Describe what happened, in which room or boss fight, and attach `BepInEx\LogOutput.log` from each player if you can.

## Building from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/LeanZo/enemy-sync-revamped.git
cd enemy-sync-revamped

# Build the addon
dotnet build EnemySyncRevamped.csproj -c Release

# Run the tests (unit tests and multiplayer simulations)
dotnet test tests/EnemySyncRevamped.Tests/EnemySyncRevamped.Tests.csproj
```

The built addon is `bin/Release/netstandard2.1/EnemySyncRevamped.dll`.

| Folder | Contents |
|---|---|
| `Core/` | The sync logic, with no game code: network messages, the server that decides who runs each enemy, the client-side enemy sync, summon matching, random-number sync and the cocoon rules. |
| `Client/` | The in-game side: connects the logic to the game (enemy registration, movement, cocoon visuals and sounds). |
| `Patches/` | Harmony patches on the game (hits and deaths, enemy state machines, player damage and control). |
| `tests/` | Unit tests, and simulations where several players, the real server code and a bad network play boss fights, arenas, summons, handovers and revives against a simplified game. |

## Credits

- **[Brothergaming52](https://github.com/Brothergaming52)**: creator of the original [BasicEnemySync](https://thunderstore.io/c/hollow-knight-silksong/p/Brothergaming52/BasicEnemySync/). [Ko-fi](https://ko-fi.com/brothergaming52)
- **FieryCGamingz**: tester of the original addon. [Ko-fi](https://ko-fi.com/fierycgamingz)
- **[Extremelyd1](https://github.com/Extremelyd1) and the SSMP contributors**: [SSMP](https://github.com/Extremelyd1/SSMP), which this addon builds on.
- **Team Cherry**: Hollow Knight: Silksong.

## License

[MIT](LICENSE). The original copyright notice of BasicEnemySync is kept.
