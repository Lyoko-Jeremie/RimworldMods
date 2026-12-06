using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>美食桌布的食品选择窗口：只列出食品分类（Foods）内可搬运的物品。</summary>
    public class Dialog_FoodTablecloth : Window
    {
        private const float RowHeight = 34f;
        private const float IconSize = 30f;

        private readonly Building_FoodTablecloth building;
        private Vector2 scroll;
        private string search = string.Empty;
        private string lastSearch;
        private List<ThingDef> filtered;

        private static List<ThingDef> allFoods;

        public Dialog_FoodTablecloth(Building_FoodTablecloth building)
        {
            this.building = building;
            doCloseX = true;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = true;
        }

        public override Vector2 InitialSize => new Vector2(520f, 640f);

        public override void DoWindowContents(Rect inRect)
        {
            Widgets.Label(new Rect(0f, 0f, inRect.width, 24f), "FoodTablecloth_SelectFood".Translate());
            string newSearch = Widgets.TextField(new Rect(0f, 28f, inRect.width, 28f), search);
            if (newSearch != search)
            {
                search = newSearch;
            }

            Rect viewRect = new Rect(0f, 62f, inRect.width, inRect.height - 62f);
            EnsureFiltered();
            float contentHeight = Mathf.Max(viewRect.height, filtered.Count * RowHeight);
            Rect contentRect = new Rect(0f, 0f, viewRect.width - 16f, contentHeight);
            Widgets.BeginScrollView(viewRect, ref scroll, contentRect);

            float y = 0f;
            for (int i = 0; i < filtered.Count; i++)
            {
                ThingDef def = filtered[i];
                Rect row = new Rect(0f, y, contentRect.width, RowHeight - 2f);
                if (Widgets.ButtonInvisible(row))
                {
                    building.SetFoodDef(def);
                    Close();
                    break;
                }
                Widgets.ThingIcon(new Rect(row.x + 2f, row.y + 1f, IconSize, IconSize), def);
                Widgets.Label(new Rect(row.x + 38f, row.y + 6f, row.width - 42f, 24f), def.LabelCap);
                y += RowHeight;
            }

            Widgets.EndScrollView();
        }

        private void EnsureFiltered()
        {
            if (filtered != null && lastSearch == search)
            {
                return;
            }
            lastSearch = search;
            if (allFoods == null)
            {
                allFoods = new List<ThingDef>();
                foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
                {
                    if (Building_FoodTablecloth.IsValidFood(def))
                    {
                        allFoods.Add(def);
                    }
                }
                allFoods.Sort((a, b) => string.Compare(a.label, b.label, StringComparison.OrdinalIgnoreCase));
            }
            filtered = new List<ThingDef>();
            for (int i = 0; i < allFoods.Count; i++)
            {
                ThingDef def = allFoods[i];
                if (string.IsNullOrEmpty(search)
                    || def.LabelCap.ToString().IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    filtered.Add(def);
                }
            }
        }
    }
}
