# AnySilkBoss · 破晓

《空洞骑士：丝之歌》的 BepInEx 5 模组。项目通过 Harmony 修改游戏入口，在 PlayMaker 状态机中扩展丝母战。普通剧情战和第三幕梦境挑战共用同一个战斗场景，各自处理招式、死亡和结局。

[玩家指南 / Player guide](docs/README.player.md) · [更新记录 / Changelog](CHANGELOG.md)

## 本地构建

使用 .NET SDK 8 或更新版本。目标框架为 `netstandard2.1`，目标平台为 x64。编译引用由 NuGet 和 BepInEx 的包源提供，Release 构建无需配置游戏目录。

```sh
dotnet build AnySilkBoss.csproj -c Release -p:Platform=x64 -warnaserror
```

| 输出 | 用途 |
| --- | --- |
| `bin/x64/Release/netstandard2.1/AnySilkBoss.dll` | 本地替换插件、核对程序集 |
| `bin/Publish/AnySilkBoss-0.3.1-Thunderstore.zip` | 根目录含清单、图标、插件和玩家文档，供 Thunderstore 上传 |
| `bin/Publish/AnySilkBoss-0.3.1-NexusMods.zip` | 插件和玩家文档位于 `AnySilkBoss/` 目录，可解压至 `BepInEx/plugins/` |

项目通过 [AnySilkBoss.csproj](AnySilkBoss.csproj) 的 `PackageMod` 目标打包。修改玩家说明请编辑 [docs/README.player.md](docs/README.player.md)，构建时它会被复制为压缩包根目录的 `README.md`。

### 资源与构建差异

- [Assets/Rocks](Assets/Rocks) 只保留五块落石贴图。每块文件以两个小端 32 位整数记录宽、高，后接 GZip 压缩的 RGBA 像素。构建无需原始图集。
- 公开仓库和 GitHub Actions 构建使用游戏原声。本地发行版从已忽略的 `Assets/Audio/` 嵌入 `H191-09 SILK A.ogg` 和 `H191-14 SILK B.ogg`。音乐文件、含音乐的 DLL 和 ZIP 均不提交到 Git。
- [AudioHandler](Source/Handlers/AudioHandler.cs) 在 Unity 的临时目录解码 Ogg，释放请求时清理临时文件。缺少资源或解码失败时保留原曲。

## 从哪里开始读代码

| 关注点 | 入口 | 维护时要保留的行为 |
| --- | --- | --- |
| 安装补丁 | [Plugin](Source/Plugin.cs) · [GameBindings](Source/Tools/GameBindings.cs) | 关键保护安装失败时关闭入梦入口。方法签名只接受原参数匹配、末尾新增参数均有默认值的情况。 |
| 区分战斗模式 | [BossPatches](Source/Patches/BossPatches.cs) · [MemoryManager](Source/Managers/MemoryManager.cs) | 两种模式都会进入 `Cradle_03`。梦境逻辑还要核对当前会话，切勿仅凭房间名判断。 |
| 死亡与存档 | [DeathPatches](Source/Patches/DeathPatches.cs) · [DeathManager](Source/Managers/DeathManager.cs) · [MemorySnapshot](Source/Managers/MemorySnapshot.cs) · [退出保存](Source/Managers/MemoryManager.Save.cs) | 在原版死亡协程执行前拦截，重试同一房间。保存退出使用同槽位的独立副本，返场起身后才解除写盘保护。 |
| 转阶段与结局 | [梦境阶段控制](Source/Behaviours/Memory/PhaseControl/PhaseControlBehavior.Main.cs) · [ClimbLock](Source/Managers/ClimbLock.cs) | 在战吼开始时接管输入。击破后由原版聚集按键驱动第一次吸收，等待玩家操作时不触发切场超时。 |
| 飞针、丝球与平台 | [BladeMotion](Source/Tools/BladeMotion.cs) · [FWPinManager](Source/Managers/FWPinManager.cs) · [SilkBallBatch](Source/Behaviours/Common/SilkBallBatch.cs) · [MemoryPlatformPatches](Source/Patches/MemoryPlatformPatches.cs) | 两类飞针的局部朝向不同。借出的丝球按代次校验，回收飞针时清除穿墙层与延迟事件。含刺平台保护只在梦境生效。 |

### 关键时序

1. [挽歌计时](Source/Tools/NeedolinHold.cs)允许首次进房时已经开始的演奏。切场后要等弹琴键松开、音源停止才能重新计时。在 `Cradle_03_Destroyed` 以当前场景和地图区域排除嵌套记忆，再保存玩家和场景快照。
2. 进入 `Cradle_03` 后，按原版规则处理蓝血，通过 `CollectFree` 给已装备的可补给工具装填。重试会重新加载同名场景。判断回调归属时要核对场景实例和会话代次。
3. 梦境胜利复用 `Death Sequence` 的演出。按下聚集才从 `Ready 1` 进入 `Bind 1`，经过 `Bind Burst 1` 返回入口。普通版沿用剧情结局。
4. 正常离梦先让原版完成换区和起身，再还原库存、场景持久项及输入。若切场失败仍留在战斗房间，继续保留死亡保护。

[梦境库存](Source/Managers/MemoryInventory.cs)按原版读数复制工具和液体。其他系统也能创建 `toolAmountsOverride` 和 `ToolLiquidsOverride`，空字典也会改变工具数量的写入目标。返场时还原两者的原引用。保存退出时只复制入梦前的持久库存，排除临时覆盖和残留记忆标记，避免重读时应用过期的 `PreMemoryState`。

## 日志与发布

0.3.1 针对游戏 1.1.33404 和 BepInEx 5.4.23.4 开发。查阅 `BepInEx/LogOutput.log` 时，先确认 `[Guard] dreamReady=True`。用 `[Needolin]` 查看音源、计时和打断原因，用 `[Guard] 入梦检查` 核对区域、钢魂模式、记忆标记和两种库存覆盖。数量为 `0` 代表空字典，`null` 表示没有覆盖。入梦、重试及返场会自动输出 `[Status]`。排查重生或存档问题时，请同时查看 `[Guard]`、`[Retry N]`、`[Memory]` 和 `[Tools]`。

发布前同步 `AnySilkBoss.csproj` 的 `Version` 和 [manifest.json](manifest.json) 的 `version_number`。在 [CHANGELOG.md](CHANGELOG.md) 添加对应版本的二级标题，例如 `## [0.3.1] - 2026-12-17`。GitHub 手动发布流程会按版本提取更新说明。

两个站点使用同一个本地 Release 构建。发布含音乐的版本前，确认本地两首音频齐全，选择 `bin/Publish/` 下带对应站点后缀的 ZIP。PDB 仅留在编译输出目录。

## 许可

本项目按[许可条款](LICENSE.md)提供源码，供学习和个人非商业使用。音乐取自《Intro》。
