// IL2CPP build only: registers our Unity component classes with the IL2CPP runtime (must run before any AddComponent).

using System;
using Il2CppInterop.Runtime.Injection;
using RacemenuAvalon.Engines;
using RacemenuAvalon.UI.Native;
using UnityEngine.EventSystems;

namespace RacemenuAvalon;

internal static class Il2CppSupport
{
    private static bool s_registered;

    public static void RegisterTypes()
    {
        if (s_registered) return;
        s_registered = true;

        Register<RaceMenuHostBehaviour>();
        Register<RmCustomMeshFollower>();
        Register<CollapseAnimator>();
        Register<LazyAssetThumb>();
        Register<BrushRingGraphic>();
        Register<SculptOverlayGraphic>();
        Register<NativeColorPopover.SVPadHandler>();
    }

    private static void Register<T>(params Type[] interfaces) where T : class
    {
        try
        {
            if (ClassInjector.IsTypeRegisteredInIl2Cpp<T>()) return;
            if (interfaces.Length == 0)
                ClassInjector.RegisterTypeInIl2Cpp<T>();
            else
                ClassInjector.RegisterTypeInIl2Cpp<T>(new RegisterTypeOptions { Interfaces = interfaces });
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[IL2CPP] Could not register {typeof(T).Name}: {ex}");
        }
    }
}
