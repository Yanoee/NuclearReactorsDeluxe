<p align="center"><img src="media/title.svg" alt="NuclearReactors Deluxe" width="820"></p>

<p align="center">
<img src="media/icon.png" width="180"><br>
<img src="https://img.shields.io/badge/version-1.0.0__b-ffc428?style=flat-square&labelColor=0b0c0d">
<img src="https://img.shields.io/badge/Barotrauma-1.15-ffc428?style=flat-square&labelColor=0b0c0d">
<img src="https://img.shields.io/badge/C%23-plugin-ffc428?style=flat-square&labelColor=0b0c0d">
</p>

<p align="center"><img src="media/tour.gif" width="900"></p>

Replaces the vanilla reactor with a pressurised-water plant.

> [!WARNING]
> **Beta 1.0.0_b.** Not 100 % finished. Expect bugs and balance issues. Report anything in [Issues](../../issues). Fixed as fast as possible. Back up your saves.

## Features
| | |
|---|---|
| **Plant** | Core, 2 primary pumps, pressurizer, steam generator, turbine, condenser |
| **Physics** | Delayed neutrons, temperature feedback, xenon pit, decay heat |
| **Controls** | Console, 3-door switchboard, SKALA computer, core map, annunciator |
| **Bridge** | Panel on the nav terminal. SCRAM, general alarm, suppression. |
| **Fuel** | LEU, HALEU, HEU, MOX, TH-MOX, FU-MOX. Licence levels. |
| **Radiation** | Shine through bulkheads, dust that spreads, dose, badges |
| **Gear** | NUC-3 / NUC-7 suits, masks, KI, radiometer, PDA, decon kit |
| **Upgrades** | 11 reactor upgrades (auto regulator, accumulator, hafnium rods, vent dust filter, etc.) |
| **Fire** | Fixed suppression, 4 agents, metal fires, steam explosions |
| **1MC** | Ship-wide PA, spoken calls, alarms |
| **Repairs** | Fault codes, tests, work orders, hand-fitted parts |
| **Books** | 5 in-game manuals |

## Install
1. Subscribe on the Steam Workshop, or copy the release into `Barotrauma/LocalMods/`.
2. Enable it in Mods.
3. Approve the C# plugin when asked.

## Requirements
- Barotrauma 1.15+
- C# plugin support (no Lua)
- No other mods needed

## Compatibility
- **Other mods: not supported yet.** Run it alone.
- Every sub with the vanilla reactor, vanilla or custom.
- Outposts, pirates, beacons stay vanilla until touched.
- Single player first. Multiplayer supported, less tested.

## Build
- .NET 8 SDK.
- Copy `UserBuildData.props.example` to `UserBuildData.props`. Set `ModDeployDir` to your `Barotrauma/LocalMods` path.
- Debug: `dotnet build WindowsSolution.sln`
- Release, all six targets: `build-release.ps1`
- `ReactorSim/`: plant model tests.

## Docs
[Interactive wiki](https://yanoee.github.io/NuclearReactorsDeluxe/) · [Wiki](../../wiki): plant, start-up, xenon, trips, controls, fuel, refuelling, radiation, fire, repairs.

## Screenshots
| | |
|---|---|
| ![](media/00-plant.png) | ![](media/01-console.png) |
| ![](media/02-switchboard.png) | ![](media/03-skala.png) |
| ![](media/04-coremap.png) | ![](media/05-alarms.png) |
| ![](media/06-bridge.png) | ![](media/07-pda.png) |
| ![](media/10-fuel.png) | ![](media/11-radiation.png) |
| ![](media/12-medical.png) | ![](media/13-fire-repair.png) |

---
Made with help from AI agents.
