# 「又一连」弹射次数加成作用范围异常诊断

- 诊断日期：2026-12-21
- 游戏工程：`D:\Unity Project\Loopstructor2`
- 相关版本：本地 1.488 Developer 构建；QA 工具 0.6.153 连接同一游戏源码构建
- 结论级别：已定位到游戏配置与行为代码；尚未修改游戏源码

## 1. 现象

- 当前对局中，T-05、X-05 在场上/背包里的运行时黑板 `linkCount` 为 **1**，不是配置初始值 0。
- 同两辆车在商店购买卡片中不显示“弹射次数”；场上/背包车辆详情会显示（因为运行时 `linkCount > 0`）。
- 对象属性页/运行时查询读取的是实际黑板，因此也能看到 `linkCount = 1`。
- 「又一连」的文案限定只对“带有「连锁」协同模块的战车”生效，但 T-05（炮弹/`ShellCreator`）和 X-05（抛射/`ProjectileCreator`）也获得了 +1。

## 2. 根因

### 2.1 「又一连」的作用对象被配置为 `Any`

文件：`Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/又一连/AgainMoreChain.asset`

- `superModuleEnum: 89`（`SuperModuleEnum.又一连`）
- `singleBehaviourTemplates_str` 唯一一组行为的词条 `Item1.content` 为 `Any`（约第 79–81 行）：

```yaml
- Name: singleBehaviourTemplates_str
  ...
  - Name: content
    Entry: 1
    Data: Any
```

对比：`Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/多一连/MoreChain.asset` 同一字段为 `LinkCreator`（约第 81 行），因此「多一连」只会作用到带该词条的连锁战车。

### 2.2 遗物行为没有自行校验车型

文件：`Assets/Scripts/Systems/SuperModuleSystem/Unit/GeneralSuperModule.cs`

`TakeEffect(IAffixObject)` 第 389 行：

```csharp
if (singleBehaviourData.Item1.content.SafeEquals("Any") ||
    affixObject.Affixes.Contains(singleBehaviourData.Item1))
{
    behaviour.SetTarget(affixObject.Transform);
    behaviour.DoAction();
    behaviour.ClearTarget();
}
```

`LoseEffect` 第 438 行也有同样判断。也就是说，`Any` 会跳过 `Affixes.Contains(...)` 的全部车型/词条过滤。

文件：`Assets/Scripts/Systems/SuperModuleSystem/Behaviour/Content/Old/Single/MoreChainBehaviour.cs`

`DoAction()`（第 21–29 行）：

```csharp
public override void DoAction()
{
    if (m_target == null || m_applied.ContainsKey(m_target)) return;
    if (m_target.TryGetComponent(out BattleSystem.BattleSystem battleSystem))
    {
        GeneralIntParameter parameter = battleSystem.memoryBlackboard.GetValue<GeneralIntParameter>(
            BattleMemoryEnum.linkCount.ToString());
        if (parameter == null) return;
        m_applied.Add(m_target, (parameter, parameter.AddPlusFactor(linkAdd)));
        SuperModuleInfoPanel.Instance.TriggerEffect(SuperModuleEnum);
    }
}
```

它只检查目标是否有 `BattleSystem`、黑板里是否存在 `linkCount` 键，**没有检查 `LinkCreator` 词条，也没有检查车辆类型**。`linkAdd` 在 `Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/又一连/AgainMore Chain Behaviour.asset` 第 24 行为 `1`。

因此实际规则变成：

> 所有带 `AffixObject` 且黑板中存在 `linkCount` 键的对象都会 +1，而不是只对连锁战车 +1。

### 2.3 为什么 T-05、X-05 黑板里会有 `linkCount`

`linkCount` 的读取和 UI 显示阈值会隐藏 0 值，但“键存在”本身就足以让 `MoreChainBehaviour` 加上 +1。

#### T-05（炮弹，`ShellCreator`）

- 车辆定义：`Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Shell_T05_L1.asset` 第 38 行：
  ```yaml
  - content: ShellCreator
  ```
- 行为配置：`Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Vehicle_Shell_T05_L1_Behaviour.asset` 第 621 行附近，`m_parameters` 里有一个 `linkCount`（枚举值 40）的 `GeneralIntParameter`，初始 `m_value = 0`。
- 但 `Shell_T05_Behaviour : Vehicle_Critical_Behaviour : MultipleTargetShootingBehaviour` 没有读取 `linkCount` 的代码。这个键是参数模板里残留的无效参数。
- 结果：`多一连/又一连` 能拿到这个键并把 0 加为 1；**T-05 的 1 没有实际战斗用途**，但会在运行时属性/对象属性页出现。

#### X-05（抛射，`ProjectileCreator`）

- 车辆定义：`Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Projectile/X05/Projectile_X05_L1.asset` 第 38 行：
  ```yaml
  - content: ProjectileCreator
  ```
- 行为配置模板里没有 `linkCount`，但基类 `Assets/Scripts/Systems/BattleSystem/Behaviours/OfficialVersion/Projectile/Base/ProjectileBehaviour.cs` 的 `OnInit()`（第 35–41 行）会在运行时主动补 `linkCount = 0` 并注册到战车黑板。
- 同一基类的 `GetLandingJumpCount()`（第 190 行起）读取 `linkCount`，并在第 306/338 行通过 `ConfigureLandingJump(basicBullet, GetLandingJumpCount())` 配置落地弹射。
- **X-05 不是“linkCount 完全无用途”**：当前源码确实会在 `linkCount > 0` 时执行落地弹射。因此 `多一连/又一连` 加到 X-05 上的 1 会真实改变它的战斗行为，而不是只影响显示。
- 注意：不要为了停用该弹射直接把 `m_forwardSourceToAoEForJump` 设为 `true`。这个字段同时控制 AOE 伤害的回溯/传递源对象（`SetDamage(..., m_forwardSourceToAoEForJump ? basicBullet : null)`），会影响其他行为。

### 2.4 为什么商店没有显示，而场上/背包显示

这是运行时显示数据源的差异，不是商店或 QA 工具的独立 bug：

- 商店购买卡（`ShopUIItem_Vehicle.LoadVehicleView` → `UIItem_Vehicle.Load(VehicleType, ...)`）使用配置快照：
  - `GeneralDataUtility.GetParameterDisplayUIData(vehicleType, modules)`
  - 参数来自 `BasicVehicleComponent.vehicleAttackBehaviours.params` 的模板值，不会附带本局遗物「又一连」的运行时 +1。
  - T-05 快照 `linkCount = 0`；X-05 快照没有该键。
  - `GeneralDataUtility.ShouldShowBattleAttributeValue` 默认要求 `value > minValue`（当前配置 `linkCount` 最低显示阈值为 0），所以 0/不存在都不显示。
- 场上/背包的真实车辆详情（`PopPanel_Vehicle_Buttons.LoadData(IVehicle)` → `LoadParameter(IVehicle)`）使用运行时黑板：
  - `GeneralDataUtility.GetParameterCurrentDisplayUIData(vehicle)` 直接读 `BattleSystem.memoryBlackboard`；
  - 已带「又一连」的 +1，且 `showBattleAttributeInfoPanel[linkCount] = true`，所以显示“弹射次数 1”。
- 商店出售列表里的真实车辆悬停也走 `LoadData(IVehicle)`，因此同样会显示运行时 +1；只有商店购买卡的模板快照不显示。
- QA 工具对象属性页读取的也是运行时黑板，所以同样会看到 `linkCount = 1`。本次问题应在游戏侧修复，不需要为这次问题修改 QA 工具。

## 3. 影响范围

- 任何被 `Any` 命中、且 `BattleSystem.memoryBlackboard` 中有 `linkCount` 键的对象都会 +1，包括：
  - 连锁战车（本意）；
  - T-05/X-05 这类由于参数模板残留或 `ProjectileBehaviour.OnInit` 注册了 `linkCount` 的非连锁车；
  - 其他带 `linkCount` 参数的行为/召唤物/投射物对象。
- 由于 `linkCount` 同时是“闪电链跳跃次数”的全局数值，非连锁车只要某个系统读取它，就会产生非预期效果（X-05 的落地弹射已确认会读取）。

## 4. 修复建议

### 方案 A（推荐，最小改动）

把「又一连」配置中的作用词条从 `Any` 改为 `LinkCreator`，与「多一连」保持一致：

- 文件：`Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/又一连/AgainMoreChain.asset`
- 字段：`singleBehaviourTemplates_str` 唯一一组 `Item1.content`
- 修改：
  - `Any` → `LinkCreator`

建议通过 Unity Editor 的资源检查器或项目已有的生成/迁移工具修改该序列化资产；如果手工改 YAML，注意保留 `Entry`/`Data`/`SerializationNodes` 结构和 Unity 的换行/编码。

参考：同目录的「多一连」`MoreChain.asset` 当前就是 `LinkCreator`；`LinkCreator` 词条可在所有连锁车辆配置的 `m_affixStrings` 中看到（例如 `Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Link/L01/Link_L01_L1.asset`）。

### 方案 B（防御性，可选）

在 `MoreChainBehaviour.DoAction()` 中增加车型词条检查，防止以后再次被误配成 `Any`：

- 校验 `m_target` 对应车辆的 `VehicleController.Affixes` 包含 `AffixString.Get("LinkCreator")`；
- 或让行为在编辑期只允许选择具体 Affix，而不是 `Any`；
- 同时检查 `UnAction()` 的撤销逻辑与 DO 动作使用同一条件，保证来源移除后能准确扣回。

如果采用方案 B，需要确认没有别的合法遗物故意复用该行为并期望 `Any` 作用域（当前源码查到只有 `MoreChain.asset` 与本资产引用该行为模板，前者为 `LinkCreator`）。

## 5. 后续建议（需策划确认）

### T-05

- T-05 的 `linkCount` 是行为参数模板中的残留参数，战斗逻辑不读取。
- 建议从所有 T-05 星级行为配置中移除该参数，避免任何全局数值修改器继续往 T-05 黑板写入无意义的“弹射次数”。
- 移除前需确认没有第三方逻辑依赖它作为“通用占位键”。

### X-05

需要确认设计意图：

1. 如果 X-05 应该支持投射物落地弹射：保留 `ProjectileBehaviour` 的 `linkCount` 注册，但只允许来自设计允许的来源；此时「又一连」只应给连锁战车加成，方案 A 足够。
2. 如果 X-05 完全不应该有弹射次数：不要打开 `m_forwardSourceToAoEForJump`；应通过覆盖 `GetLandingJumpCount()` / 增加明确的车辆开关，让 X-05 不读取、不注册 `linkCount`，并同步检查相关 UI/属性显示。

### 存档/已有对局

- 修改配置后，已经在旧对局里结算并应用到 T-05/X-05 的 +1 不会自动消失。
- 验证应使用新开对局，或读档后重新获取/重建遗物效果；确认 `UnAction` 能撤销旧 handle。

## 6. 修复验收清单

1. 新开对局，拥有「又一连」：
   - 连锁车辆（`LinkCreator`）获得应有的额外 +1（与「多一连」叠加时数值符合文案）。
   - T-05、X-05 运行时黑板中 `linkCount` 保持 0 或不存在（若 T-05 清理残留参数则应不存在）。
   - 场上/背包车辆详情不显示“弹射次数”，商店购买卡同样不显示。
   - X-05 不再因为「又一连」增加落地弹射次数。
2. 只拥有「多一连」：验证仅 `LinkCreator` 车辆获得 +1。
3. 获取/移除遗物、读档、切换场景：
   - 遗物效果重复触发不会重复 +1；
   - `UnAction` 能准确撤销；
   - 存档重载后数值与 UI 一致。
4. QA 工具对象属性页：确认 T-05/X-05 的 `linkCount` 不会因「又一连」变为 1；若仍有其它来源（例如消耗品“弹射弹射点” +1），应能单独复现并记录。
5. 回归检查：连锁车辆闪电链跳跃次数、X-05 正常落地弹射、T-05 基础射击均不受影响。

## 7. 关键证据文件与位置

| 类别 | 文件 | 关键位置/内容 |
| --- | --- | --- |
| 又一连配置 | `Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/又一连/AgainMoreChain.asset` | `superModuleEnum: 89`（116 行）；`singleBehaviourTemplates_str` 的 `content: Any`（79–81 行） |
| 多一连配置（对照） | `Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/多一连/MoreChain.asset` | 同字段 `content: LinkCreator`（81 行） |
| 又一连行为数值 | `Assets/Resources/SO/SuperModule/V2SuperModule/a0.10/又一连/AgainMore Chain Behaviour.asset` | `linkAdd: 1`（24 行） |
| 遗物词条过滤 | `Assets/Scripts/Systems/SuperModuleSystem/Unit/GeneralSuperModule.cs` | `TakeEffect` 第 389 行、`LoseEffect` 第 438 行：`Any` 直接通过 |
| 加值逻辑 | `Assets/Scripts/Systems/SuperModuleSystem/Behaviour/Content/Old/Single/MoreChainBehaviour.cs` | `DoAction()` 第 21–29 行：只检查 `linkCount` 键，`AddPlusFactor(linkAdd)` |
| 又一连文案 | `Assets/Config/LocaliationCfg/SuperModuleInfo/超能模块介绍表_zh.asset` | `m_Id: 27947731354804224`：`带有“连锁”协同模块的战车，闪电链跳跃次数再额外+1。` |
| T-05 词条 | `Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Shell_T05_L1.asset` | 第 38 行 `content: ShellCreator` |
| T-05 残留参数 | `Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Vehicle_Shell_T05_L1_Behaviour.asset` | 约 621 行：`linkCount`（枚举 40）`m_value = 0` |
| X-05 词条 | `Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Projectile/X05/Projectile_X05_L1.asset` | 第 38 行 `content: ProjectileCreator` |
| X-05 运行时注册与读取 | `Assets/Scripts/Systems/BattleSystem/Behaviours/OfficialVersion/Projectile/Base/ProjectileBehaviour.cs` | `OnInit` 第 35–41 行注册 `linkCount = 0`；`GetLandingJumpCount` 第 190 行；调用第 306/338 行 |
| 商店/运行时显示差异 | `Assets/Scripts/Utility/GeneralDataUtility.cs`、`Assets/Scripts/Systems/UISystem/Utility/UIItem_Vehicle.cs` | `GetParameterDisplayUIData` 模板快照 vs `GetParameterCurrentDisplayUIData` 运行时黑板；`ShouldShowBattleAttributeValue` 阈值 |

## 8. 一句话摘要

「又一连」当前在 `AgainMoreChain.asset` 中绑定的是 `Any`，而 `MoreChainBehaviour` 只按“黑板是否有 `linkCount` 键”加 1；因此它实际给所有带 `linkCount` 的非连锁战车（包括 T-05 的残留参数和 X-05 由 `ProjectileBehaviour` 运行时注册的落地弹射参数）都加了 1。将该遗物的作用词条改回 `LinkCreator` 是最小修复，并建议另行确认 T-05 残留参数与 X-05 落地弹射的设计归属。
