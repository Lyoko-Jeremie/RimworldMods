# 万能重生平台：排除工作代理与人造人女仆

## 背景

万能重生平台（`CompOmniResurrector` + `Dialog_OmniResurrector`）会把 `Find.WorldPawns.AllPawnsDead` 中的全部已死 Pawn 列为可复活目标。两类 Pawn 不应进入这个列表：

1. **工作代理 / 工作判官**（`FAOC_OmniWorkProxy` / `FAOC_OmniJudge`）：项目不变量要求"地图上任何 `IsProxy` 都必须属于工作站池"。复活会产生未登记、镜像不一致的代理实体，随后被 60 tick 扫描判定为非法并销毁；代理的 `Faction` 可能是玩家派系，因此会出现在默认勾选的"玩家派系"列表里。
2. **人造人女仆**（外部 mod `OuterrealmTechRobot`）：设定为永不死亡、死亡后由 `CompArtificialMaid` 的恢复/备份体系自行修复；平台强行 `ResurrectionUtility.TryResurrect` 会与其 `serialNumber / isDuplicate / originSerialNumber` 状态机竞争。

用户口径：工作代理与判官在所有入口都不显示；人造人女仆仍显示，但单独提示"由其他来源管理"且不可操作；旧档已登记项自动清理；界面加排除说明行。

## 判定规则

新增 `OmniResurrectorExclusion`（位于 `Source/FullyAutomaticOmniCrafter/CompOmniResurrector.cs`，不新增文件）：

| 方法 | 语义 |
| --- | --- |
| `IsFullyExcluded(pawn)` | 工作代理或工作判官：任何入口都不显示、不处理 |
| `IsArtificialMaid(pawn)` | 人造人女仆：仍显示，但不可登记、不可复活 |
| `IsNotResurrectable(pawn)` | 上面两类之一，用于复活/登记接口的硬性拒绝 |

女仆判定不做程序集或类型引用：

```csharp
maidRace = DefDatabase<ThingDef>.GetNamedSilentFail("ArtificialMaid");
maidKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("ArtificialMaidKind");
```

惰性解析一次后只做 def 引用比较（O(1)、无反射、无字符串比较）。因此 `OuterrealmTechRobot` 不存在、未启用或缺少 HAR 时判据自动失效，不产生硬依赖。解析失败（Def 库尚未初始化）时不置"已解析"标记，下次调用重试。

## 改动点

| 位置 | 改动 |
| --- | --- |
| `CompOmniResurrector.TryResurrectNow` | 入口最前 `IsNotResurrectable` 拒绝（未扣电） |
| `Dialog_OmniResurrector.UpdateCache` | `IsFullyExcluded` 直接不进入列表；女仆保留 |
| `Dialog_OmniResurrector.DoWindowContents` | 筛选区下方新增排除范围说明行（Tiny） |
| `Dialog_OmniResurrector.DrawRow` | 女仆行：信息行追加"由其他来源管理"，登记/复活按钮禁用并带 tooltip |
| `Patch_OmniResurrectorFloatMenu.GetOptionsFor` | 代理/判官不生成选项；女仆生成一条不可点击的提示项 |
| `GameComponent_OmniResurrector.Register` | 拒绝登记被排除目标（防御） |
| `GameComponent_OmniResurrector.CleanupInvalid` | 清除被排除的旧档登记项 |
| `GameComponent_OmniResurrector.ExposeData` | 读档 `PostLoadInit` 在重新 `AddPawnSource` 之前 RemoveAll 排除项 |
| `Languages/{中,英}/Keyed/OmniResurrector.xml` | 新增 4 个 key：说明行、提示、tooltip、右键提示 |

## 边界与风险

1. `WorldPawns.RemovePawnSources`（1.6/1.7 同构）内部是 `sourcedPawns[pawn].Remove(source)`，**key 不存在会抛 `KeyNotFoundException`**。因此 `CleanupInvalid` 分流：
   - `null / Discarded` → 直接 `list.RemoveAt`；
   - 未 Discarded 的排除项 → 先用 `Find.WorldPawns.PawnSourced(p)` 确认，再调用 `Unregister`，否则只移出列表。
2. 读档清理放在重新 `AddPawnSource` 的循环之前，被清掉的 Pawn 从未进入 `sourcedPawns`，不会留下悬空来源条目；玩家不打开界面也能保持干净。
3. 不修改 `Unregister` 现有语义，不触碰代理 Registry / DeathGuard / 池归属逻辑。
4. `OmniWorkstationDefOf.FAOC_OmniJudge` 在 Defs 中没有对应 Def，运行时为 null；判定前已判空，不影响 `FAOC_OmniWorkProxy`。

## 验证清单

1. 默认"玩家派系"列表不再出现工作代理与工作判官。
2. 勾选"显示存活 Pawn"后仍不出现代理/判官。
3. 人造人女仆仍显示，信息行含"由其他来源管理"，登记/复活按钮禁用并显示 tooltip。
4. 选中代理/女仆右键万能重生平台：代理无任何登记选项；女仆显示不可点击的"无法登记…"提示。
5. 旧档（先登记一个代理）重启：登记被清理，建筑 Inspect 的"已登记 N 名"同步下降。
6. 普通殖民者/动物的登记与复活流程不变。
7. `dotnet build -c Debug` 与 `dotnet build -c Debug17` 双版本通过。
