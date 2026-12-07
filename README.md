# Improved Character Creation

Full-featured character creation and customization overhaul for **Tainted Grail: The Fall of Avalon** (supports both **Mono / BepInEx 5** and **IL2CPP / BepInEx 6**), inspired by Skyrim's RaceMenu.

> **Note:** The plugin DLL and folders currently keep their technical name (`RacemenuAvalon.dll` and `BepInEx/plugins/RacemenuAvalon/`).

## Features

1. **Open Anywhere**
   - Press **F8** (configurable in `BepInEx/config/com.racemenu.avalon.cfg`) at any time in-game **or** inside the vanilla Character Creator.
   - Built-in **Studio Camera** (Right-drag Orbit, Middle-drag Pan, Scroll Zoom, quick camera presets, FOV slider, and optional Studio Fill Light).

2. **Morphs & Extended Sliders**
   - Automatically discovers every Kandra blendshape across head, body, hair, and beard meshes, plus custom face and body morph sliders.
   - Organized into categories (`Head`, `Eyes`, `Brow`, `Nose`, `Mouth`, `Jaw`, `Cheeks`, `Body`, `Other`) with search filter, extended range multiplier (`SliderMultiplier`, negative & >1.0 values), category reset, general undo/redo, and facial randomizer.

3. **3D Live Sculpting Engine**
   - Real-time GPU vertex sculpting directly on Kandra meshes: **Inflate, Deflate, Smooth, Move, Pinch, Flatten, Mask+, Mask-**.
   - **X-Axis Symmetry**, **Neck Seam Lock** (pins neck-ring boundary vertices to prevent neck gaps), live smooth normal recalculation, wireframe & mask overlays, `[` / `]` brush sizing, and 50-step **Undo/Redo** (`Ctrl+Z` / `Ctrl+Shift+Z`).
   - **Wavefront `.OBJ` Head Export & Import**: export your head mesh to `Sculpts/`, refine it in Blender/ZBrush, and re-import it straight back onto your character.

4. **Unlimited Full-Spectrum Colors (HSV + RGB + Hex)**
   - **Skin** (`_DiffuseColor`)
   - **Eyes** (`_Iris_Tint` + Emissive Glow)
   - **Eyebrows**
   - **Hair & Beard** (7 independent shader channels: Diffuse, Strength, Root, Tip/End, Highlight A, Highlight B, Specular Tint, Scalp + Sync Beard to Hair)
   - **Face & Body Tattoos** (all 4 shader channels `_TattooColorA/B/C/D` + 4 Emissive channels `_TattooEmissiveA/B/C/D`).

5. **Multi-Layer Overlays (Makeup, Warpaint, Scars, Tattoos)**
   - Stackable layers for Face and Body.
   - Per-layer texture, RGBA color, opacity, emissive glow, blend mode (`Alpha`, `Multiply`, `Additive`, `Screen`), and UV Offset / Scale / Rotation.

6. **Skeleton & Body Proportions**
   - Overall Height/Scale + 12 proportion groups (Head, Neck, Shoulders, Chest, Waist, Pelvis, Arms, Forearms, Hands, Thighs, Calves, Feet) + **Advanced Bone Tree** (any `KandraRig` bone Pos/Rot/Scale).

7. **Custom Assets & Mod Packs (Add More Hairs, Beards, Eyes, Eyebrows, Tattoos, Skins, Overlays)**
   - Drop files into `BepInEx/plugins/RacemenuAvalon/Assets/` or distribute standalone packs in `BepInEx/plugins/RacemenuAvalon/Packs/<YourPackName>/`:
     - `Hairs/` & `Beards/`: `.obj` (optional matching textures) or `.bundle` (Unity AssetBundle prefab)
     - `Eyes/`, `Eyebrows/`, `FaceSkins/`, `BodySkins/`: `.png` / `.jpg` / `.tga`
     - `FaceTattoos/`, `BodyTattoos/`: `.png` / `.jpg` / `.tga` (+ optional `<name>_normal.png`)
     - `Overlays/Face/`, `Overlays/Body/`: `.png` / `.jpg` / `.tga` overlays
   - Includes **Cross-Gender Unlock** to use opposite-gender vanilla hairs, beards, eyebrows, and face skins.
   - See [MODDER_GUIDE.md](MODDER_GUIDE.md) and `Tools/RaceMenuPackCreator.cmd` for creating zero-scripting asset packs.

8. **Presets & Automatic Co-Save Persistence**
   - Save, load, share, and delete separate **Face** and **Body** presets in `BepInEx/plugins/RacemenuAvalon/Presets/*.rmpreset.json` (morphs, colors, proportions, overlays, custom assets, and sculpt vertex deltas). Older full-character presets still load.
   - Automatically saves & restores per save-slot in `CoSaves/` across loads, scene transitions, and equipment reloads.

## Installation

1. Install **BepInEx 5** (for the Mono branch) or **BepInEx 6 IL2CPP** (for the IL2CPP branch) into Tainted Grail: The Fall of Avalon.
2. Extract the matching release archive into your game root directory so `RacemenuAvalon.dll` is located at `<GameDir>/BepInEx/plugins/RacemenuAvalon/RacemenuAvalon.dll`.
3. Launch the game and open Character Creator or press **F8** in-game.

## Building from Source

Requires the **.NET SDK** and an installation of Tainted Grail: The Fall of Avalon with BepInEx installed.

**Mono (BepInEx 5, `netstandard2.1`):**

```cmd
set GAME_DIR=C:\Path\To\Tainted Grail The Fall of Avalon
build.cmd
```

**IL2CPP (BepInEx 6 IL2CPP, `net6.0` — launch the game once first so `BepInEx\interop` is generated):**

```cmd
set GAME_DIR=C:\Path\To\Tainted Grail The Fall of Avalon
build-il2cpp.cmd
```

Or build directly with `dotnet`:

```cmd
dotnet build src/RacemenuAvalon/RacemenuAvalon.csproj -c Release -p:GameDir="C:\Path\To\Tainted Grail The Fall of Avalon"
dotnet build src/RacemenuAvalon.IL2CPP/RacemenuAvalon.IL2CPP.csproj -c Release -p:GameDir="C:\Path\To\Tainted Grail The Fall of Avalon"
```
