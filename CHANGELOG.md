# 更新记录 · Changelog

## [0.3.1] - 2026-12-17

### 破晓 · 修复弹奏挽歌后无法入梦的问题

- 修复了 0.3.0 中部分玩家在摇篮顶端连续演奏**深渊挽歌** 3 秒后仍无法入梦的问题。其他模组设置的临时工具数量和液体储备不会再被误判为正在进行的梦境。
- 刚进房就开始演奏也能正常计时。入梦后请松开弹琴键，想提前离开时再演奏一次。
- 离梦时恢复入场前的工具装填和液体储备。选择「保存并退出」时，梦境里的免费补给不会写入存档。蓝血仍按原版规则在离梦时清空，钢魂保护仍仅限这场梦境挑战。
- 若仍无法入梦，可在 `BepInEx/LogOutput.log` 中搜索 `[Needolin]` 和 `[Guard]`，查看计时中断或入场失败的原因。

### Dawn · Dream entry fix

- Fixed a regression in 0.3.0 that could block dream entry after three seconds of **Elegy of the Deep** at the Cradle. Temporary tool charges and liquid reserves set by other mods no longer count as an active dream.
- You can start playing as soon as you enter the room. Release the Needolin button after entering the dream, then play again to leave early.
- Leaving restores your previous tool charges and liquid reserves. Save and Quit keeps free dream refills out of your save. Blue masks still clear on exit, and Steel Soul protection applies only to this dream challenge.
- If entry still fails, look for `[Needolin]` and `[Guard]` in `BepInEx/LogOutput.log` to see what interrupted the song or blocked entry.

## [0.3.0] - 2026-12-16

### 破晓 · 梦境重试与终局

第三幕回到摇篮顶端，在丝母旧战场按住 **↓ + 弹琴** 3 秒即可入梦。想中途退出，松开按键后再演奏一次。

- 梦境中战败会播放记忆死亡演出，随后回到挑战点**原地重试**。钢魂保护只在这场梦境挑战中生效。重试会重置平台、地刺和场上弹幕。
- 入梦和重试时，已装备且可补给的工具会**免费补满**。离梦恢复原有装填、液体储备、白血、碎片和念珠。蓝血入梦保留，离梦清空。
- 击败丝母后，等提示出现再按一次**聚集**。第一段吸收结束后返回入口，普通版保留原剧情结局。
- 梦境战斗进度不写入存档。选择**保存并退出**时使用还原后的库存与重生点。移除了调试快捷键，状态日志改为自动记录。

### 战斗修正

- 适配《丝之歌》1.1.33404。丝母下落后仍可行动，战吼开始时才打断技能。修复打针时捆绑错位、本体重影和两侧落点不一致。
- 修复爬升与登顶后飞针朝向错误、飞针复用后穿地、含刺平台受击下沉，以及高输出时的地刺接续问题。
- 修复环形施法漏发、丝球失去追踪、打断旋网后残留丝线。双球旋网保留 1.5 秒前摇。
- 减少环绕针起手时的卡顿。恢复入梦琴音的短淡出，修复 Thunderstore 安装后替换音乐无法播放的问题。落石贴图改为按需加载。

### English

Return to Grand Mother Silk’s arena in Act 3 and hold **Down + Needolin** for 3 seconds. Play the same melody again to leave early.

- Defeat in the dream brings you back to the challenge point with platforms and hazards reset. Steel Soul protection applies only to this dream.
- Equipped, replenishable tools refill for free on entry and retry. Leaving restores your previous inventory and white masks. Blue masks clear on exit.
- After victory, press **Bind** once when prompted. The first absorption animation plays before you return. Story endings are unchanged.
- Save and Quit uses your restored inventory and respawn point. Fight progress stays in the dream. Automatic logs replace the debug shortcuts.
- Updated compatibility with Silksong 1.1.33404. The roar now interrupts skills when it starts. Fixed the binding animation, landing position, reversed pins, sinking spike platforms and missing floor spikes during fast phase changes.
- Fixed missing or unresponsive silk orbs and lingering web attacks. Reduced stutter when orbiting pins appear, restored the Needolin fade and fixed music playback in the Thunderstore package.
