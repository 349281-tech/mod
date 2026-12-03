using System;
using System.Collections.Generic;
using UnityEngine;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Runtime PBR livery switcher for the F-15PI Peregrine:
    ///   0: Desert Ra'am Camo
    ///   1: USAF Mod Eagle Grey
    ///   2: USAF Have Glass V Dark Stealth
    /// Swaps only the exterior airframe skin slots, leaving canopy glass, tires, landing gear struts,
    /// cockpit interior/consoles, nozzles, lights, and screens untouched.
    /// </summary>
    [DisallowMultipleComponent]
    public class F15PILiveryController : MonoBehaviour
    {
        public Material desertRaamMaterial;
        public Material modEagleGreyMaterial;
        public Material haveGlassVMaterial;

        [NonSerialized] public int activeLiveryIndex;

        private struct SkinSlot
        {
            public Renderer renderer;
            public int materialIndex;
        }

        private readonly List<SkinSlot> _skinSlots = new List<SkinSlot>();
        private bool _slotsCached;

        private void Awake()
        {
            CacheSkinSlots();
        }

        public void CacheSkinSlots(bool forceRescan = false)
        {
            if (_slotsCached && !forceRescan)
                return;

            _skinSlots.Clear();
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;

                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    string clean = (m.name ?? string.Empty).Replace(" (Instance)", string.Empty).Trim().ToLowerInvariant();
                    if (IsAirframeSkinMaterialName(clean))
                        _skinSlots.Add(new SkinSlot { renderer = r, materialIndex = i });
                }
            }
            _slotsCached = true;
        }

        public static bool IsAirframeSkinMaterialName(string lowerMatName)
        {
            if (string.IsNullOrEmpty(lowerMatName))
                return false;
            if (lowerMatName.Contains("glass") || lowerMatName.Contains("cockpit") || lowerMatName.Contains("console")
                || lowerMatName.Contains("grip") || lowerMatName.Contains("toggle") || lowerMatName.Contains("guard")
                || lowerMatName.Contains("gearknob") || lowerMatName.Contains("backlit") || lowerMatName.Contains("whitetick")
                || lowerMatName.Contains("panelrecess") || lowerMatName.Contains("rotaryknob") || lowerMatName.Contains("rearmfd")
                || lowerMatName.Contains("avionics") || lowerMatName.Contains("wad_") || lowerMatName.Contains("flir")
                || lowerMatName.Contains("gunmetal") || lowerMatName.Contains("oleo") || lowerMatName.Contains("tire")
                || lowerMatName.Contains("landinglights") || lowerMatName.Contains("innerseal")
                || lowerMatName.Contains("flame") || lowerMatName.Contains("nozzle"))
                return false;

            return lowerMatName.Contains("f15pi_livery_")
                || lowerMatName.Contains("f15pi_airframe_skin")
                || lowerMatName.Contains("f15e_airframe_mat");
        }

        public void SetMaterials(Material desertMat, Material modEagleMat, Material haveGlassMat)
        {
            if (desertMat != null) desertRaamMaterial = desertMat;
            if (modEagleMat != null) modEagleGreyMaterial = modEagleMat;
            if (haveGlassMat != null) haveGlassVMaterial = haveGlassMat;
            ApplyLivery(activeLiveryIndex);
        }

        public int ApplyLivery(int liveryIndex)
        {
            int idx = Mathf.Clamp(liveryIndex, 0, 2);
            Material target = idx switch
            {
                0 => desertRaamMaterial ?? modEagleGreyMaterial ?? haveGlassVMaterial,
                1 => modEagleGreyMaterial ?? desertRaamMaterial ?? haveGlassVMaterial,
                2 => haveGlassVMaterial ?? modEagleGreyMaterial ?? desertRaamMaterial,
                _ => desertRaamMaterial
            };
            activeLiveryIndex = idx;
            if (target != null)
                ApplySkinMaterial(target);
            return idx;
        }

        public void ApplySkinMaterial(Material skinMat)
        {
            if (skinMat == null)
                return;

            CacheSkinSlots();
            if (_skinSlots.Count == 0)
                CacheSkinSlots(forceRescan: true);

            for (int i = 0; i < _skinSlots.Count; i++)
            {
                SkinSlot slot = _skinSlots[i];
                if (slot.renderer == null) continue;
                Material[] mats = slot.renderer.sharedMaterials;
                if (mats == null || slot.materialIndex < 0 || slot.materialIndex >= mats.Length) continue;
                if (mats[slot.materialIndex] == skinMat) continue;
                mats[slot.materialIndex] = skinMat;
                slot.renderer.sharedMaterials = mats;
            }
        }
    }
}
