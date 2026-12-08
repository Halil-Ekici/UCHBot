# UCHBot

Bots that play **Ultimate Chicken Horse** with you in local Party mode: they join the lobby, pick a piece from the party box, place it, and run the level.

## Why

Ultimate Chicken Horse is a party game, and it is at its best with a full lobby. This mod exists for people who have no friends to play it with, or only a few: so that they can still fill the lobby and enjoy the game more.

*Türkçe özet aşağıda.*

> Unofficial fan mod. Not affiliated with or endorsed by Clever Endeavour Games. You need to own the game. This repository contains no game files.

## What the bots do

- Join the treehouse lobby as extra local players (up to 3 bots), pick a character and follow you to a level.
- Pick an item depending on the situation (platform if nobody could finish, trap if the level is too easy, coin when behind).
- Place it using a path planner: "can a character still reach the flag with this piece here?"
- Run the level with a search over a simulation of the character's movement, replanning as things move.
- Use teleporters and jetpacks, aim bombs at the piece that blocks the way.
- Behave a bit like people: reaction delay, short pauses, different routes per bot.

They are not perfect. In bot-only test matches about half of the runs reach the flag, depending heavily on which traps are on the level.

## Install

1. Install [BepInEx 5 (x64)](https://github.com/BepInEx/BepInEx/releases) into the game folder and start the game once.
2. Download `UCHBot.dll` from the [latest release](https://github.com/Halil-Ekici/UCHBot/releases/latest) (or build it yourself, see below) and copy it into `<game folder>\BepInEx\plugins\`.
3. Start a **local** game and go to the treehouse lobby.

Keys: **F6** add a bot (max 3), **F7** toggle lobby wandering (off: bots follow you), **F8** toggle the planner.

Local play is the tested way to use it. Online lobbies with friends are experimental, see below.

## Online with friends (experimental)

From 0.29 the lobby host can also add bots in an **online** lobby, so a small group of friends can fill the remaining seats. Rules:

- Only the **host** can add bots (F6), and only the host needs the plugin.
- The lobby must be **Friends only** or **Invite only**. In a **public** lobby the plugin refuses to add bots: strangers who join a public lobby have not agreed to play with bots.

**This has not been tested.** It was written by reading the game's code; nobody has played an online match with it yet. Bots may not show up correctly for the other players, or picking and placing may fail over the network. If you try it, please open an issue and say what happened. For a version that is tested (local play only), use 0.28.

## Build

Requires the .NET SDK. The project references the game's own assemblies from your installation.

```
dotnet build src\UCHBot.csproj -c Release
```

If the game is not in the default Steam folder, create `src\Local.props`:

```xml
<Project>
  <PropertyGroup>
    <GameDir>D:\Path\To\Ultimate Chicken Horse</GameDir>
  </PropertyGroup>
</Project>
```

The build copies the DLL into `BepInEx\plugins` (add `-p:NoDeploy=true` to skip that).

## Source layout

| File | What it is |
|---|---|
| `src/Plugin.cs` | BepInEx entry point, hotkeys, self-test mode |
| `src/BotController.cs` | Fake controller per bot: lobby, item choice, placement, running |
| `src/CharSim.cs` | Stand-alone simulation of the character's movement |
| `src/Planner.cs` | A* search over input sequences on top of the simulation |
| `src/World.cs` | Level geometry as boxes: solids, hazards, movers, teleporters, jetpacks; feature switches (`Feat`) |
| `src/SimBridge.cs` | Reads the live character state into the simulation |
| `run-test.ps1`, `selfplay.ps1`, `tur-ozet.ps1`, `stats.ps1` | Windowless bot-vs-bot test matches and log summaries |

Code comments and log messages are in Turkish.

## Testing

`selfplay.ps1` starts the game windowless (`-batchmode`), lets a driver and three bots play one match per level and summarises the log. A flag file `BepInEx\config\UCHBot.autotest` switches the plugin into self-test mode; the scripts delete it afterwards. If the game is elsewhere, put `$g = '<game folder>'` into `local.ps1`.

## Türkçe

Ultimate Chicken Horse'ta yerel Parti modunda seninle oynayan botlar.

**Amaç:** oyun arkadaşı olmayan ya da az olan insanların bu oyundan daha çok keyif alması.

Kurulum: oyuna BepInEx 5 (x64) kur, [son sürümden](https://github.com/Halil-Ekici/UCHBot/releases/latest) `UCHBot.dll` dosyasını indir ve `BepInEx\plugins` klasörüne koy. Yerel oyunda ağaç ev lobisinde **F6** bot ekler (en çok 3), **F7** lobide gezinmeyi açıp kapatır.

**Çevrim içi (deneysel, denenmedi):** 0.29'dan itibaren oda sahibi, *Arkadaşlar* ya da *Davetle* odasında da F6 ile bot ekleyebilir; herkese açık odada eklenmez. Bu kısım henüz hiç denenmedi; denersen sonucu bir issue ile yazarsan sevinirim.

Resmî bir ürün değildir; Clever Endeavour Games ile bağlantısı yoktur. Oyunun kendi dosyaları bu depoda yoktur.

## License

MIT, see `LICENSE`. This covers the code in this repository only; Ultimate Chicken Horse and its assets belong to Clever Endeavour Games.
