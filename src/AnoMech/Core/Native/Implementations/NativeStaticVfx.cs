using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVMath = FFXIVClientStructs.FFXIV.Common.Math;

namespace AnoMech.Core.Native.Implementations;

// Exact 1:1 clone of VFXEditor.Structs.Vfx.StaticVfx:
// 1. VfxObject.Create(path, "Client.System.Scheduler.Instance.VfxObject")
// 2. StaticVfxRun(vfx, 0.0f, 0xFFFFFFFFu)
// 3. Apply Position, Rotation, Scale (ground-zone avfx like abi_swl053g.avfx have
//    Revised Scale = 0.066 (~1/15), so passing radius in yalms gives true 15y size)
// 4. obj->UpdateTransforms(true)
internal static unsafe class NativeStaticVfx
{
    public const string DefaultPool = "Client.System.Scheduler.Instance.VfxObject";

    private const string StaticVfxRunSig = "E8 ?? ?? ?? ?? B0 02 EB 02";
    private const string StaticVfxRemoveSig = "40 53 48 83 EC 20 48 8B D9 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 28 33 D2 E8 ?? ?? ?? ?? 48 8B 8B ?? ?? ?? ?? 48 85 C9";

    private static bool initialized;
    private static delegate* unmanaged<nint, float, uint, nint> runFn;
    private static delegate* unmanaged<nint, nint> removeFn;

    public static bool Available
    {
        get
        {
            EnsureInitialized();
            return runFn != null && removeFn != null;
        }
    }

    private static void EnsureInitialized()
    {
        if (initialized) return;
        initialized = true;

        Plugin.SigScanner.TryScanText(StaticVfxRunSig, out var rAddr);
        Plugin.SigScanner.TryScanText(StaticVfxRemoveSig, out var dAddr);

        if (rAddr != nint.Zero) runFn = (delegate* unmanaged<nint, float, uint, nint>)rAddr;
        if (dAddr != nint.Zero) removeFn = (delegate* unmanaged<nint, nint>)dAddr;

        DiagnosticLog.Info($"[NativeStaticVfx] init: run=0x{rAddr:X}, remove=0x{dAddr:X}");
    }

    public static nint Spawn(string avfxPath, Vector3 worldPos, float rotation = 0f, float scale = 1f, string pool = DefaultPool)
    {
        if (!Available) return nint.Zero;
        try
        {
            var obj = VfxObject.Create(avfxPath, pool);
            if (obj == null)
            {
                DiagnosticLog.Warn($"[NativeStaticVfx] VfxObject.Create returned null for path=\"{avfxPath}\"");
                return nint.Zero;
            }

            var vfx = (nint)obj;
            var runRet = runFn(vfx, 0.0f, 0xFFFFFFFFu);

            obj->Position = new FFXIVMath.Vector3(worldPos.X, worldPos.Y, worldPos.Z);
            var q = Quaternion.CreateFromYawPitchRoll(rotation, 0f, 0f);
            obj->Rotation = new FFXIVMath.Quaternion(q.X, q.Y, q.Z, q.W);
            obj->Scale = new FFXIVMath.Vector3(scale, scale, scale);
            obj->UpdateTransforms(true);

            DiagnosticLog.Info(
                $"[NativeStaticVfx] Spawn ok: path=\"{avfxPath}\" ptr=0x{vfx:X} runRet=0x{runRet:X} " +
                $"pos=({obj->Position.X:F2},{obj->Position.Y:F2},{obj->Position.Z:F2}) " +
                $"scale=({obj->Scale.X:F2},{obj->Scale.Y:F2},{obj->Scale.Z:F2})");
            return vfx;
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[NativeStaticVfx] Spawn({avfxPath}) failed: {e}");
            return nint.Zero;
        }
    }

    public static void Remove(nint vfx)
    {
        if (vfx == nint.Zero || removeFn == null) return;
        try
        {
            removeFn(vfx);
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[NativeStaticVfx] Remove(0x{vfx:X}) failed: {e.Message}");
        }
    }
}
