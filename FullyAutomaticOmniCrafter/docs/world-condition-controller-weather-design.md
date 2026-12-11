# 世界条件控制器：改变当前天气

## 目标

在世界条件控制器（`CompWorldConditionController`）的 Gizmo 菜单中加入「改变当前天气」，列出全部 `WeatherDef` 并立即切换建筑所在地图的天气。

## 采用的方案

方案 B：**仅切换**，与 RimWorld 调试菜单 `General → Change weather...` 的行为一致，不做天气锁定。

## 原版机制依据（1.6 / 1.7 一致）

- 天气是地图级的：`Map.weatherManager`（`WeatherManager`）持有 `curWeather`，切换入口为 `WeatherManager.TransitionTo(WeatherDef)`。
- 原版调试菜单 `DebugActionsMisc.ChangeWeather` 遍历 `DefDatabase<WeatherDef>.AllDefs`，对每个天气调用 `Find.CurrentMap.weatherManager.TransitionTo`。
- 自然变化：`WeatherDecider.WeatherDeciderTick` 在 `curWeatherAge > curWeatherDuration` 时调用 `StartNextWeather` 重新选天气。`TransitionTo` 只重置 `curWeatherAge`，而 `curWeatherDuration` 是私有字段（`WeatherDecider.cs:19`），外部无法续期，所以切换后的天气可能在该时长用完后被自然周期替换。
- 若地图上存在强制天气的 `GameCondition`（`ForcedWeather()` 非空），`WeatherDeciderTick` 会把计时压到 4000 tick 并切回强制天气（`WeatherDecider.cs:66-72`）。

## 实现

文件：[CompWorldConditionController.cs](../Source/FullyAutomaticOmniCrafter/CompWorldConditionController.cs)

- `CompGetGizmosExtra`：按钮仅在 `parent.Map == null` 时禁用（天气项始终可用，条件列表可能为空）。
- `OpenConditionMenu`：菜单第一项为「改变当前天气（当前：X）」，其后才是可终止的地图/世界条件。
- `OpenWeatherMenu`：复制 `DefDatabase<WeatherDef>.AllDefsListForReading` 后按 `LabelCap` 排序（避免修改全局列表顺序）；当前天气项禁用并标注「（当前）」；每个天气项显示 `名称 [defName]`。
- `ChangeWeather`：若已是当前天气则提示；否则调用 `map.weatherManager.TransitionTo(weather)` 并给出成功消息。
- 未新增 `.cs` 文件、Harmony 补丁、`tickerType` 或 `CompTick`，无每 tick 开销；菜单仅在点击时构建。

## i18n

- [中文 Keyed](../Languages/ChineseSimplified%20(简体中文)/Keyed/WorldConditionController.xml)
- [英文 Keyed](../Languages/English/Keyed/WorldConditionController.xml)

新增词条：`WorldConditionController_ChangeWeather`、`_WeatherOption`、`_WeatherOptionCurrent`、`_WeatherChangeSuccess`、`_WeatherAlreadyCurrent`、`_NoMap`。

同步更新：建筑 description（英文 Def XML + 中文 DefInjected）与 `About.xml` 第 27 条描述。

## 边界与已知行为

- 仅作用于建筑所在地图 `parent.Map`。
- 天气列表为全部 `WeatherDef`，包含其它 mod 新增的天气（与原版调试菜单一致）。选择特殊天气（例如异常黑暗专用天气）只会改变天气本身，不会创建对应的 `GameCondition`，相关全局效果不会自动生效。
- 切换会触发天气 Worker 的 `OnWeatherStart`；若该天气定义了 `letterDef`，会收到原版信件。
- 天气之后仍按自然周期变化；若需要锁定天气，可另做 `GameCondition_ForceWeather` 方案（本次未实现）。

## 验证

1. `dotnet build -c Debug`（1.6）
2. `dotnet build -c Debug17`（1.7）
3. 游戏内：选中世界条件控制器 → 控制世界条件 → 改变当前天气 → 选择目标天气，确认地图天气立即切换。
