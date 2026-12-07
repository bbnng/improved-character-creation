using System;
using System.Collections.Generic;
using Awaken.TG.Main.Character.Features;
using Awaken.TG.Main.Character.Features.Config;
using Awaken.TG.Main.Heroes.CharacterCreators.Data;
using Awaken.TG.Main.UI.Components;
using UnityEngine;
#if IL2CPP
using Il2CppInterop.Runtime;
#endif

namespace RacemenuAvalon.Core;

/// <summary>
/// The few operations that are written differently on Mono and IL2CPP, kept in one place so the rest of the code is
/// identical for both builds. On Mono every helper is exactly the original one-liner.
/// </summary>
public static class RuntimeCompat
{
    // ------------------------------------------------------------------ identity & casts
    // IL2CPP hands out managed WRAPPERS for game/Unity objects: two wrappers can point at the same native object
    // (ReferenceEquals false) and a wrapper only has the type it was fetched as (a Transform that is really a
    // RectTransform fails `as RectTransform`). These helpers are the plain C# operations on Mono.

    /// <summary><c>ReferenceEquals(a, b)</c> that also matches two IL2CPP wrappers of the same native object.</summary>
    public static bool Same(object a, object b)
    {
        if (ReferenceEquals(a, b)) return true;
#if IL2CPP
        if (a is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase ia && b is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase ib)
            return ia.Pointer != IntPtr.Zero && ia.Pointer == ib.Pointer;
#endif
        return false;
    }

    /// <summary><c>o as T</c> (IL2CPP: checks the real native type).</summary>
    public static T As<T>(object o) where T : class
    {
        if (o == null) return null;
        if (o is T direct) return direct;
#if IL2CPP
        if (o is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase ib && ib.Pointer != IntPtr.Zero)
            return CastCache<T>.TryCast(ib);
#endif
        return null;
    }

    /// <summary><c>o is T</c> (IL2CPP: checks the real native type).</summary>
    public static bool Is<T>(object o) where T : class => As<T>(o) != null;

    /// <summary>A game model passed where the API wants the <c>IModel</c> interface (IL2CPP proxies implement no interfaces).</summary>
    public static Awaken.TG.MVC.IModel AsModel(Awaken.TG.MVC.Model model)
    {
        if (model == null) return null;
#if IL2CPP
        return model.Cast<Awaken.TG.MVC.IModel>();
#else
        return model;
#endif
    }

#if IL2CPP
    private static class CastCache<T> where T : class
    {
        private static readonly System.Reflection.MethodInfo s_tryCast = typeof(T).IsSubclassOf(typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase))
            ? typeof(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase).GetMethod("TryCast")?.MakeGenericMethod(typeof(T))
            : null;

        public static T TryCast(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase o)
        {
            if (s_tryCast == null) return null;
            try { return s_tryCast.Invoke(o, null) as T; }
            catch { return null; }
        }
    }
#endif

    // ------------------------------------------------------------------ private field reflection
    // IL2CPP interop types expose every field (private ones too) as a PUBLIC PROPERTY of the same name, so
    // AccessTools.Field finds nothing there. Field() returns a FieldInfo on both runtimes (on IL2CPP a thin adapter over
    // that property), so call sites keep using FieldInfo.GetValue / SetValue unchanged.

    /// <summary><c>AccessTools.Field(type, name)</c> that also works on IL2CPP interop types.</summary>
    public static System.Reflection.FieldInfo Field(Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name)) return null;
#if IL2CPP
        // Property first (plain reflection, so a miss doesn't spam HarmonyX "could not find" warnings)
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        for (var t = type; t != null; t = t.BaseType)
        {
            var p = t.GetProperty(name, all);
            if (p != null && p.GetIndexParameters().Length == 0) return new PropertyBackedField(p);
            var df = t.GetField(name, all);
            if (df != null) return df;
        }
        return null;
#else
        return HarmonyLib.AccessTools.Field(type, name);
#endif
    }

#if IL2CPP
    private sealed class PropertyBackedField : System.Reflection.FieldInfo
    {
        private readonly System.Reflection.PropertyInfo _p;
        public PropertyBackedField(System.Reflection.PropertyInfo p) { _p = p; }

        public override object GetValue(object obj) => _p.GetValue(obj);
        public override void SetValue(object obj, object value, System.Reflection.BindingFlags invokeAttr, System.Reflection.Binder binder,
            System.Globalization.CultureInfo culture) => _p.SetValue(obj, value, invokeAttr, binder, null, culture);

        public override Type FieldType => _p.PropertyType;
        public override string Name => _p.Name;
        public override Type DeclaringType => _p.DeclaringType;
        public override Type ReflectedType => _p.ReflectedType;
        public override System.Reflection.FieldAttributes Attributes =>
            System.Reflection.FieldAttributes.Public | (_p.GetGetMethod(true)?.IsStatic == true ? System.Reflection.FieldAttributes.Static : 0);
        public override RuntimeFieldHandle FieldHandle => throw new NotSupportedException();
        public override object[] GetCustomAttributes(bool inherit) => _p.GetCustomAttributes(inherit);
        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => _p.GetCustomAttributes(attributeType, inherit);
        public override bool IsDefined(Type attributeType, bool inherit) => _p.IsDefined(attributeType, inherit);
    }
#endif

    // ------------------------------------------------------------------ construction & events

    /// <summary><c>new GameObject(name, typeof(A), typeof(B))</c> (IL2CPP needs Il2Cpp types for the components).</summary>
    public static GameObject NewGameObject(string name, params Type[] components)
    {
#if IL2CPP
        var go = new GameObject(name);
        foreach (var t in components)
        {
            if (t == typeof(Transform)) continue;
            if (t == typeof(RectTransform) && go.GetComponent<RectTransform>() != null) continue;
            go.AddComponent(Il2CppType.From(t));
        }
        return go;
#else
        return new GameObject(name, components);
#endif
    }

#if IL2CPP
    private static readonly Dictionary<(IntPtr, Action), Il2CppSystem.Action> s_onClick = new Dictionary<(IntPtr, Action), Il2CppSystem.Action>();
#endif

    /// <summary><c>button.OnClick += action</c></summary>
    public static void AddOnClick(ARButton button, Action action)
    {
        if (button == null || action == null) return;
#if IL2CPP
        var key = (button.Pointer, action);
        if (s_onClick.ContainsKey(key)) return;
        var il2 = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(action);
        s_onClick[key] = il2;
        button.add_OnClick(il2);
#else
        button.OnClick += action;
#endif
    }

    /// <summary><c>button.OnClick -= action</c></summary>
    public static void RemoveOnClick(ARButton button, Action action)
    {
        if (button == null || action == null) return;
#if IL2CPP
        var key = (button.Pointer, action);
        if (!s_onClick.TryGetValue(key, out var il2)) return;
        s_onClick.Remove(key);
        button.remove_OnClick(il2);
#else
        button.OnClick -= action;
#endif
    }

    /// <summary><c>new FaceSkinTexturesFeature(skinConfig)</c></summary>
    public static FaceSkinTexturesFeature NewFaceSkin(CharacterSkinConfig skinConfig)
    {
#if IL2CPP
        return new FaceSkinTexturesFeature(ref skinConfig);
#else
        return new FaceSkinTexturesFeature(skinConfig);
#endif
    }

    /// <summary><c>new FaceTattooFeature(new TattooConfig(data, color))</c></summary>
    public static FaceTattooFeature NewFaceTattoo(CharacterTattooConfig data, Color color)
    {
        var cfg = new TattooConfig(data, color);
#if IL2CPP
        return new FaceTattooFeature(ref cfg);
#else
        return new FaceTattooFeature(cfg);
#endif
    }

    /// <summary><c>new BodyTattooFeature(new TattooConfig(data, color))</c></summary>
    public static BodyTattooFeature NewBodyTattoo(CharacterTattooConfig data, Color color)
    {
        var cfg = new TattooConfig(data, color);
#if IL2CPP
        return new BodyTattooFeature(ref cfg);
#else
        return new BodyTattooFeature(cfg);
#endif
    }

    /// <summary>RectTransform.GetWorldCorners. On IL2CPP the interop fills a temporary native copy of the array (ours stays zero), so compute it here.</summary>
    public static void GetWorldCorners(RectTransform rt, Vector3[] corners)
    {
        if (rt == null || corners == null || corners.Length < 4) return;
#if IL2CPP
        Rect r = rt.rect;
        corners[0] = rt.TransformPoint(new Vector3(r.xMin, r.yMin, 0f));
        corners[1] = rt.TransformPoint(new Vector3(r.xMin, r.yMax, 0f));
        corners[2] = rt.TransformPoint(new Vector3(r.xMax, r.yMax, 0f));
        corners[3] = rt.TransformPoint(new Vector3(r.xMax, r.yMin, 0f));
#else
        rt.GetWorldCorners(corners);
#endif
    }

    // ---- CharacterCreatorTemplate element access ----
    // The game's accessors return `ref T`; the IL2CPP interop turns that into a reinterpret of a native pointer
    // (garbage / ObjectCollectedException), so read the backing arrays there instead.
#if IL2CPP
    public static CharacterCreatorColor SkinColorAt(CharacterCreatorTemplate t, int i) => t.skinColors[i];
    public static CharacterCreatorColor EyeColorAt(CharacterCreatorTemplate t, int i) => t.eyeColors[i];
    public static CharacterCreatorColor TattooColorAt(CharacterCreatorTemplate t, int i) => t.tattooColors[i];
    public static CharacterCreatorHairConfig HairColorAt(CharacterCreatorTemplate t, int i) => t.hairColors[i];
    public static CharacterFaceTattoo FaceTattooAt(CharacterCreatorTemplate t, int i) => t.faceTattoos[i];
    public static CharacterBodyTattoo BodyTattooAt(CharacterCreatorTemplate t, int i) => t.bodyTattoos[i];
#else
    public static CharacterCreatorColor SkinColorAt(CharacterCreatorTemplate t, int i) => t.SkinColor(i);
    public static CharacterCreatorColor EyeColorAt(CharacterCreatorTemplate t, int i) => t.EyeColor(i);
    public static CharacterCreatorColor TattooColorAt(CharacterCreatorTemplate t, int i) => t.TattooColors(i);
    public static CharacterCreatorHairConfig HairColorAt(CharacterCreatorTemplate t, int i) => t.HairColor(i);
    public static CharacterFaceTattoo FaceTattooAt(CharacterCreatorTemplate t, int i) => t.FaceTattoos(i);
    public static CharacterBodyTattoo BodyTattooAt(CharacterCreatorTemplate t, int i) => t.BodyTattoos(i);
#endif
}
