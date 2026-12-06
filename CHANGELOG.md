# 更新日志

对应一个 GitHub tag（`vX.Y.Z.W`），标签页：
<https://github.com/Lieng-ui/UmadLab/tags>

---

## 0.3.0.0 — 2026-12-06

<!-- 待补充：本版更新说明由维护者手写。
内部提交摘要（仅供参考，确认对外措辞后删除本注释）：
多人联机系统重写 —— 中继协议 RelayWire 重构、房间机制（RelayRooms）、局域网房间发现
（LanRoomDiscovery）、内嵌中继（EmbeddedRelay）、MultiplayerManager 拆分为多个分部
（Chain/ReadyCheck/VisualSync/HostSnapshot/PeerSnapshot/Stream/Tick）、包录制/回放/过滤。
新增准备确认窗口、队友外观与注视同步（PlayerAppearance、SyncTeammateAppearance/LookAt）、
队伍预设（PartyPresets）。界面：多人面板、队伍面板、场景面板、设置网格改版。
各阶段场景调整；武士状态处理修复。
⚠ 注意：中继密码（TokenForRelay）机制已移除，UseCustomRelay 默认改为 true，
ActiveRelayUrl 不再回落到默认中继 —— 老用户此前填过的中继地址/密码设置会失效。 -->

- 待补充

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
