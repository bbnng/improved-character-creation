# Improved Character Creation — Modder & Asset Pack Guide (Zero Scripting)

Improved Character Creation supports **plug-and-play** custom Hairs, Beards, Eyes, Eyebrows, Face/Body Tattoos, Face/Body Skins and Face/Body Overlays (makeup, scars, warpaint, freckles), with native-styled preview tiles in Character Creator and **no C# required**.

Everything uses the game's own shaders and colour features, so custom assets react to Hair/Beard Color (all dye channels), Hair ↔ Brows sync, Eye Color, Tattoo Color/Glow and Skin tint exactly like vanilla ones, and they are saved with the character (Save → Load, F8 menu, first/third person, Inventory and Character Sheet previews).

> The plugin's folders keep their technical name: `BepInEx/plugins/RacemenuAvalon/`.

---

## Option 1: Visual Pack Creator (recommended)

Double-click **`Tools\RaceMenuPackCreator.cmd`**:
1. Enter **Pack Name**, **Author**, **Version**.
2. Choose a **Category** and **Gender** (`Any`, `Male`, `Female`).
3. Browse or **drag & drop** the main file (`.obj`, `.bundle`, `.png`, `.jpg`, `.tga`).
4. Optional files:
   - **Preview PNG** → copied as `<Name>_thumb.png`.
   - **Diffuse/Normal** → hairs & beards: the strand diffuse (`<Name>.png`); every other category: the normal map (`<Name>_normal.png`).
   - **Alpha/Mask** → hairs & beards: strand opacity (`<Name>_alpha.png`); skins: the mask map (`<Name>_mask.png`).
5. Optional settings (only written to `pack.json` when changed):
   - **Auto-fit** (`Default` / `On` / `Off`), **Offset** (`x, y, z` metres), **Rotation** (`x, y, z` degrees), **Scale** (`1.05` or `x, y, z`) for hairs & beards.
   - **Mask mode** for tattoos & overlays, **Eye tint** for eyes.
6. **Install to Game Folder** to test live, or **Export Nexus-Ready .ZIP**.

---

## Option 2: Direct folder drop

```
BepInEx/plugins/RacemenuAvalon/Packs/<YourPackName>/      (or loose files in .../RacemenuAvalon/Assets/ with the same sub-folders)
├── pack.json              (optional: pack name, author, per-item settings - see below)
├── Hairs/                 (.obj or Unity .bundle/.unity3d; optional Male/ and Female/ sub-folders)
├── Beards/                (.obj or Unity .bundle/.unity3d)
├── Eyes/                  (iris textures)
├── Eyebrows/              (brow textures)
├── FaceTattoos/           (tattoo masks / transparent art)
├── BodyTattoos/
├── FaceSkins/             (face albedo + optional _normal / _mask)
├── BodySkins/             (body albedo + optional _normal / _mask)
└── Overlays/
    ├── Face/              (makeup, scars, warpaint, freckles)
    └── Body/              (body markings, scars)
```

Supported images: `.png`, `.jpg`/`.jpeg`, `.tga` (uncompressed or RLE).

### Gender filtering (no JSON needed)
Put files in a `Male/` or `Female/` sub-folder, **or** end the file name with `_M`/`_F` (also `_male`/`_female`), e.g. `VikingBraid_F.obj`. Everything else is unisex. `pack.json` `gender` overrides both.

### Companion files (matched by name, next to the asset)

| Suffix | Used for | Meaning |
|---|---|---|
| `_thumb`, `_preview`, `_icon` | all | Custom tile image (otherwise one is generated) |
| *(same name)*, `_diffuse`, `_albedo`, `_basecolor`, `_d` | hairs, beards | Strand diffuse. Grayscale works best: Hair/Beard Color tints it like vanilla hair |
| `_alpha`, `_opacity` | hairs, beards | Strand opacity (white = hair, black = gap); replaces the diffuse alpha |
| `_normal`, `_nrm`, `_n` | hairs, beards, skins, tattoos | Normal map (linear) |
| `_mask` | hairs, beards, skins | Hair: RealHair `_MaskMap`. Skin: `_MaskMap` with the same channel layout as vanilla skin masks |
| `_root` | hairs, beards | Root→tip gradient (black = root at the scalp, white = tip). Generated from the mesh when missing |
| `_id` | hairs, beards | Per-strand variation (`_IDMap`) |
| `_flow` | hairs, beards | Strand flow map (`_FlowMap`) |

Files ending in these suffixes are never listed as assets of their own (unless `pack.json` lists them as an item).

---

## Category conventions

### Eyes (iris)
- Applied to the game's eye shader as `_Iris_BaseColor` (the slot the vanilla irises use).
- **Grayscale** irises are tinted by **Eye Color**, like vanilla. **Coloured** irises keep their colours unless Eye Color is enabled. Force either way with `"tintable": true/false`.
- Transparent PNGs are used as they are. Opaque images get the vanilla iris alpha disc automatically. The outer 2 px are always cleared, which prevents the "+"-shaped smear across the eye white.
- Layout: the iris centred, filling about the middle 80 % of the square image (same as vanilla).

### Eyebrows
- Applied as `_DiffuseMap` on the game's brow material, so **Eyebrow Color** and **Hair ↔ Brows sync** work.
- Use a transparent PNG laid out like the vanilla brow textures. An opaque image is converted (dark strokes on a light background, or light strokes on a dark background, become alpha).

### Tattoos (face & body)
- The game's tattoo masks are channel-packed: **R/G/B/A = colour slots A/B/C/D**. Character Creator's single Tattoo Color drives **Channel C (blue)**.
- **Just drop ordinary art.** Images are converted to a Channel-C mask automatically (`maskMode: auto`):
  - transparent PNG → alpha is the ink,
  - black/dark background → brightness is the ink,
  - white/light background (black ink on paper) → difference from the background is the ink.
- Force a rule with `maskMode`: `alpha`, `luminance`, `inverse`, `channels` (brightest RGB channel), `background`.
- `maskMode: "packed"` keeps an already channel-packed RGBA mask untouched (expert use: all four colour slots).
- Tattoo Color and Tattoo Glow work like vanilla. A `_normal` companion is used as `_TattooNormalMap`.
- Face tattoos use the face UV layout, body tattoos the body UV layout (export the head/body .obj from the Sculpt tab to paint on).

### Skins (face & body)
- Albedo → `_DiffuseMap`, `_normal` → `_NormalMap`, `_mask` → `_MaskMap` (the shader slots vanilla skins use). Missing companions keep the vanilla ones.
- **Skin Color** still tints the result, so paint the albedo at a neutral mid tone.
- Face skins use the face UV layout, body skins the body UV layout.

### Overlays (face & body)
- Makeup, scars, warpaint, freckles. Same coverage rules as tattoos (`maskMode` works here too). The overlay's own RGB is not kept: each overlay layer is coloured by its layer colour in the Overlays panel.
- Overlays are composited into the free tattoo colour slots, so they stack on top of any vanilla or custom tattoo. Limit: **2 distinct overlay colours** while a tattoo is worn (3 without one). Layers sharing a colour are merged into one slot.
- Blend modes are approximated against the current skin tone.
- Removing all overlays restores the exact previous tattoo mask and colours.

---

## Hairs & Beards (.obj / .bundle)

### Coordinate convention
The easiest workflow: **Sculpt tab → Mesh File → Export .OBJ** writes the current head to `BepInEx/plugins/RacemenuAvalon/Sculpts/<name>.obj`. Model your hair or beard against that head and export with the **same** importer/exporter settings (positions are raw game coordinates: metres, Y-up). Assets authored this way are detected and keep their exact placement.

Other assets are aligned automatically (`autoFit`, on by default for `.obj`):
- **Units**: metres, centimetres or millimetres are detected from the mesh size.
- **Up axis**: Z-up exports (e.g. a Blender scene saved without axis conversion) are rotated to Y-up.
- **Facing**: the mesh is turned to face the same way as the head.
- **Fit**: hairs are scaled and moved onto the skull (about 6 mm above the scalp), beards are moved onto the jaw (about 3 mm above the skin), for male and female heads. Anything left inside the skin is pushed out.

After placement the mesh:
- follows the **Head bone** (animation, head scale, character height),
- **conforms** to face sliders, blendshapes and sculpts (`conform`, default true),
- hides under helmets/hoods like vanilla hair (`cover`),
- uses the **native hair material** cloned from the game's hair (all Hair/Beard Color channels: diffuse, root, tip, highlights, Hair ↔ Brows link) or HDRP/Lit as a fallback.

Choosing a custom hair/beard hides the vanilla one. Clicking the active tile again, the **Use Vanilla** tile, any vanilla hair/beard, a preset or randomize restores vanilla.

### `.bundle` specifics
- The first prefab in the bundle is used. Its materials are kept (cloned), so ship your own material, or let the mod give `.obj` hair the native one.
- `MeshFilter` meshes are taken as **Head-bone local**; `SkinnedMeshRenderer` meshes as **head bind space** (the exported head .obj space). Override with `space: "bone"` or `"head"`.
- `autoFit` is **off** by default for bundles. Fitting, conforming and pack.json offset/rotation/scale need the mesh's **Read/Write** import flag; non-readable meshes are shown exactly as authored.

### Placement fine-tuning
Applied after auto-fit, in character space (**+X = character's right, +Y = up, +Z = toward the face**), about the skull centre (hair) or jaw centre (beard):
- `offset`: `[x, y, z]` in metres, e.g. `[0, 0.005, -0.01]` = 5 mm up, 1 cm back.
- `rotation`: `[x, y, z]` in degrees (Unity order: Z, then X, then Y).
- `scale`: `1.03` or `[x, y, z]`.

---

## `pack.json` reference

Every field is optional. `items` keys are the file name (`Braid.obj`) or the name without extension (`Braid`).

```json
{
  "name": "Northern Styles",
  "author": "You",
  "version": "1.0.0",
  "defaultGender": "Any",
  "items": {
    "Braid.obj": {
      "displayName": "Viking Braid",
      "gender": "Female",
      "autoFit": true,
      "offset": [0, 0.004, 0],
      "rotation": [0, 0, 0],
      "scale": 1.0,
      "cover": "long"
    },
    "Warpaint.png": { "displayName": "Raven Warpaint", "maskMode": "luminance" },
    "Wolf.png": { "tintable": false }
  }
}
```

| Field | Values | Applies to |
|---|---|---|
| `displayName` | text | all |
| `gender` | `Any`, `Male`, `Female` | all |
| `preview` | file name of the tile image | all |
| `normal` | file name | hairs, beards, skins, tattoos |
| `diffuse`, `alpha`, `mask`, `root`, `id`, `flow` | file names (instead of the suffix rules) | hairs, beards (`mask` also skins) |
| `autoFit` | `true` / `false` (default: `.obj` true, `.bundle` false) | hairs, beards |
| `conform` | `true` / `false` (default true): follow face sliders & sculpts | hairs, beards |
| `units` | `auto`, `m`, `cm`, `mm` | hairs, beards |
| `upAxis` | `auto`, `y`, `z` | hairs, beards |
| `forward` | `auto`, `+z`, `-z`: which way the mesh's face side points | hairs, beards |
| `space` | `auto`, `bone`, `head` | `.bundle` |
| `offset` / `rotation` / `scale` | see Placement fine-tuning | hairs, beards |
| `material` | `auto`, `hair` (native hair shader), `lit` (HDRP/Lit) | `.obj` hairs, beards |
| `cover` | `auto`, `short`, `long`, `none`: hiding under headgear (`auto`: long if it reaches below the chin) | hairs (beards: `none` disables hiding) |
| `maskMode` | `auto`, `alpha`, `luminance`, `inverse`, `channels`, `background`, `packed` | tattoos, overlays |
| `tintable` | `true` / `false` | eyes |

---

## Previews, caching and reloading
- Tiles use a shaded clay head (or body) on charcoal, like the game's own icons: tattoos, overlays and skins are projected onto it, `.obj` hairs and beards are rendered fitted on the head. Dark ink gets a light backdrop so it stays visible.
- Tiles are built lazily (one per frame) and cached in memory and in `RacemenuAvalon/Cache/Thumbnails/` (safe to delete). A `_thumb` image always wins.
- Files are only scanned at game start and when you press **Presets → RaceMenu Options → Rescan Mod Assets & Packs Folders**. Rescan also rebuilds the custom parts on your character, so edited files show at once. Opening the menu never touches the disk.
