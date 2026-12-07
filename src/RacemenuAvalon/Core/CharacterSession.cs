using System;
using System.Collections.Generic;
using RacemenuAvalon.Engines;

namespace RacemenuAvalon.Core;

/// <summary>
/// Everything RaceMenu keeps for ONE character: its <see cref="RaceMenuState"/>, its <see cref="TargetContext"/> and its
/// own instances of every engine that caches per-character data (bound meshes, rig metadata, morph snapshots, overlay
/// composites, ...). The hero (in-world body, Character Creator preview and Inventory / Character Sheet previews) is
/// <see cref="Plugin.HeroSession"/>; every customized NPC gets its own session from the optional NPC Editor add-on, so editing or re-applying an NPC never rebinds, wipes or re-uploads anything of
/// the hero (or of another NPC).
///
/// The shared plumbing (UI panels, undo, Harmony hooks, the apply pipeline) reads <c>Plugin.ActiveState</c>,
/// <c>Plugin.Target</c>, <c>Plugin.BodyMorphs</c>, ... - those resolve through <see cref="CharacterScope"/> to the session
/// that is being worked on, so the same code drives the hero or an NPC without a second copy of it.
/// </summary>
public sealed class CharacterSession
{
    public const string HeroKey = "hero";

    public string Key { get; }
    public bool IsHero { get; }
    public string DisplayName { get; set; }

    private RaceMenuState _state;
    public RaceMenuState State
    {
        get => _state;
        set
        {
            if (ReferenceEquals(_state, value)) return;
            _state = value;
            StateReplaced?.Invoke(this);
        }
    }

    /// <summary>Raised when <see cref="State"/> is swapped for another object (preset load, co-save restore, new game).</summary>
    public event Action<CharacterSession> StateReplaced;

    public TargetContext Target { get; set; }

    public MorphEngine Morphs { get; set; }
    public ColorOverrideEngine Colors { get; set; }
    public BoneTransformEngine Bones { get; set; }
    public BodyMorphEngine BodyMorphs { get; set; }
    public FaceMorphEngine FaceMorphs { get; set; }
    public SculptEngine Sculpt { get; set; }
    public OverlayEngine Overlays { get; set; }

    // ---- NPC bookkeeping (unused for the hero; used by optional RacemenuAvalon.NpcEditor add-on) ----
    /// <summary>Signature of the renderers / meshes the profile was last applied to.</summary>
    public int LastAppliedTargetSig;
    public int LastAppliedStateSig;
    public int EditStartSig;
    public bool HadPerSaveOnEditStart;
    public bool PendingApply;
    public float PendingSince = -1f;
    public float PartialReadySince = -1f;
    public bool GpuReapplyRequested;
    public bool Live;
    public bool Disposed;

    public CharacterSession(string key, bool isHero, RaceMenuState state)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
        IsHero = isHero;
        _state = state ?? new RaceMenuState();
        Target = new TargetContext();
    }

    /// <summary>A fresh, independent engine set for a non-hero character.</summary>
    public static CharacterSession CreateWithEngines(string key, RaceMenuState state)
    {
        var s = new CharacterSession(key, isHero: false, state)
        {
            Morphs = new MorphEngine(),
            Colors = new ColorOverrideEngine(),
            Bones = new BoneTransformEngine(),
            BodyMorphs = new BodyMorphEngine(),
            FaceMorphs = new FaceMorphEngine(),
            Sculpt = new SculptEngine(),
            Overlays = new OverlayEngine()
        };
        return s;
    }

    public override string ToString() => IsHero ? "Hero" : $"NPC '{DisplayName}' ({Key})";
}

/// <summary>
/// Which character the shared RaceMenu code is currently working on.
///
/// Resolution order: the innermost <see cref="Push"/> frame (synchronous apply of a specific character, hero hooks that
/// run while the NPC editor is open), else the NPC being edited in the NPC Editor (<see cref="EditSession"/>), else the
/// hero. Frames are strictly synchronous (push / pop around a block of code, never across an await), so an NPC can never
/// "leak" into hero code paths or the other way round.
/// </summary>
public static class CharacterScope
{
    private static readonly List<CharacterSession> Stack = new List<CharacterSession>(4);

    /// <summary>The NPC currently open in the NPC Editor (null = the hero / Character Creator owns the UI).</summary>
    public static CharacterSession EditSession { get; set; }

    public static CharacterSession Current
    {
        get
        {
            int n = Stack.Count;
            if (n > 0) return Stack[n - 1];
            return EditSession ?? Plugin.HeroSession;
        }
    }

    public static bool IsHeroCurrent => Current?.IsHero ?? true;

    /// <summary>Makes <paramref name="session"/> the current character until the returned frame is disposed.</summary>
    public static Frame Push(CharacterSession session)
    {
        if (session == null) return default;
        Stack.Add(session);
        return new Frame(Stack.Count);
    }

    /// <summary>Runs hero-only code (save hooks, hero re-application, preview watchers) as the hero even while an NPC is edited.</summary>
    public static Frame Hero() => Push(Plugin.HeroSession);

    public readonly struct Frame : IDisposable
    {
        private readonly int _depth;
        internal Frame(int depth) { _depth = depth; }

        public void Dispose()
        {
            if (_depth <= 0) return;
            // Pop back to the depth this frame was created at (tolerates a missing inner Dispose after an exception)
            while (Stack.Count >= _depth)
                Stack.RemoveAt(Stack.Count - 1);
        }
    }
}
