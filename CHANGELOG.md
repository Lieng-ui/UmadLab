# 更新日志

对应一个 GitHub tag（`vX.Y.Z.W`），标签页：
<https://github.com/Lieng-ui/UmadLab/tags>

---

## 0.3.3.2 — 2026-12-18

<!-- 待补充：本版更新说明由维护者手写。
内部提交摘要（仅供参考，确认对外措辞后删除本注释）：
1. 新增 SimCharacter.SetStatusParam / SimStatus.SetDurationAndParam 原地刷新已有状态，避免先删后加触发 LoseEffect 闪烁。
2. ActionEffectHandler 连击 ActionMarker 改投递给本地玩家自身（避免敌方目标失效导致连击断掉），并支持传递实际 targetId。
3. UserActions 优化读条完成判定（支持帧卡顿墙钟兜底）与分发重入防抖（ActiveSourceSequence / dispatching）。
4. 同步优化 CastTimeHandler、TimedGaugeHandler、InitialResourceConfig、JobActions 及武士/学者状态处理。 -->

- 待补充

## 0.3.3.1 — 2026-12-12

<!-- 待补充：本版更新说明由维护者手写。
内部提交摘要（仅供参考，确认对外措辞后删除本注释）：
1. 修复非地面目标技能误复用上次地面目标坐标（LocalPlayerInputHooks / ActionTargets 仅在 action.TargetArea 为 true 时记录与使用 LastActionLocation）。
2. 坦克 LB3（Last Bastion / Land Waker / Dark Force / Gunmetal Soul）增加 1.6s 统一生效延迟（TargetStatusEffect 支持 delay 参数，并在生效时跳过已倒地目标），对齐正式服覆盖窗口。
3. P3 限切移除 14.0s 处的重复满 LB 设置（仅保留 2.0s 满 LB）。 -->

- 待补充

## 0.3.3.0 — 2026-12-11

- 循环适配镰刀职业
- 新增初始资源量设置（暂只适配镰刀/武士）

## 0.3.2.5 — 2026-12-09

- 版本重发

## 0.3.2.4 — 2026-12-09

- 重构P3boss的follow系统，增加相关可配置滑条

## 0.3.2.3 — 2026-12-08

- 修复在开启act情况下可能的标点清空bug

## 0.3.2.2 — 2026-12-07

- 版本重发

## 0.3.2.1 — 2026-12-07

- 分发EasyTier
  
## 0.3.2.0 — 2026-12-06

- 优化联机宽带问题

## 0.3.1.0 — 2026-12-06

- 已支持EasyTier联机

## 0.3.0.0 — 2026-12-06

- 已支持Radmin联机

## 0.2.4.0 — 2026-12-05

- P1死刑重构
- 各种各样的ui优化

## 0.2.3.1 — 2026-12-03

- 重构场景设置持久化

## 0.2.3.0 — 2026-12-03

- 场景设置持久化
- 新增P2P3死刑仇恨相关设置
- 新增P3二运优先级设置
- 修复P3二运ai行动逻辑bug
- 精简优化ui

## 0.2.2.0 — 2026-11-30

- 修复贤者 / 学者基本逻辑
- 修复治疗职业耗蓝逻辑
- 修复醒梦逻辑
- 修复回蓝逻辑
- 增加 P4 更多小抄选项
- 精简优化ui

## 0.2.1.0 — 2026-11-29

- 修复武士默想 tick 与居合状态处理
- 修复量谱计时

## 0.2.0.0 — 2026-11-28

- 新增 **Triggernometry Endpoint 桥接**
- 修复赤魔循环逻辑
- 主界面显示桥接状态灯
- 设置页可改端点地址
- P1–P5 宝宝椅兼容修复
- P3 二运接线优先级可选（三档，默认 `DHT (D1-4 > H1-2 > MT > ST)`）
- 界面汉化：主界面、设置页、P2 设置窗；角色标签统一为国服 `MT/ST/H1/H2/D1-D4`
- 全局标点精简，只保留国服默认标点

## 0.1.0.1 — 2026-11-26

- 首次公开发布
- P1–P5 五个完整阶段场景（`P1 Full` … `P5 Full`）
- `UmadEncounterChain` 串联器：P1–P5 连续练习、开怪倒数、玩家职能选择、小抄开关、阶段存档/读档
- 聊天栏小抄：接线倒数、麻将顺位、大十字、魔法放出安全区等
