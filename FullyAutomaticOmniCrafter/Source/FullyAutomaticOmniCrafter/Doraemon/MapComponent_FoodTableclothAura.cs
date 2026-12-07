using System.Collections.Generic;
using RimWorld;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 美食桌布的地图级注册表与彩蛋思绪刷新器。
    /// 桌布 SpawnSetup/DeSpawn 时登记/注销，读档 FinalizeInit 时重建；
    /// 每 250 tick（原版 TickRare 节奏）检查一次，半径 10 格内且桌布上有食物时续期「是美食桌布！！！」。
    /// </summary>
    public class MapComponent_FoodTableclothAura : MapComponent
    {
        private const int AuraRadiusSq = 100;
        private const string JoyThoughtDefName = "OT_Doraemon_FoodTableclothJoy";

        private readonly List<Building_FoodTablecloth> cloths = new List<Building_FoodTablecloth>();
        private int ticks;
        private static ThoughtDef joyDef;

        public MapComponent_FoodTableclothAura(Map map) : base(map)
        {
        }

        public List<Building_FoodTablecloth> Cloths => cloths;

        public static MapComponent_FoodTableclothAura Get(Map map)
        {
            return map?.GetComponent<MapComponent_FoodTableclothAura>();
        }

        public void Register(Building_FoodTablecloth cloth)
        {
            if (cloth != null && !cloths.Contains(cloth))
            {
                cloths.Add(cloth);
            }
        }

        public void Unregister(Building_FoodTablecloth cloth)
        {
            if (cloth != null)
            {
                cloths.Remove(cloth);
            }
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            cloths.Clear();
            foreach (Building_FoodTablecloth cloth in map.listerBuildings.AllBuildingsColonistOfClass<Building_FoodTablecloth>())
            {
                if (cloth.Spawned)
                {
                    cloths.Add(cloth);
                }
            }
        }

        public override void MapComponentTick()
        {
            base.MapComponentTick();
            if (++ticks < GenTicks.TickRareInterval)
            {
                return;
            }
            ticks = 0;
            if (cloths.Count == 0)
            {
                return;
            }
            ThoughtDef thought = JoyDef;
            if (thought == null)
            {
                return;
            }
            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn == null || !pawn.Spawned || pawn.needs?.mood == null)
                {
                    continue;
                }
                if (IsInRange(pawn))
                {
                    pawn.needs.mood.thoughts.memories.TryGainMemoryFast(thought);
                }
            }
        }

        private static ThoughtDef JoyDef
        {
            get
            {
                if (joyDef == null)
                {
                    joyDef = DefDatabase<ThoughtDef>.GetNamed(JoyThoughtDefName, false);
                }
                return joyDef;
            }
        }

        private bool IsInRange(Pawn pawn)
        {
            Room pawnRoom = pawn.GetRoom();
            bool pawnOutdoors = pawnRoom == null || pawnRoom.PsychologicallyOutdoors;
            for (int i = 0; i < cloths.Count; i++)
            {
                Building_FoodTablecloth cloth = cloths[i];
                if (cloth == null || !cloth.Spawned || cloth.Map != map || !cloth.HasFood)
                {
                    continue;
                }
                Room clothRoom = cloth.GetRoom();
                if (pawnRoom != null && pawnRoom == clothRoom)
                {
                    return true;
                }
                bool clothOutdoors = clothRoom == null || clothRoom.PsychologicallyOutdoors;
                // 用桌布占用区域到小人的最近距离：cloth.Position 只是左下角，
                // 多格桌布若从角落起算会把边缘处的距离高估 1~2 格，导致「有时不出现」。
                if (pawnOutdoors && clothOutdoors
                    && cloth.OccupiedRect().ClosestDistSquaredTo(pawn.Position) <= AuraRadiusSq)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
