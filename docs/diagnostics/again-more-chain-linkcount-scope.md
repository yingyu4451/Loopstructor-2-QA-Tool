# 「又一连」弹射次数加成作用范围异常诊断

- 诊断日期：2026-12-21
- 游戏工程：`D:\Unity Project\Loopstructor2`
- 相关版本：本地 1.488 Developer 构建；QA 工具 0.6.153 连接同一游戏源码构建
- 结论级别：已定位到游戏配置与行为代码；尚未修改游戏源码
- 前提说明：**T-05、X-05 本身可以正常拥有弹射次数**；本文只诊断「又一连」给非连锁战车额外加成的问题，不涉及删除或关闭这两辆车的弹射次数机制。

## 1. 现象

- 当前对局中，T-05、X-05 在场上/背包里的运行时黑板 `linkCount` 为 **1**，不是配置初始值 0。
- 同两辆车在商店购买卡片中不显示“弹射次数”；场上/背包车辆详情会显示（因为运行时 `linkCount > 0`）。
- 对象属性页/运行时查询读取的是实际黑板，因此也能看到 `linkCount = 1`。
- 「又一连」的文案限定只对“带有「连锁」协同模块的战车”生效，但 T-05（炮弹/`ShellCreator`）和 X-05（抛射/`ProjectileCreator`）也获得了来自「又一连」的 +1。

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

### 2.3 为什么 T-05、X-05 会收到这个 +1

`linkCount` 的读取和 UI 显示阈值会隐藏 0 值，但“键存在”本身就足以让 `MoreChainBehaviour` 加上 +1。T-05 和 X-05 本身都可以拥有弹射次数，因此它们的黑板里存在 `linkCount` 是正常的；问题只在于「又一连」不应该作用到它们。

#### T-05（炮弹，`ShellCreator`）

- 车辆定义：`Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Shell_T05_L1.asset` 第 38 行：
  ```yaml
  - content: ShellCreator
  ```
- 行为配置：`Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Vehicle_Shell_T05_L1_Behaviour.asset` 第 621 行附近，`m_parameters` 里有一个 `linkCount`（枚举值 40）的 `GeneralIntParameter`，初始 `m_value = 0`。T-05 可以正常通过该系统获得弹射次数。
- 「又一连」只是命中了这个已经存在的 `linkCount` 键，把 0 额外加为 1；它并不是 T-05 拥有弹射次数的合法来源。

#### X-05（抛射，`ProjectileCreator`）

- 车辆定义：`Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Projectile/X05/Projectile_X05_L1.asset` 第 38 行：
  ```yaml
  - content: ProjectileCreator
  ```
- 行为配置模板里没有 `linkCount`，但基类 `Assets/Scripts/Systems/BattleSystem/Behaviours/OfficialVersion/Projectile/Base/ProjectileBehaviour.cs` 的 `OnInit()`（第 35–41 行）会在运行时主动补 `linkCount = 0` 并注册到战车黑板。
- 同一基类的 `GetLandingJumpCount()`（第 190 行起）读取 `linkCount`，并在第 306/338 行通过 `ConfigureLandingJump(basicBullet, GetLandingJumpCount())` 配置落地弹射。
- X-05 的落地弹射会读取这个值，说明 X-05 的弹射次数是正常的游戏能力；`ProjectileBehaviour` 注册它属于正常机制。

### 2.4 为什么商店没有显示，而场上/背包显示

这是运行时显示数据源的差异，不是商店或 QA 工具的独立 bug：

- 商店购买卡（`ShopUIItem_Vehicle.LoadVehicleView` → `UIItem_Vehicle.Load(VehicleType, ...)`）使用配置快照：
  - `GeneralDataUtility.GetParameterDisplayUIData(vehicleType, modules)`
  - 参数来自 `BasicVehicleComponent.vehicleAttackBehaviours.params` 的模板值，不会附带本局遗物「又一连」的运行时 +1。
  - T-05 快照 `linkCount = 0`；X-05 快照没有该键。这只是快照基线，不代表两车不能拥有弹射次数。
  - `GeneralDataUtility.ShouldShowBattleAttributeValue` 默认要求 `value > minValue`（当前配置 `linkCount` 最低显示阈值为 0），所以 0/不存在都不显示。
- 场上/背包的真实车辆详情（`PopPanel_Vehicle_Buttons.LoadData(IVehicle)` → `LoadParameter(IVehicle)`）使用运行时黑板：
  - `GeneralDataUtility.GetParameterCurrentDisplayUIData(vehicle)` 直接读 `BattleSystem.memoryBlackboard`；
  - 已带「又一连」的 +1，且 `showBattleAttributeInfoPanel[linkCount] = true`，所以显示“弹射次数 1”。
- 商店出售列表里的真实车辆悬停也走 `LoadData(IVehicle)`，因此同样会显示运行时 +1；只有商店购买卡的模板快照不显示。
- QA 工具对象属性页读取的也是运行时黑板，所以同样会看到 `linkCount = 1`。本次问题应在游戏侧修复，不需要为这次问题修改 QA 工具。

## 3. 影响范围

- 任何被 `Any` 命中、且 `BattleSystem.memoryBlackboard` 中有 `linkCount` 键的对象都会 +1，包括：
  - 连锁战车（本意）；
  - T-05、X-05 这类本身可以拥有弹射次数、但并非连锁战车的车辆；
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

## 5. 存档/已有对局

- 修改配置后，已经在旧对局里结算并应用到 T-05/X-05 的 +1 不会自动消失。
- 验证应使用新开对局，或读档后重新获取/重建遗物效果；确认 `UnAction` 能撤销旧 handle。

## 6. 修复验收清单

1. 新开对局，拥有「又一连」：
   - 连锁车辆（`LinkCreator`）获得应有的额外 +1（与「多一连」叠加时数值符合文案）。
   - T-05、X-05 不因「又一连」额外增加 `linkCount`；若它们有其他合法的弹射次数来源，数值应符合那些来源的单独结果。
   - 场上/背包车辆详情显示的弹射次数与运行时黑板实际值一致，商店购买卡继续使用自己的模板快照；两者都不因「又一连」额外变化。
   - X-05 自身正常的落地弹射能力保持不变，但不因「又一连」额外增加落地弹射次数。
2. 只拥有「多一连」：验证仅 `LinkCreator` 车辆获得 +1。
3. 获取/移除遗物、读档、切换场景：
   - 遗物效果重复触发不会重复 +1；
   - `UnAction` 能准确撤销；
   - 存档重载后数值与 UI 一致。
4. QA 工具对象属性页：确认 T-05/X-05 的 `linkCount` 不会因「又一连」额外增加 1；若仍有其它合法来源（例如消耗品“弹射弹射点” +1），应能单独复现并记录。
5. 回归检查：连锁车辆闪电链跳跃次数、T-05 与 X-05 自身正常的弹射次数机制和基础射击均不受影响。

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
| T-05 弹射次数参数 | `Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Shell/T05/Vehicle_Shell_T05_L1_Behaviour.asset` | 约 621 行：`linkCount`（枚举 40）`m_value = 0`；T-05 可正常拥有弹射次数 |
| X-05 词条 | `Assets/Resources/SO/Vehicles/VehicleComponents/Offical/Projectile/X05/Projectile_X05_L1.asset` | 第 38 行 `content: ProjectileCreator` |
| X-05 运行时注册与读取 | `Assets/Scripts/Systems/BattleSystem/Behaviours/OfficialVersion/Projectile/Base/ProjectileBehaviour.cs` | `OnInit` 第 35–41 行注册 `linkCount = 0`；`GetLandingJumpCount` 第 190 行；调用第 306/338 行 |
| 商店/运行时显示差异 | `Assets/Scripts/Utility/GeneralDataUtility.cs`、`Assets/Scripts/Systems/UISystem/Utility/UIItem_Vehicle.cs` | `GetParameterDisplayUIData` 模板快照 vs `GetParameterCurrentDisplayUIData` 运行时黑板；`ShouldShowBattleAttributeValue` 阈值 |

## 8. 一句话摘要

「又一连」当前在 `AgainMoreChain.asset` 中绑定的是 `Any`，而 `MoreChainBehaviour` 只按“黑板是否有 `linkCount` 键”加 1；因此它实际给所有带 `linkCount` 的非连锁战车（包括本身可以正常拥有弹射次数的 T-05 和 X-05）也额外加了 1。将该遗物的作用词条改回 `LinkCreator` 是最小修复；本次修复只调整「又一连」的作用范围。
