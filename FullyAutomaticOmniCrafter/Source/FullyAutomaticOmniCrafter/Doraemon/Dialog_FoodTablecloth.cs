using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace OuterrealmTech_Doraemon
{
    /// <summary>
    /// 美食桌布的食物配置窗口：左栏分类树、中栏当前分类下的食品列表（带搜索）、
    /// 右栏已填槽位（数量 = 建筑占用格数，逐格独立设定）。
    /// </summary>
    public class Dialog_FoodTablecloth : Window
    {
        private const float RowHeight = 34f;
        private const float IconSize = 30f;
        private const float InfoButtonSize = 24f;
        private const float LeftWidth = 170f;
        private const float RightWidth = 220f;
        private const float Gap = 8f;

        private readonly Building_FoodTablecloth building;

        private Vector2 leftScroll;
        private Vector2 midScroll;
        private Vector2 rightScroll;
        private string search = string.Empty;
        private string lastSearch;
        private ThingCategoryDef selectedCategory;
        private ThingCategoryDef lastSelectedCategory;
        // 是否同时列出选中分类下所有子类中的物品；关闭时只列直接属于该分类的物品。
        private bool showSubcategoryItems = true;
        private bool lastShowSubcategoryItems;
        private readonly HashSet<ThingCategoryDef> expanded = new HashSet<ThingCategoryDef>();
        private List<ThingDef> filtered;
        private List<IntVec3> orderedCells;

        private static List<ThingDef> allFoods;
        private static Dictionary<ThingCategoryDef, bool> categoryHasFood;

        public Dialog_FoodTablecloth(Building_FoodTablecloth building)
        {
            this.building = building;
            doCloseX = true;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = true;
            expanded.Add(ThingCategoryDefOf.Foods);
        }

        public override Vector2 InitialSize => new Vector2(980f, 660f);

        public override void DoWindowContents(Rect inRect)
        {
            Widgets.Label(new Rect(0f, 0f, inRect.width, 24f), "FoodTablecloth_SelectFood".Translate());

            float top = 32f;
            float height = inRect.height - top;
            Rect leftRect = new Rect(0f, top, LeftWidth, height);
            Rect midRect = new Rect(LeftWidth + Gap, top, inRect.width - LeftWidth - RightWidth - Gap * 2f, height);
            Rect rightRect = new Rect(inRect.width - RightWidth, top, RightWidth, height);

            DrawLeft(leftRect);
            DrawMiddle(midRect);
            DrawRight(rightRect);
        }

        // ── 左栏：分类树 ──────────────────────────────────────────────────

        private void DrawLeft(Rect rect)
        {
            // 分类栏正上方：是否同时显示子类物品的开关按钮。
            Rect toggleRect = new Rect(rect.x, rect.y, rect.width, 28f);
            string toggleLabel = (showSubcategoryItems
                ? "FoodTablecloth_ShowSubcategoriesOn"
                : "FoodTablecloth_ShowSubcategoriesOff").Translate();
            if (Widgets.ButtonText(toggleRect, toggleLabel))
            {
                showSubcategoryItems = !showSubcategoryItems;
                RebuildFiltered();
            }
            TooltipHandler.TipRegion(toggleRect, "FoodTablecloth_ShowSubcategoriesDesc".Translate());

            Widgets.Label(new Rect(rect.x, rect.y + 32f, rect.width, 24f), "FoodTablecloth_Categories".Translate());

            Rect allRect = new Rect(rect.x, rect.y + 60f, rect.width, 24f);
            if (Widgets.ButtonText(allRect, "FoodTablecloth_AllFoods".Translate()))
            {
                selectedCategory = null;
                RebuildFiltered();
            }

            Rect view = new Rect(rect.x, rect.y + 88f, rect.width, rect.height - 88f);
            float contentHeight = Mathf.Max(view.height, CalcTreeHeight(ThingCategoryDefOf.Foods));
            Rect content = new Rect(0f, 0f, view.width - 16f, contentHeight);
            Widgets.BeginScrollView(view, ref leftScroll, content);
            float y = 0f;
            DrawCategoryNode(ThingCategoryDefOf.Foods, 0, content.width, ref y);
            Widgets.EndScrollView();
        }

        private void DrawCategoryNode(ThingCategoryDef cat, int depth, float width, ref float y)
        {
            if (!CategoryHasFood(cat))
            {
                return;
            }
            float indent = depth * 14f;
            Rect arrowRect = new Rect(indent, y, 20f, 24f);
            Rect labelRect = new Rect(indent + 22f, y, width - indent - 22f, 24f);
            bool open = expanded.Contains(cat);
            if (Widgets.ButtonText(arrowRect, open ? "-" : "+"))
            {
                if (open)
                {
                    expanded.Remove(cat);
                }
                else
                {
                    expanded.Add(cat);
                }
            }
            if (selectedCategory == cat)
            {
                Widgets.DrawBoxSolid(labelRect, new Color(0.3f, 0.3f, 0.3f, 0.35f));
            }
            if (Widgets.ButtonInvisible(labelRect))
            {
                selectedCategory = cat;
                RebuildFiltered();
            }
            Widgets.Label(labelRect, cat.LabelCap);
            y += 26f;
            if (!open)
            {
                return;
            }
            for (int i = 0; i < cat.childCategories.Count; i++)
            {
                DrawCategoryNode(cat.childCategories[i], depth + 1, width, ref y);
            }
        }

        private float CalcTreeHeight(ThingCategoryDef cat)
        {
            if (!CategoryHasFood(cat))
            {
                return 0f;
            }
            float height = 26f;
            if (expanded.Contains(cat))
            {
                for (int i = 0; i < cat.childCategories.Count; i++)
                {
                    height += CalcTreeHeight(cat.childCategories[i]);
                }
            }
            return height;
        }

        private static bool CategoryHasFood(ThingCategoryDef cat)
        {
            if (categoryHasFood == null)
            {
                categoryHasFood = new Dictionary<ThingCategoryDef, bool>();
            }
            if (categoryHasFood.TryGetValue(cat, out bool cached))
            {
                return cached;
            }
            bool result = false;
            for (int i = 0; i < cat.childThingDefs.Count; i++)
            {
                if (Building_FoodTablecloth.IsValidFood(cat.childThingDefs[i]))
                {
                    result = true;
                    break;
                }
            }
            if (!result)
            {
                for (int i = 0; i < cat.childCategories.Count; i++)
                {
                    if (CategoryHasFood(cat.childCategories[i]))
                    {
                        result = true;
                        break;
                    }
                }
            }
            categoryHasFood[cat] = result;
            return result;
        }

        // ── 中栏：搜索 + 食品列表 ────────────────────────────────────────

        private void DrawMiddle(Rect rect)
        {
            string newSearch = Widgets.TextField(new Rect(rect.x, rect.y, rect.width, 28f), search);
            if (newSearch != search)
            {
                search = newSearch;
                RebuildFiltered();
            }

            Rect listRect = new Rect(rect.x, rect.y + 34f, rect.width, rect.height - 34f);
            EnsureFiltered();
            EnsureOrdered();
            int filled = CountFilled();
            bool full = filled >= building.Capacity;
            float contentHeight = Mathf.Max(listRect.height, filtered.Count * RowHeight);
            Rect content = new Rect(0f, 0f, listRect.width - 16f, contentHeight);
            Widgets.BeginScrollView(listRect, ref midScroll, content);

            float y = 0f;
            for (int i = 0; i < filtered.Count; i++)
            {
                ThingDef def = filtered[i];
                Rect row = new Rect(0f, y, content.width, RowHeight - 2f);
                // 行末尾保留原版 i 信息按钮的位置；点击添加区域不覆盖按钮，避免误触添加。
                Rect infoRect = new Rect(
                    row.xMax - InfoButtonSize,
                    row.y + (row.height - InfoButtonSize) * 0.5f,
                    InfoButtonSize,
                    InfoButtonSize);
                Rect clickRect = new Rect(row.x, row.y, row.width - InfoButtonSize, row.height);
                if (full)
                {
                    Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.06f));
                }
                // 鼠标悬停显示物品介绍（i 按钮自带原版 DefInfoTip，故不包含该区域）。
                TooltipHandler.TipRegion(clickRect, def.DescriptionDetailed);
                if (Widgets.ButtonInvisible(clickRect))
                {
                    if (building.AddFood(def))
                    {
                        RebuildOrdered();
                    }
                    else
                    {
                        Messages.Message("FoodTablecloth_Full".Translate(), MessageTypeDefOf.RejectInput, false);
                    }
                }
                Widgets.ThingIcon(new Rect(row.x + 2f, row.y + 1f, IconSize, IconSize), def);
                Widgets.Label(
                    new Rect(row.x + 38f, row.y + 6f, row.width - 38f - InfoButtonSize - 4f, 24f),
                    def.LabelCap);
                Widgets.InfoCardButton(infoRect, def);
                y += RowHeight;
            }

            Widgets.EndScrollView();
        }

        private void EnsureFiltered()
        {
            if (filtered != null
                && lastSearch == search
                && lastSelectedCategory == selectedCategory
                && lastShowSubcategoryItems == showSubcategoryItems)
            {
                return;
            }
            RebuildFiltered();
        }

        private void RebuildFiltered()
        {
            lastSearch = search;
            lastSelectedCategory = selectedCategory;
            lastShowSubcategoryItems = showSubcategoryItems;
            EnsureAllFoods();
            filtered = new List<ThingDef>();
            for (int i = 0; i < allFoods.Count; i++)
            {
                ThingDef def = allFoods[i];
                if (!InSelectedCategory(def))
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(search)
                    && def.LabelCap.ToString().IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                filtered.Add(def);
            }
        }

        private bool InSelectedCategory(ThingDef def)
        {
            if (selectedCategory == null)
            {
                return def.IsWithinCategory(ThingCategoryDefOf.Foods);
            }
            if (!showSubcategoryItems)
            {
                // 关闭“同时显示子类物品”：只列出直接挂在当前分类下的物品。
                List<ThingDef> direct = selectedCategory.childThingDefs;
                for (int i = 0; i < direct.Count; i++)
                {
                    if (direct[i] == def)
                    {
                        return true;
                    }
                }
                return false;
            }
            // 开启时自行递归遍历子树，不依赖原版 allChildThingDefsCached（仅解析期构建，可能不完整）。
            return InCategorySubtree(selectedCategory, def);
        }

        /// <summary>def 是否直接挂在 cat 或其任意后代分类下。</summary>
        private static bool InCategorySubtree(ThingCategoryDef cat, ThingDef def)
        {
            List<ThingDef> direct = cat.childThingDefs;
            for (int i = 0; i < direct.Count; i++)
            {
                if (direct[i] == def)
                {
                    return true;
                }
            }
            List<ThingCategoryDef> children = cat.childCategories;
            for (int i = 0; i < children.Count; i++)
            {
                if (InCategorySubtree(children[i], def))
                {
                    return true;
                }
            }
            return false;
        }

        private static void EnsureAllFoods()
        {
            if (allFoods != null)
            {
                return;
            }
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

        // ── 右栏：已填槽位 ────────────────────────────────────────────────

        private void DrawRight(Rect rect)
        {
            EnsureOrdered();
            int filled = CountFilled();
            Widgets.Label(
                new Rect(rect.x, rect.y, rect.width, 24f),
                "FoodTablecloth_Filled".Translate(filled, building.Capacity));

            Rect listRect = new Rect(rect.x, rect.y + 28f, rect.width, rect.height - 28f);
            float contentHeight = Mathf.Max(listRect.height, filled * RowHeight);
            Rect content = new Rect(0f, 0f, listRect.width - 16f, contentHeight);
            Widgets.BeginScrollView(listRect, ref rightScroll, content);

            if (filled == 0)
            {
                Widgets.Label(new Rect(0f, 0f, content.width, 40f), "FoodTablecloth_EmptyHint".Translate());
            }

            float y = 0f;
            int index = 0;
            bool removed = false;
            for (int i = 0; i < orderedCells.Count; i++)
            {
                IntVec3 cell = orderedCells[i];
                ThingDef def = building.FoodDefAt(cell);
                if (def == null)
                {
                    continue;
                }
                index++;
                Rect row = new Rect(0f, y, content.width, RowHeight - 2f);
                Rect removeRect = new Rect(row.xMax - 30f, row.y + 4f, 26f, 24f);
                Widgets.ThingIcon(new Rect(row.x + 2f, row.y + 1f, IconSize, IconSize), def);
                Widgets.Label(new Rect(row.x + 38f, row.y + 6f, row.width - 76f, 24f), index + ". " + def.LabelCap);
                if (Widgets.ButtonText(removeRect, "X"))
                {
                    building.RemoveAt(cell);
                    removed = true;
                }
                y += RowHeight;
            }

            Widgets.EndScrollView();
            if (removed)
            {
                RebuildOrdered();
            }
        }

        private void EnsureOrdered()
        {
            if (orderedCells == null)
            {
                orderedCells = building.GetOrderedCells();
            }
        }

        private void RebuildOrdered()
        {
            orderedCells = building.GetOrderedCells();
        }

        private int CountFilled()
        {
            EnsureOrdered();
            int count = 0;
            for (int i = 0; i < orderedCells.Count; i++)
            {
                if (building.FoodDefAt(orderedCells[i]) != null)
                {
                    count++;
                }
            }
            return count;
        }
    }
}
