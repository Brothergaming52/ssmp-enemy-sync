using System;
using HarmonyLib;
using EnemySyncing.Components;

namespace EnemySyncing.Patches;

[HarmonyPatch(typeof(tk2dSpriteAnimator))]
[HarmonyPatch("Play", new Type[] { typeof(tk2dSpriteAnimationClip), typeof(float), typeof(float) })]
internal static class Patch_EnemyAnimatorPlay1 {
    private static void Prefix(tk2dSpriteAnimationClip clip, tk2dSpriteAnimator __instance) {
        if (clip != null && __instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea) && ea.isController) {
            ea.SendAnimation(clip.name);
        }
    }
}

[HarmonyPatch(typeof(tk2dSpriteAnimator))]
[HarmonyPatch("Play", new Type[] { typeof(tk2dSpriteAnimationClip) })]
internal static class Patch_EnemyAnimatorPlay2 {
    private static void Prefix(tk2dSpriteAnimationClip clip, tk2dSpriteAnimator __instance) {
        if (clip != null && __instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea) && ea.isController) {
            ea.SendAnimation(clip.name);
        }
    }
}

[HarmonyPatch(typeof(tk2dSpriteAnimator))]
[HarmonyPatch("Play", new Type[] { typeof(string) })]
internal static class Patch_EnemyAnimatorPlay3 {
    private static void Prefix(string name, tk2dSpriteAnimator __instance) {
        if (!string.IsNullOrEmpty(name) && __instance.gameObject.TryGetComponent<EnemyAvatar>(out var ea) && ea.isController) {
            ea.SendAnimation(name);
        }
    }
}
