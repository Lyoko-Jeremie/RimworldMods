using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 美食桌布范围豁免「在地上吃饭」：
    /// 同房间，或小人与桌布都在室外且距桌布占用区域最近格 50 格内，则不添加 AteWithoutTable。
    /// </summary>
    [HarmonyPatch(typeof(MemoryThoughtHandler), "TryGainMemory", new Type[] { typeof(Thought_Memory), typeof(Pawn) })]
    public static class Patch_AteWithoutTable_Room
    {
        private const int OutdoorRadiusSq = 2500;

        public static bool Prefix(MemoryThoughtHandler __instance, Thought_Memory newThought)
        {
            if (newThought == null || newThought.def != ThoughtDefOf.AteWithoutTable)
            {
                return true;
            }
            Pawn pawn = __instance.pawn;
            if (pawn == null || !pawn.Spawned)
            {
                return true;
            }
            MapComponent_FoodTableclothAura aura = MapComponent_FoodTableclothAura.Get(pawn.Map);
            if (aura == null || aura.Cloths.Count == 0)
            {
                return true;
            }

            Room pawnRoom = pawn.GetRoom();
            bool pawnOutdoors = pawnRoom == null || pawnRoom.PsychologicallyOutdoors;
            for (int i = 0; i < aura.Cloths.Count; i++)
            {
                Building_FoodTablecloth cloth = aura.Cloths[i];
                if (cloth == null || !cloth.Spawned)
                {
                    continue;
                }
                Room clothRoom = cloth.GetRoom();
                if (pawnRoom != null && pawnRoom == clothRoom)
                {
                    return false;
                }
                bool clothOutdoors = clothRoom == null || clothRoom.PsychologicallyOutdoors;
                // 用占用区域最近格，而不是左下角 Position，避免多格桌布边缘被高估距离。
                if (pawnOutdoors && clothOutdoors
                    && cloth.OccupiedRect().ClosestDistSquaredTo(pawn.Position) <= OutdoorRadiusSq)
                {
                    return false;
                }
            }
            return true;
        }
    }
}
