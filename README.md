<div align="center">

# ✦ SSMP Enemy Syncing Addon ✦

### Comprehensive Enemy, Boss & Revive Syncing for Hollow Knight: Silksong Multiplayer (SSMP)

[![Version](https://img.shields.io/badge/version-1.0.0-blueviolet?style=for-the-badge)](https://github.com/Brothergaming52/EnemySyncing/releases)
[![Game](https://img.shields.io/badge/game-Hollow%20Knight:%20Silksong-red?style=for-the-badge)](https://www.teamcherry.com.au/)
[![SSMP](https://img.shields.io/badge/SSMP-Silksong%20Multiplayer-orange?style=for-the-badge&logo=github)](https://github.com/Extremelyd1/SSMP)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-Support%20Me-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white)](https://ko-fi.com/brothergaming52)

**Real-Time Enemy Sync · Boss Phase Sync · Downed Cocoon System · Teammate Revives**

---

</div>

## 🧩 What is SSMP Enemy Syncing Addon?

**SSMP Enemy Syncing Addon** is an expansion mod for **[Hollow Knight: Silksong Multiplayer (SSMP)](https://github.com/Extremelyd1/SSMP)**. It enables complete, real-time multiplayer synchronization for all standard enemies, mini-bosses, and complex multi-phase bosses throughout Pharloom. 

In addition to enemy synchronization, it introduces a **Co-op Downed & Cocoon Revive System**, allowing teammates to rescue each other in battle!

---

## ⚡ Core Features

### ⚔️ Complete Network Synchronization

| Feature | Description |
|---|---|
| **Transform & Animation** | Smooth interpolation for enemy position, rotation, scale, and active animation states |
| **Damage & Health** | Synchronized health bars, damage tracking, and remote death state triggers |
| **Projectile Sync** | Synchronized enemy projectiles, spell attacks, and spawned sub-objects |
| **FSM & Boss Phases** | Syncs PlayMaker Finite State Machines (FSMs) & child state changes across multi-phase boss fights |

### 👑 Dynamic Authority & Claiming System

- **Proximity & FOV Claiming:** The nearest player looking at an enemy automatically claims authority to control its AI and movement.
- **Host Fallback:** Unclaimed or distant enemies cleanly fall back to host-side simulation to eliminate desync.
- **Auto-Spawner for Missing Enemies:** Automatically instantiates missing scene prefabs for late-joining players.

### 🕸️ Downed & Cocoon Revive System

- **Multiplayer Downed State:** Upon taking fatal damage, players enter a protective **Cocoon state** instead of instantly dying.
- **Teammate Revives:** Nearby teammates can strike a fallen player's cocoon with their weapon to break them free and revive them back into action.
- **Hazard Auto-Settling:** Cocoons falling into spikes or environmental hazards automatically settle onto the nearest safe ground.
- **Hold-to-Suicide Action:** Stuck or isolated players can hold their **Quick Map key** (default: `TAB` / Controller equivalent) to surrender and respawn.
- **Team-Wipe Logic:** If all players in the active scene are cocooned simultaneously, the mod triggers a synchronized native team defeat.

---

## 🎮 How It Works

```
1. Take Fatal Damage  →  Player enters Cocoon State (Invulnerable to hazards)
2. Teammate Hits      →  Striking the cocoon reduces HP & breaks player free!
3. Team Wipe Check    →  If everyone is downed → Sync'd team defeat & respawn
```

---

## 📥 Installation Guide

### Prerequisites
1. **Hollow Knight: Silksong**
2. **[BepInExPack for Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/BepInEx/BepInExPack_Silksong/)**
3. **[SSMP (Silksong Multiplayer)](https://github.com/Extremelyd1/SSMP)** framework

### Step-by-Step Setup

1. **Install BepInEx:**
   Extract the `BepInExPack` into your main game directory (`path\to\Hollow Knight Silksong\`).

2. **Install SSMP:**
   - Download the latest `SSMP.zip` from the official [**SSMP Releases**](https://github.com/Extremelyd1/SSMP/releases).
   - Create a folder named `SSMP` inside your BepInEx plugins folder:
     `path\to\Hollow Knight Silksong\BepInEx\plugins\SSMP\`
   - Extract all `.dll` files from `SSMP.zip` directly into that `SSMP` folder.

3. **Install Enemy Syncing Addon:**
   - Download the latest `EnemySyncing.dll` from [**Releases**](https://github.com/Brothergaming52/EnemySyncing/releases).
   - Place `EnemySyncing.dll` into your SSMP folder (`path\to\Hollow Knight Silksong\BepInEx\plugins\SSMP\`).

4. **Run the Game:**
   - Launch Silksong. SSMP will automatically detect and load the `EnemySyncing.dll` addon on startup.
   - **Note:** Both Host and joining clients must have `EnemySyncing.dll` installed.

---

## ⚙️ Keybinds & Controls

| Action | Control |
|---|---|
| **Revive Teammate** | Melee Attack (`Nail / Needle`) on a remote player's Cocoon |
| **Cocoon Suicide / Give Up** | Hold **Quick Map Key** (Default: `TAB` or Controller Button) while cocooned |

---

## 🛠️ Building from Source

### Requirements
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download) or later
- Visual Studio 2022 / JetBrains Rider / VS Code

### Steps

```bash
# 1. Clone the repository
git clone https://github.com/Brothergaming52/EnemySyncing.git
cd EnemySyncing

# 2. Build the solution
dotnet build EnemySyncing.sln -c Release
```

The compiled binary will be placed in `bin/Release/netstandard2.1/EnemySyncing.dll`.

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
