using System;
using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// Many creatures and plants (Peeper, Gasopod, Rabbit Ray, hanging stingers) come with a hidden skeleton: the game works out their pose without giving
    /// it to anyone, so the traced scene can't bend them or even tell where they are. This asks Unity to lay such a skeleton open, once per
    /// object and only close to the player. The animation carries on where it was.
    public static class HiddenBones
    {
        public static bool Is(Renderer r) => r is SkinnedMeshRenderer s && s.sharedMesh != null && s.sharedMesh.bindposes.Length > 0 && s.bones.Length == 0;

        /// The animator to open for a renderer, or null if it is better left alone: things the player holds, rides or carries about.
        /// What the player opens and builds has to be opened too: at rest a fabricator's flap hung in the traced scene where nobody saw it, and threw a shadow with a hard edge on the one in the picture.
        public static Animator For(Renderer r)
        {
            if (!Is(r)) return null; var a = r.GetComponentInParent<Animator>(); if (a == null || a.hasTransformHierarchy || a.avatar == null) return null;
            if (r.GetComponentInParent<Player>() != null) return null; if (r.GetComponentInParent<Creature>() != null) return a;
            bool Part<T>() where T : Component => r.GetComponentInParent<T>() != null;
            if (Part<Vehicle>() || Part<Pickupable>() && !Part<Constructor>()) return null;
            return a;
        }

        private struct State { public int Name; public float Time, Weight; }
        /// Returns whether the skeleton is open now.
        public static bool Open(Animator a)
        {
            if (a.hasTransformHierarchy) return true; if (!a.isActiveAndEnabled || !a.isInitialized) return false;
            // A thing the player is just going through, or that is just opening, waits until it is done: opening the skeleton restarts the animation, and the player's camera may hang on it.
            bool thing = a.GetComponentInParent<Creature>() == null;
            if (thing) { if (Player.main != null && Player.main.cinematicModeActive) return false; for (int i = 0; i < a.layerCount; i++) if (a.IsInTransition(i)) return false; }
            // Opening starts the animation again, so what it was doing is noted and put back.
            bool plays = a.runtimeAnimatorController != null; var layers = new State[plays ? a.layerCount : 0]; var all = plays ? a.parameters : new AnimatorControllerParameter[0]; var values = new float[all.Length];
            for (int i = 0; i < layers.Length; i++)
            {
                var s = a.IsInTransition(i) ? a.GetNextAnimatorStateInfo(i) : a.GetCurrentAnimatorStateInfo(i); layers[i] = new State { Name = s.fullPathHash, Time = s.normalizedTime, Weight = a.GetLayerWeight(i) };
            }
            for (int i = 0; i < all.Length; i++)
            {
                var p = all[i]; values[i] = p.type == AnimatorControllerParameterType.Float ? a.GetFloat(p.nameHash) : p.type == AnimatorControllerParameterType.Int ? a.GetInteger(p.nameHash) : a.GetBool(p.nameHash) ? 1 : 0;
            }
            AnimatorUtility.DeoptimizeTransformHierarchy(a.gameObject);
            for (int i = 0; i < all.Length; i++)
            {
                var p = all[i]; if (a.IsParameterControlledByCurve(p.nameHash)) continue;
                if (p.type == AnimatorControllerParameterType.Float) a.SetFloat(p.nameHash, values[i]); else if (p.type == AnimatorControllerParameterType.Int) a.SetInteger(p.nameHash, (int)values[i]);
                else if (p.type == AnimatorControllerParameterType.Bool) a.SetBool(p.nameHash, values[i] > 0); else if (values[i] > 0) a.SetTrigger(p.nameHash);
            }
            for (int i = 0; i < layers.Length; i++) { if (i > 0) a.SetLayerWeight(i, layers[i].Weight); if (layers[i].Name != 0) a.Play(layers[i].Name, i, layers[i].Time); }
            if (thing && plays) a.Update(0); // in its pose at once: docked vehicles and the player hang on some of these bones
            return a.hasTransformHierarchy;
        }
    }
}
