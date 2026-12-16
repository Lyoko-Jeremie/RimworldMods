using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace OuterrealmTechRobot
{
    /// <summary>
    /// 人造人女仆“完全重置”工具。
    /// 通过整体重生实现：生成一个全新的标准女仆，只迁移名字、外观和本 Mod 的主从关系；
    /// 备份云序列号由调用方在成功替换后继承，以便延续同一条备份记录。
    /// </summary>
    public static class ArtificialMaidResetUtility
    {
        private const string MaidBackstoryCategory = "ArtificialMaidBackstory";
        private const string MaidTraitPrefix = "ArtificialMaidTrait_";
        private const string AbsoluteLoyaltyTraitName = "ArtificialMaidTrait_AbsoluteLoyalty";

        private sealed class AppearanceData
        {
            public HeadTypeDef headType;
            public BodyTypeDef bodyType;
            public HairDef hairDef;
            public Color hairColor;
            public Color? skinColorOverride;
            public bool hasSkinColorBase;
            public Color skinColorBase;
            public BeardDef beardDef;
            public TattooDef faceTattoo;
            public TattooDef bodyTattoo;

            public static AppearanceData Capture(Pawn pawn)
            {
                AppearanceData data = new AppearanceData();
                if (pawn?.story == null)
                {
                    return data;
                }

                data.headType = pawn.story.headType;
                data.bodyType = pawn.story.bodyType;
                data.hairDef = pawn.story.hairDef;
                data.hairColor = pawn.story.HairColor;
                data.skinColorOverride = pawn.story.skinColorOverride;
                data.skinColorBase = pawn.story.SkinColorBase;
                data.hasSkinColorBase = true;
                if (pawn.style != null)
                {
                    data.beardDef = pawn.style.beardDef;
                    data.faceTattoo = pawn.style.FaceTattoo;
                    data.bodyTattoo = pawn.style.BodyTattoo;
                }

                return data;
            }
        }

        /// <summary>
        /// 检查目标女仆是否可以执行完全重置。
        /// 只有属于玩家、存活且当前位于地图上的女仆可以安全移除并替换。
        /// </summary>
        public static bool CanReset(Pawn oldPawn, Map targetMap, out string reason)
        {
            if (oldPawn == null || oldPawn.def != ArtificialMaidDefOf.ArtificialMaid)
            {
                reason = "ArtificialMaidResetInvalidMaid".Translate();
                return false;
            }

            CompArtificialMaid comp = CompArtificialMaid.GetCompCached(oldPawn);
            if (comp == null || string.IsNullOrEmpty(comp.serialNumber))
            {
                reason = "ArtificialMaidResetInvalidMaid".Translate();
                return false;
            }

            if (oldPawn.Dead || oldPawn.Destroyed || oldPawn.Discarded ||
                oldPawn.Faction != Faction.OfPlayer || !oldPawn.Spawned || oldPawn.MapHeld == null)
            {
                reason = "ArtificialMaidResetUnavailable".Translate();
                return false;
            }

            if (targetMap == null || !Find.Maps.Contains(targetMap))
            {
                reason = "ArtificialMaidResetMapUnavailable".Translate();
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        /// 执行完全重置。成功时返回全新的女仆（尚未继承旧序列号、尚未重新绑定主人），
        /// 旧女仆的装备/背包按确认选择在原位置掉落或销毁。失败时旧女仆保持不变。
        /// </summary>
        internal static bool TryReset(Pawn oldPawn, Map targetMap, IntVec3 position, bool destroyGear,
            out Pawn newPawn, out string reason)
        {
            newPawn = null;
            if (!CanReset(oldPawn, targetMap, out reason))
            {
                return false;
            }

            CompArtificialMaid oldComp = CompArtificialMaid.GetCompCached(oldPawn);
            string serialNumber = oldComp?.serialNumber;
            if (string.IsNullOrEmpty(serialNumber))
            {
                reason = "ArtificialMaidResetInvalidMaid".Translate();
                return false;
            }

            AppearanceData appearance = AppearanceData.Capture(oldPawn);
            Map oldMap = oldPawn.MapHeld;
            IntVec3 oldPosition = oldPawn.PositionHeld;
            ArtificialMaidServitudeManager servitude = ArtificialMaidServitudeManager.Get();
            Pawn master = servitude?.GetMaster(oldPawn);

            Pawn fresh = null;
            try
            {
                // 第一阶段：生成并彻底净化新女仆。此阶段失败时旧女仆完全不受影响。
                fresh = GenerateFreshMaid();
                SanitizeFreshMaid(fresh);

                bool spawned = ArtificialMaidTransferUtility.TrySpawnNear(fresh, targetMap, position, out _);
                if (!spawned || !ArtificialMaidTransferUtility.IsSafelySpawned(fresh, targetMap) ||
                    fresh.def != ArtificialMaidDefOf.ArtificialMaid)
                {
                    throw new InvalidOperationException(
                        "New Artificial Maid failed spawn validation: " +
                        ArtificialMaidTransferUtility.DescribeSpawnState(fresh, targetMap));
                }

                CompArtificialMaid freshComp = CompArtificialMaid.GetCompCached(fresh);
                if (freshComp == null)
                {
                    throw new InvalidOperationException("New Artificial Maid has no CompArtificialMaid.");
                }

                // 生成后由女仆 Comp 补齐全部标准内容（机械师能力、核心基因、MasterProtocol、
                // 恢复 Hediff、肤色、需求、技能与 RJW 器官），此时已生成在地图上，渲染器可用。
                freshComp.FullRepair();
                ApplyNameAndAppearance(fresh, oldPawn, appearance);
                fresh.Drawer?.renderer?.SetAllGraphicsDirty();

                // 提交前再次确认旧女仆仍可安全移除。
                if (!CanReset(oldPawn, targetMap, out reason))
                {
                    throw new InvalidOperationException(reason ?? "Old Artificial Maid is no longer resettable.");
                }

                // 第二阶段：移除旧女仆并交付新女仆。
                RemoveOldMaid(oldPawn, oldMap, oldPosition, destroyGear);
                freshComp.serialNumber = serialNumber;

                if (servitude != null && master != null && !master.Destroyed && !master.Discarded)
                {
                    servitude.TryBind(master, fresh);
                }

                newPawn = fresh;
                reason = null;
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("[OuterrealmTechRobot] Failed to fully reset Artificial Maid. old=" +
                          oldPawn.ToStringSafe() + "\n" + ex);

                // 若新女仆尚未进入交付状态，且旧女仆仍存在，则清理新女仆，保持旧女仆不变。
                if (fresh != null && !ReferenceEquals(fresh, newPawn))
                {
                    bool oldStillAlive = oldPawn != null && !oldPawn.Destroyed && !oldPawn.Discarded;
                    if (oldStillAlive)
                    {
                        DiscardPawnSafely(fresh);
                    }
                    else if (fresh.Spawned && !fresh.Destroyed && !fresh.Discarded)
                    {
                        // 旧女仆已经移除而后续步骤失败：尽量交付已经生成好的新女仆，避免两者皆失。
                        try
                        {
                            CompArtificialMaid comp = CompArtificialMaid.GetCompCached(fresh);
                            if (comp != null)
                            {
                                comp.serialNumber = serialNumber;
                            }

                            if (servitude != null && master != null && !master.Destroyed && !master.Discarded)
                            {
                                servitude.TryBind(master, fresh);
                            }

                            newPawn = fresh;
                            reason = null;
                            return true;
                        }
                        catch (Exception recoverEx)
                        {
                            Log.Error("[OuterrealmTechRobot] Failed to finalize reset Artificial Maid after partial failure:\n" +
                                      recoverEx);
                        }
                    }
                }

                reason = "ArtificialMaidResetFailed".Translate(ex.Message);
                return false;
            }
        }

        private static Pawn GenerateFreshMaid()
        {
            PawnKindDef kind = PawnKindDef.Named("ArtificialMaidKind");
            if (kind == null)
            {
                throw new InvalidOperationException("PawnKindDef ArtificialMaidKind not found.");
            }

            List<TraitDef> prohibitedTraits = new List<TraitDef>();
            foreach (TraitDef traitDef in DefDatabase<TraitDef>.AllDefs)
            {
                if (traitDef?.defName == null || !traitDef.defName.StartsWith(MaidTraitPrefix))
                {
                    if (traitDef != null)
                    {
                        prohibitedTraits.Add(traitDef);
                    }
                }
            }

            // 与制造配方保持同一生成标准，并额外关闭装备、文化与头衔生成，
            // 避免其他 Mod 或 DLC 在生成阶段向新女仆身上附加内容。
            PawnGenerationRequest request = new PawnGenerationRequest(
                kind,
                Faction.OfPlayer,
                PawnGenerationContext.NonPlayer,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                mustBeCapableOfViolence: false,
                colonistRelationChanceFactor: 1f,
                forceAddFreeWarmLayerIfNeeded: false,
                allowGay: false,
                allowPregnant: false,
                allowFood: false,
                allowAddictions: false,
                inhabitant: false,
                certainlyBeenInCryptosleep: false,
                forceRedressWorldPawnIfFormerColonist: false,
                worldPawnFactionDoesntMatter: false,
                biocodeWeaponChance: 0f,
                biocodeApparelChance: 0f,
                extraPawnForExtraRelationChance: null,
                relationWithExtraPawnChanceFactor: 1f,
                validatorPreGear: null,
                validatorPostGear: null,
                forcedTraits: null,
                prohibitedTraits: prohibitedTraits,
                minChanceToRedressWorldPawn: null,
                fixedBiologicalAge: null,
                fixedChronologicalAge: null,
                fixedGender: Gender.Female,
                forceNoIdeo: true,
                forbidAnyTitle: true);

            Pawn pawn = PawnGenerator.GeneratePawn(request);
            if (pawn == null)
            {
                throw new InvalidOperationException("PawnGenerator returned null for Artificial Maid reset.");
            }

            return pawn;
        }

        /// <summary>
        /// 清除新女仆生成过程中由其他 Mod 或 DLC 带入的内容，并重建本 Mod 的标准内容。
        /// </summary>
        private static void SanitizeFreshMaid(Pawn pawn)
        {
            if (pawn.def != ArtificialMaidDefOf.ArtificialMaid)
            {
                throw new InvalidOperationException("Generated pawn is not an Artificial Maid.");
            }

            if (pawn.Faction != Faction.OfPlayer)
            {
                pawn.SetFaction(Faction.OfPlayer);
            }

            // 按女仆定义白名单保留标准制造流程生成的标准装备，清除外部 Mod 注入的额外装备、
            // 背包与携带物。
            SanitizeFreshGear(pawn);

            // 先清空全部基因，再只保留本 Mod 的标准异种类型与核心基因。
            if (ModsConfig.BiotechActive && pawn.genes != null)
            {
                List<Gene> genes = new List<Gene>(pawn.genes.GenesListForReading);
                for (int i = genes.Count - 1; i >= 0; i--)
                {
                    if (genes[i] != null)
                    {
                        pawn.genes.RemoveGene(genes[i]);
                    }
                }

                XenotypeDef xenotype = ArtificialMaidDefOf.ArtificialMaidXenotype;
                if (xenotype != null)
                {
                    pawn.genes.SetXenotype(xenotype);
                }

                GeneDef coreGene = ArtificialMaidDefOf.ArtificialMaid_Core;
                if (coreGene != null && !pawn.genes.HasActiveGene(coreGene))
                {
                    pawn.genes.AddGene(coreGene, false);
                }
            }

            // 完全清空健康状态，伤疤、植入物、成瘾、疾病和外部 Hediff 一并清除；
            // 之后由 FullRepair 按本 Mod 标准重新补机械师植入物、恢复效果与 RJW 器官。
            pawn.health?.Reset();

            // 所有特质全部移除后重建：绝对忠诚、情感同步、主人协议以及 3 个随机装饰特质。
            RebuildTraits(pawn);

            // 强制使用本 Mod 的童年/成年背景。
            EnsureMaidBackstory(pawn);

            // 清除全部人际关系、文化、皇室头衔和心情记忆。
            pawn.relations?.ClearAllRelations();
            if (ModsConfig.IdeologyActive && pawn.ideo != null && pawn.ideo.Ideo != null)
            {
                pawn.ideo.SetIdeo(null);
            }

            ClearRoyalTitles(pawn);
            ClearMoodMemories(pawn);

            // 清除能力（来自基因、健康、装备、头衔、文化或外部 Mod 的能力）。
            ClearAbilities(pawn);

            if (pawn.needs != null)
            {
                pawn.needs.AddOrRemoveNeedsAsAppropriate();
            }

            if (pawn.skills?.skills != null)
            {
                foreach (SkillRecord skill in pawn.skills.skills)
                {
                    skill.Level = 99;
                    skill.passion = Passion.Major;
                }
            }
        }

        private static void RebuildTraits(Pawn pawn)
        {
            TraitSet traits = pawn.story?.traits;
            if (traits == null)
            {
                return;
            }

            for (int i = traits.allTraits.Count - 1; i >= 0; i--)
            {
                traits.RemoveTrait(traits.allTraits[i]);
            }

            AddTraitIfMissing(traits, DefDatabase<TraitDef>.GetNamed(AbsoluteLoyaltyTraitName, false));
            AddTraitIfMissing(traits, ArtificialMaidDefOf.ArtificialMaidTrait_EmotionalSynchrony);
            AddTraitIfMissing(traits, ArtificialMaidDefOf.ArtificialMaidTrait_MasterProtocol);

            // 复用制造配方的装饰性特质池，保持与制造出来的新女仆一致。
            List<TraitDef> randomPool = new List<TraitDef>();
            foreach (TraitDef traitDef in DefDatabase<TraitDef>.AllDefs)
            {
                if (traitDef?.defName != null && traitDef.defName.StartsWith(MaidTraitPrefix) &&
                    traitDef.defName != AbsoluteLoyaltyTraitName &&
                    traitDef.defName != "ArtificialMaidTrait_EmotionalSynchrony" &&
                    traitDef.defName != "ArtificialMaidTrait_MasterProtocol" &&
                    traitDef.defName != "ArtificialMaidTrait_Subdued")
                {
                    randomPool.Add(traitDef);
                }
            }

            const int RandomTraitCount = 3;
            int granted = 0;
            while (granted < RandomTraitCount && randomPool.Count > 0)
            {
                TraitDef traitDef = randomPool.RandomElement();
                randomPool.Remove(traitDef);
                if (!traits.HasTrait(traitDef))
                {
                    traits.GainTrait(new Trait(traitDef));
                    granted++;
                }
            }
        }

        private static void AddTraitIfMissing(TraitSet traits, TraitDef traitDef)
        {
            if (traitDef != null && !traits.HasTrait(traitDef))
            {
                traits.GainTrait(new Trait(traitDef));
            }
        }

        private static void EnsureMaidBackstory(Pawn pawn)
        {
            if (pawn.story == null)
            {
                return;
            }

            if (!HasMaidBackstoryCategory(pawn.story.Childhood))
            {
                BackstoryDef childhood = ArtificialMaidMod.MaidChildhood ?? FindMaidBackstory(BackstorySlot.Childhood);
                if (childhood != null)
                {
                    pawn.story.Childhood = childhood;
                }
            }

            if (!HasMaidBackstoryCategory(pawn.story.Adulthood))
            {
                BackstoryDef adulthood = ArtificialMaidMod.MaidAdulthood ?? FindMaidBackstory(BackstorySlot.Adulthood);
                if (adulthood != null)
                {
                    pawn.story.Adulthood = adulthood;
                }
            }
        }

        private static bool HasMaidBackstoryCategory(BackstoryDef backstory)
        {
            if (backstory?.spawnCategories == null)
            {
                return false;
            }

            for (int i = 0; i < backstory.spawnCategories.Count; i++)
            {
                if (backstory.spawnCategories[i] == MaidBackstoryCategory)
                {
                    return true;
                }
            }

            return false;
        }

        private static BackstoryDef FindMaidBackstory(BackstorySlot slot)
        {
            foreach (BackstoryDef backstory in DefDatabase<BackstoryDef>.AllDefs)
            {
                if (backstory != null && backstory.slot == slot && HasMaidBackstoryCategory(backstory))
                {
                    return backstory;
                }
            }

            return null;
        }

        private static void ClearRoyalTitles(Pawn pawn)
        {
            if (pawn.royalty == null)
            {
                return;
            }

            List<RoyalTitle> titles = new List<RoyalTitle>(pawn.royalty.AllTitlesForReading);
            for (int i = 0; i < titles.Count; i++)
            {
                RoyalTitle title = titles[i];
                if (title?.faction != null)
                {
                    pawn.royalty.SetTitle(title.faction, null, false, false, false);
                }
            }
        }

        private static void ClearMoodMemories(Pawn pawn)
        {
            if (pawn.needs?.mood?.thoughts?.memories == null)
            {
                return;
            }

            var memories = pawn.needs.mood.thoughts.memories.Memories;
            for (int i = memories.Count - 1; i >= 0; i--)
            {
                pawn.needs.mood.thoughts.memories.RemoveMemory(memories[i]);
            }
        }

        private static void ClearAbilities(Pawn pawn)
        {
            if (pawn.abilities?.abilities == null)
            {
                return;
            }

            pawn.abilities.abilities.Clear();
            pawn.abilities.Notify_TemporaryAbilitiesChanged();
        }

        private static void SanitizeFreshGear(Pawn pawn)
        {
            pawn.carryTracker?.DestroyCarriedThing();
            pawn.inventory?.GetDirectlyHeldThings()?.ClearAndDestroyContents();

            PawnKindDef kind = pawn.kindDef;

            // 穿戴物只保留女仆 PawnKindDef 要求或允许标签范围内的标准衣物。
            Pawn_ApparelTracker apparelTracker = pawn.apparel;
            if (apparelTracker != null)
            {
                List<Apparel> worn = new List<Apparel>(apparelTracker.WornApparel);
                for (int i = worn.Count - 1; i >= 0; i--)
                {
                    Apparel item = worn[i];
                    if (item == null || IsStandardMaidApparel(kind, item.def))
                    {
                        continue;
                    }

                    apparelTracker.Remove(item);
                    item.Destroy(DestroyMode.Vanish);
                }
            }

            // 装备只保留由女仆 weaponTags 生成的主武器，其他额外装备一律清除。
            Pawn_EquipmentTracker equipmentTracker = pawn.equipment;
            if (equipmentTracker != null)
            {
                List<ThingWithComps> equipment = new List<ThingWithComps>(
                    equipmentTracker.AllEquipmentListForReading);
                for (int i = equipment.Count - 1; i >= 0; i--)
                {
                    ThingWithComps item = equipment[i];
                    if (item == null)
                    {
                        continue;
                    }

                    bool keep = item == equipmentTracker.Primary && IsStandardMaidWeapon(kind, item.def);
                    if (!keep)
                    {
                        equipmentTracker.Remove(item);
                        item.Destroy(DestroyMode.Vanish);
                    }
                }
            }
        }

        private static bool IsStandardMaidApparel(PawnKindDef kind, ThingDef def)
        {
            if (kind == null || def == null)
            {
                return false;
            }

            if (kind.apparelRequired != null && kind.apparelRequired.Contains(def))
            {
                return true;
            }

            if (def.apparel?.tags == null)
            {
                return false;
            }

            for (int i = 0; i < def.apparel.tags.Count; i++)
            {
                string tag = def.apparel.tags[i];
                if (kind.apparelDisallowTags != null && kind.apparelDisallowTags.Contains(tag))
                {
                    return false;
                }
            }

            if (kind.apparelTags == null)
            {
                return false;
            }

            for (int i = 0; i < def.apparel.tags.Count; i++)
            {
                if (kind.apparelTags.Contains(def.apparel.tags[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsStandardMaidWeapon(PawnKindDef kind, ThingDef def)
        {
            if (kind == null || def?.weaponTags == null || kind.weaponTags == null)
            {
                return false;
            }

            for (int i = 0; i < def.weaponTags.Count; i++)
            {
                if (kind.weaponTags.Contains(def.weaponTags[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static void ApplyNameAndAppearance(Pawn fresh, Pawn oldPawn, AppearanceData appearance)
        {
            if (fresh == null || oldPawn == null)
            {
                return;
            }

            // 名字只迁移引用，旧女仆随后会被彻底移除。
            fresh.Name = oldPawn.Name;

            if (fresh.story == null || appearance == null)
            {
                return;
            }

            if (appearance.headType != null) fresh.story.headType = appearance.headType;
            if (appearance.bodyType != null) fresh.story.bodyType = appearance.bodyType;
            if (appearance.hairDef != null) fresh.story.hairDef = appearance.hairDef;

            // HairColor 赋值可能受基因影响而改动肤色，因此先写头发颜色再写肤色。
            fresh.story.HairColor = appearance.hairColor;
            fresh.story.skinColorOverride = appearance.skinColorOverride;
            if (appearance.hasSkinColorBase)
            {
                fresh.story.SkinColorBase = appearance.skinColorBase;
            }

            if (fresh.style != null)
            {
                if (appearance.beardDef != null)
                {
                    fresh.style.beardDef = appearance.beardDef;
                }

                if (ModsConfig.IdeologyActive)
                {
                    if (appearance.faceTattoo != null) fresh.style.FaceTattoo = appearance.faceTattoo;
                    if (appearance.bodyTattoo != null) fresh.style.BodyTattoo = appearance.bodyTattoo;
                }
            }
        }

        private static void RemoveOldMaid(Pawn oldPawn, Map oldMap, IntVec3 oldPosition, bool destroyGear)
        {
            // 携带物始终尽量放回旧位置，避免玩家或随身物品被一并销毁。
            DropCarriedThing(oldPawn, oldPosition);

            if (destroyGear)
            {
                DestroyOldGear(oldPawn);
            }
            else
            {
                DropOldGear(oldPawn, oldPosition);
            }

            ArtificialMaidServitudeManager servitude = ArtificialMaidServitudeManager.Get();
            servitude?.Unbind(oldPawn);

            GameComponent_ArtificialMaidAuraManager aura = GameComponent_ArtificialMaidAuraManager.Get();
            if (aura != null && aura.IsMarked(oldPawn))
            {
                aura.Unmark(oldPawn);
            }

            if (oldMap != null)
            {
                ArtificialMaidMapComponent.Get(oldMap)?.UnregisterMaid(oldPawn);
            }

            if (oldPawn.Spawned)
            {
                oldPawn.DeSpawnOrDeselect();
            }

            // 与制造失败时的清理方式一致：让旧 Pawn 彻底离开对象树并进入丢弃流程，
            // 不在 WorldPawns 或地图上留下同序列号的旧对象。
            if (Find.WorldPawns.Contains(oldPawn))
            {
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(oldPawn);
            }
            else if (!oldPawn.Discarded && oldPawn.ParentHolder == null)
            {
                Find.WorldPawns.PassToWorld(oldPawn, PawnDiscardDecideMode.Discard);
            }
        }

        private static void DropCarriedThing(Pawn pawn, IntVec3 dropCell)
        {
            Pawn_CarryTracker carryTracker = pawn.carryTracker;
            if (carryTracker == null || carryTracker.CarriedThing == null)
            {
                return;
            }

            if (!carryTracker.TryDropCarriedThing(dropCell, ThingPlaceMode.Near, out Thing _))
            {
                Log.Warning("[OuterrealmTechRobot] Failed to drop carried thing while resetting Artificial Maid. pawn=" +
                            pawn.ToStringSafe() + ", carried=" + carryTracker.CarriedThing.ToStringSafe());
            }
        }

        private static void DropOldGear(Pawn pawn, IntVec3 oldPosition)
        {
            pawn.equipment?.DropAllEquipment(oldPosition, forbid: true);
            pawn.apparel?.DropAll(oldPosition, forbid: true, dropLocked: true);
            pawn.inventory?.DropAllNearPawn(oldPosition, forbid: true);
        }

        private static void DestroyOldGear(Pawn pawn)
        {
            pawn.equipment?.DestroyAllEquipment();
            pawn.apparel?.DestroyAll(DestroyMode.Vanish);
            pawn.inventory?.GetDirectlyHeldThings()?.ClearAndDestroyContents();
        }

        private static void DiscardPawnSafely(Pawn pawn)
        {
            if (pawn == null)
            {
                return;
            }

            try
            {
                if (pawn.Spawned)
                {
                    pawn.DeSpawnOrDeselect();
                }

                if (Find.WorldPawns.Contains(pawn))
                {
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                }
                else if (!pawn.Discarded && pawn.ParentHolder == null)
                {
                    Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[OuterrealmTechRobot] Failed to discard failed reset Artificial Maid:\n" + ex);
            }
        }
    }
}
