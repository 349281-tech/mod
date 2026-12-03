# F-15PI Peregrine (Nuclear Option Mod)

A standalone, BepInEx 5 aircraft mod adding the two-seat **F-15PI Peregrine** multirole strike fighter to *Nuclear Option*, complete with custom 3D model updates, articulated twin-seat cockpit and canopy, reworked twin F110 exhaust nozzles, supersonic afterburner effects, wide-area panoramic MFD, Jester WSO voice integration, and the standalone **AN/ALQ-255 JEFF** electronic warfare pod.

- **Latest Release:** [`v0.2` (`F15PIPeregrine.zip`)](https://github.com/349281-tech/mod/releases/tag/v0.2)
- **Target Mod Loader:** BepInEx 5 (x64)
- **Target Game Version:** *Nuclear Option* `0.34.6`
- **External Mod Dependencies:** None (fully standalone)

---

## Features

- **Two-Seat Articulated Cockpit & Opening Clamshell Canopy:** Animated rear-hinged `Canopy_Main_Assembly` opening on the ground and in the aircraft selection menu, paired with sequential dual-pilot ejection (`CanopyEject` sequence).
- **AN/ALQ-255 JEFF (*Jamming Electronic Force Field* / `JEFF EW Pod`):**
  - Custom 3D pod (`F15PI_JEFF_EW_Pod`) mounted exclusively on **`Pylon_Pod_R`** (0-gap flush dorsal saddle alignment; `Pylon_Pod_L` remains empty).
  - Completely self-contained implementation (`src/F15PIJeffEW.cs`) with **zero external Gripen mod dependencies**.
  - Autonomous 3-tier prioritized radar jamming (`65 km` range, up to 5 concurrent emitters, `20%` capacitor reserve guard), passive RWR threat tracking, drifting `6–8` invisible DRFM phantom decoy contacts, active RF missile seeker pull-off beyond `800 m` burn-through, and automated close-range (`<= 2,500 m`) silent BOL chaff/flare bursts without overriding manual HUD countermeasures.
- **Propulsion & Supersonic Afterburners:** Reworked twin **GE F110-GE-129** 16-petal exhaust nozzles (`0°` max-open clamp) with custom `12.0 m` peach-to-lavender supersonic afterburner plumes and 8 Mach shock diamonds, plus engine contrail/vapor effects.
- **Custom UI, Avionics & WSO Voice System:**
  - Custom 512x512 top-down selection menu silhouette and 32-zone HUD damage status diagram (`F15PI_Menu_Icon`, `F15PI_Status_Bg`, `F15PI_Status_Parts`).
  - Live Wide Area Display (WAD) panoramic MFD with FLIR optical camera page, radar/RWR scope, and stores telemetry.
  - Integrated local-only Jester WSO audio callout controller with embedded WAV voice library.
- **Airframe, Weapon Stations & Hangar Handling:** 18 flush external pylons (chin pod + CFT upper/lower + underwing/rail) plus M61A1 Vulcan 20mm rotary cannon alignment, multi-zone destruction model, hangar spawn centering/parking-brake guard, and custom PBR liveries (Desert Ra'am, Mod Eagle Grey, Have Glass V).

---

## Installation (BepInEx 5)

### Via NOMM (Recommended)
Install **F-15PI Peregrine** directly from the **Nuclear Option Mod Manager (NOMM)** catalog.

### Manual Installation
1. Ensure **BepInEx 5 (x64)** is installed in your *Nuclear Option* game directory.
2. Download `F15PIPeregrine.zip` from the [v0.2 Release](https://github.com/349281-tech/mod/releases/tag/v0.2).
3. Extract the archive into `<Nuclear Option>\BepInEx\plugins\` so the final layout is:
   ```text
   <Nuclear Option>\BepInEx\plugins\F15PIPeregrine\
   ├── F15PIPeregrineMod.dll
   └── f15pi_peregrine.bundle
   ```
4. Launch *Nuclear Option*.

---

## Source Code Availability (NOMNOM Rules 1.1 & 2.2)

All unobfuscated C# source files and project configuration compiled into `F15PIPeregrineMod.dll` (`v0.2`) are included under [`src/`](src/):

- `src/F15PIPeregrineMod.csproj`
- `src/Plugin.cs`
- `src/F15PICockpitAndWeapons.cs`
- `src/F15PIControlSurfaces.cs`
- `src/F15PIDamageController.cs`
- `src/F15PIJeffEW.cs`
- `src/F15PIJesterVoiceController.cs`
- `src/F15PILiveryController.cs`
- `src/F15PIPanoramaMfd.cs`
- `src/F15PIPatches.cs`
- `src/F15PITwinEngineSync.cs`
- `src/F15PIWadDisplayRenderer.cs`
- `src/F15PIWsoVoiceLibrary.cs`

To build from source (requires local *Nuclear Option* managed DLLs and BepInEx 5 references):
```powershell
dotnet build src/F15PIPeregrineMod.csproj -c Release
```

---

## AI Assistance Declaration (NOMNOM Rule 1.2)

Substantial **agentic AI assistance** (**Google Antigravity** and **Gemini**) was used during the development of this mod—including 3D Blender mesh cleanup/pod modeling and UV texturing, Unity Editor AssetBundle pipeline scripts, C# BepInEx/Harmony plugin authoring, and build/packaging automation—directed and tested by the author.

---

## Third-Party Credits & Licenses (NOMNOM Rule 3.1)

- **Base 3D Aircraft Model (`CC-BY-NC-SA-4.0`):**
  > This work is based on ["F-15E Strike Eagle - Fighter Jet - Free"](https://sketchfab.com/3d-models/f-15e-strike-eagle-fighter-jet-free-fff7d75490474e9b964d90cc031c8d01) by **bohmerang** (https://sketchfab.com/bohmerang), licensed under **CC-BY-NC-SA-4.0** (http://creativecommons.org/licenses/by-nc-sa/4.0/).
  Derived/modified 3D aircraft model and texture works in this project remain subject to the **CC-BY-NC-SA-4.0** license (attribution required, non-commercial use only, share-alike).

- **JAS-39E Gripen Mod (`JAS39GripenMod`) — Arexis EW & WAD Architecture:**
  Credit to the **JAS-39E Gripen Mod** author for the original Arexis electronic warfare suite mechanics (3-tier prioritized jamming, DRFM phantom decoy targets, RF missile seeker pull-off, and close-range automated BOL dispensing) and Wide Area Display (WAD) panoramic MFD architecture adapted natively as standalone components inside the **AN/ALQ-255 JEFF** system (`src/F15PIJeffEW.cs`, `src/F15PIPanoramaMfd.cs`, `src/F15PIWadDisplayRenderer.cs`).

- **F-4E Phantom II Mod (`vladzgrid.f4ephantom`) — WSO Voice Library & Reference Patterns:**
  Credit to **Braianvladzgrid** ([F4E-Phantom-NuclearOption](https://github.com/Braianvladzgrid/F4E-Phantom-NuclearOption)) for the F-4E Phantom II WSO voice-library controller pattern and reference fly-by-wire/control-surface setup adapted in `src/F15PIJesterVoiceController.cs` and `src/F15PIWsoVoiceLibrary.cs`.

- **Disclaimer:** Non-commercial community modification for *Nuclear Option*. Not affiliated with Shockfront Studios or Boeing/McDonnell Douglas.
