using System.Collections.Generic;
using RimWorld;
using Verse;

namespace FullyAutomaticOmniCrafter
{
    /// <summary>
    /// 超人专用动态补偿思绪的判定器。
    /// 是否拥有该思绪由 Def 的 requiredHediffs 控制；只要获得了该思绪，就永远处于激活状态。
    /// </summary>
    public class ThoughtWorker_SuperManMoodCompensation : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn p)
        {
            return ThoughtState.ActiveAtStage(0);
        }
    }

    /// <summary>
    /// 超人专用动态补偿思绪。
    /// 每 RareTick（250 tick）重算一次：n = -Σ min(0, MoodOffset)。
    /// 只统计其它思绪中“计算结果为负”的项；正值、零值和自身都不参与。
    /// </summary>
    public class Thought_SuperManMoodCompensation : Thought_Situational
    {
        // 复用实例列表，避免每次重算分配内存。
        // 不要使用 ThoughtHandler 的静态临时列表：MoodOffsetOfGroup 正在使用它。
        private readonly List<Thought> tmpSituationalThoughts = new List<Thought>();

        // 缓存键为 TicksGame / GenTicks.TickRareInterval。
        // 初始值用 int.MinValue，保证读档后第一次 MoodOffset 调用一定会重算。
        private int cachedRareTick = int.MinValue;
        private float cachedMoodOffset;

        public override float MoodOffset()
        {
            // 远行队、特殊状态或初始化阶段可能没有 mood；此时不提供补偿，避免空引用。
            if (pawn?.needs?.mood?.thoughts == null || Find.TickManager == null)
                return 0f;

            int rareTick = Find.TickManager.TicksGame / GenTicks.TickRareInterval;
            if (rareTick != cachedRareTick)
            {
                cachedRareTick = rareTick;
                cachedMoodOffset = CalculateCompensation();
            }

            return cachedMoodOffset;
        }

        /// <summary>
        /// 计算当前所有负面思绪的负值之和，并取相反数。
        /// 直接遍历记忆思绪，避免 GetAllMoodThoughts 对每条记忆先做一次非零过滤调用、
        /// 这里再调用一次 MoodOffset 的重复计算；情境思绪仍走原版 AppendMoodThoughts。
        /// </summary>
        private float CalculateCompensation()
        {
            ThoughtHandler thoughts = pawn.needs.mood.thoughts;
            float negativeSum = 0f;

            // 记忆思绪：只累计负值。GetAllMoodThoughts 会过滤掉 MoodOffset == 0 的记忆，
            // 而这里只关心负值，所以直接遍历并判断 < 0 即可，结果等价且每个记忆只调用一次 MoodOffset。
            List<Thought_Memory> memories = thoughts.memories.Memories;
            for (int i = 0; i < memories.Count; i++)
            {
                float offset = memories[i].MoodOffset();
                if (offset < 0f)
                    negativeSum += offset;
            }

            // 情境思绪：AppendMoodThoughts 只加入 Active 的项，且不会调用它们的 MoodOffset，
            // 因此在这里调用不会递归；列表会包含自己，必须跳过。
            tmpSituationalThoughts.Clear();
            thoughts.situational.AppendMoodThoughts(tmpSituationalThoughts);
            for (int i = 0; i < tmpSituationalThoughts.Count; i++)
            {
                Thought thought = tmpSituationalThoughts[i];
                if (thought == this || thought.def == def)
                    continue;

                float offset = thought.MoodOffset();
                if (offset < 0f)
                    negativeSum += offset;
            }

            // negativeSum <= 0，因此返回值恒 >= 0；没有负面思绪时返回 0。
            return -negativeSum;
        }
    }
}
