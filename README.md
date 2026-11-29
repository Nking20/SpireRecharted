# 重绘尖塔 / Spire Recharted 0.1.38

Windows Steam《杀戮尖塔 2》地图模组。扩展地图可选五列或七列，最长为 27／27／23 个房间，包含额外先古、分散的精英、多 Boss 路线、传送门和长战绩换行。持有熔岩石时，第一幕扩展地图的每只 Boss 各额外提供两件遗物。第三幕的两场 Boss 击败后可直接继续，最后通过传送门进入胜利房。第三幕扩展图的最终 Boss 在本幕 Boss 基础血量加成上另加 15 个百分点，默认合计 +35%。

| Steam 游戏分支 | 游戏版本 | 模组安装包 |
| --- | --- | --- |
| 正式分支（默认） | v0.111.1（cc1f9462） | `exp/release/SpireRecharted-0.1.38-main-v0.111.1.zip` |
| public-beta | v0.114.0（a7b9a9c0） | `exp/beta/SpireRecharted-0.1.38-beta-v0.114.0.zip` |

public-beta 的恐惧模式支持扩展地图和多 Boss 路线。原版支配效果在 Boss 房解除，在下一间非 Boss 房恢复。原版跨幕诅咒照常生效。愚者、恐惧模式和 Blitz 属于此处的 public-beta 游戏内容，Blitz 使用原版规则。

## 联机

房主和队友使用同一个 Steam 游戏分支、游戏版本和对应的 0.1.38 安装包，并满足原版联机对其他玩法模组的版本要求。新局统一使用房主的地图、战斗和涅奥配置。续档由房主读取该局的配置快照，队友无需手动复制设置。迁移同分支的扩展联机存档时，请同时复制游戏用户目录下的 `SpireRecharted/runs` 配置快照。

房主启用涅奥五选二时，联机和单人采用同样的条件，每位玩家独立选两次。Quick SL 重载当前局会沿用已同步的配置。旧的原版联机存档和 Blitz 沿用原版规则。

历史 public-beta 验证覆盖 Quick SL 1.9.0 和 JmcModLib 1.10.0。当前两分支的验证范围及可选集成版本见测试报告。

第一、二幕顶部栏使用原版 Boss 图标展示当前路线仍可遇到的首领，最多三个。悬停单个图标可看对应首领的名称、楼层及从当前位置能否绕开。走入某个 Boss 房间或选掉分支后，顶部栏随路线更新。两条路通向同一个首领时共用一个图标。

## 安装与升级

退出游戏，备份存档、配置和旧模组目录，再将对应包内的 `Install/mods/SpireRecharted/` 复制到游戏目录的 `mods/`。如仍有旧版 `mods/FiveColumnSpire/`，把它移到 `mods/` 之外。自定义过旧版配置时可保留原来的 `settings.json`，缺失字段按默认值读取。两份新包共用 `SpireRecharted` 模组 ID，同一个游戏安装只放对应分支的一份。跨分支切换前备份游戏存档和 `SpireRecharted/runs`，建议在各自的游戏分支继续原对局。

## 导出目录

安装包统一导出到项目的 `exp/` 目录。

- Steam 正式分支安装包放在 `exp/release/`，文件名包含模组版本和目标游戏版本。
- Steam public-beta 安装包放在 `exp/beta/`，文件名包含模组版本和目标游戏版本。
- 分支构建放在 `exp/branches/<分支名>/`，文件名包含对应版本或构建编号。

## 设置

安装与游戏分支兼容的 RitsuLib 或 ModConfig 后，可在游戏内的对应 Mods 配置页找到「重绘尖塔」。配置界面跟随游戏语言显示简中或繁中，其他语言显示英文。两种配置界面共用同一个 `settings.json`，也可以直接编辑该文件，再重启游戏。

| 设置 | 默认与字段 |
| --- | --- |
| 启用重绘尖塔 | 开，`EnableMod`。关掉后新局使用原版规则，进行中的局继承开局设置 |
| 扩展地图 | 开，`EnableExpandedMaps` |
| 七列地图（全部三幕） | 关，`MapColumns` 填 `5` 或 `7`，需要启用扩展地图 |
| 额外先古 | 开，`EnableExtraAncients`。第二、三幕均在第 12 层放置第二个先古。关闭后该层为普通战斗 |
| 涅奥 5 选 2 | 开，`EnableNeowTwoPicks`。关闭时遵循原版 |
| 怪物动态生命 | 开，`EnableDynamicHealth`。普通怪成长 4、每幕第一场精英基础 10、第一幕精英成长 6，分别对应 `NormalHealthGrowth`、`EliteHealthBonus`、`EliteHealthGrowth`。第一幕扩展图第 9 层的必经精英无额外血量。第二、三幕从每幕第二场精英起固定为 +20%、+40%、+60%…… |
| Boss 生命增强 | 开，`EnableBossHealth`。三幕分别为 10、15、20，对应 `ActOneBossHealthBonus`、`ActTwoBossHealthBonus`、`ActThreeBossHealthBonus` |

百分比填 0～200 的整数。ModConfig 的恢复默认按钮重置界面里的主要设置。设置从下一局起生效，当前局续档时读取该局快照。关闭扩展地图时仍可独立开启血量与涅奥设置。高级权重继续通过 JSON 修改。调试时可开启 `LogCheckpoints` 记录全局楼层、本幕楼层和地图坐标。

七列模式在三幕探索段增加通向两侧的路线。第一幕宝箱层汇到必经精英。第二幕黄金罗盘是居中的 25 房间固定路线，必经精英在第 8、16 层。第 7 层商店、第 15 层休息点可在精英战前补给。已生成的黄金罗盘地图随存档保留。

第三幕黄金罗盘走独立的 23 层直线。第 8、14、19 层为精英，前一层各有火堆。第 2、4、16 层为小怪，第 6、17 层为商店，第 11 层为宝箱，第 12 层为道中先古，其余探索房是问号。第 21 层火堆后直接连续挑战两只 Boss。关闭额外先古时，第 12 层改为普通战斗。

第一、二幕可走单 Boss 出口或继续打多只 Boss。普通双 Boss 路线的中间房默认是弱怪 20%、商店 30%、火堆 40%、精英 10%。打赢中间的弱怪或精英，每组常规三张卡牌奖励保底两张升级，第三张有 25% 概率升级。黄金罗盘走独立固定路线。第三幕两只 Boss 直接相连，首战前有火堆。已生成的旧地图沿用存档中的路线。

三幕离开开幕先古后的第一排都是普通战斗。第二、三幕的旧档如果还没选本幕第一间房，读档时也会更新这一排。第三幕第 8 层放置必经精英，第 7 层至少有一个与它直连的火堆。第三幕普通地图在后半幕安排一只可选精英，并保留绕行路线。多精英难度的第三幕后半段放置六只可选精英。

新生成的第三幕在第 11 层放置固定宝箱，第 12 层放置第二个先古。旧图沿用原有位置。

第二、三幕的第二个先古在进房时恢复各自已损生命的 30%。开幕和道中先古都可选择带金币图标的「我不稀罕！」，额外恢复最大生命的 30%（向上取整，最多回至满血），并获得 50～75 金币和 4 点最大生命。按钮显示实际治疗点数、金币和最大生命。道中先古进房时确定诅咒结果：第二幕道中有 50% 概率触发诅咒，在该房已领取诅咒或选了「我不稀罕！」，第三幕道中都免除该诅咒。联机按每位玩家自己的选择和战绩结算。

第二、三幕的先古从各位置符合条件的已解锁候选中等概率抽取。涅奥只在第一幕，达孚只在第二、三幕的道中候选池里，和其他符合条件的先古等权。候选足够时四个位置互不重复。已生成的开幕先古和已访问的道中先古沿用旧档记录。第二幕开幕的特兹卡塔拉可以提供黄金罗盘。开启罗盘地图选项时，第三幕开幕的特兹卡塔拉也可以提供。从道中诺奴佩普手中拿到毛皮大衣时，最多随机标记先古之后的 8 个普通怪房，标记房的敌人以 1 点生命开战。

Rewind 列表显示全局楼层。第二、三幕可用本幕之前已走过的房间数加本幕楼层来找记录。可在 Rewind 自己的设置中调整保留数量。

同时使用 RandomVision 时，道中毛皮大衣的地图预览使用和领奖相同的抽选规则，标记只出现在先古之后的普通怪房。

## 种子筛选

在单人自定义开局里选好角色，按 **Ctrl+Shift+F6**。public-beta 有模式下拉框时请选择标准模式。面板按当前进阶、解锁进度和扩展地图配置筛选，快捷键可在面板里换成其他 F 键组合。四个先古位置分别支持多选，留空表示任意。路线条件包括第一幕三 Boss、第二幕单 Boss 出口，以及第一幕前 8 层同一路线兼有商店和火堆。第三幕黄金罗盘条件表示开幕为特兹卡塔拉且已启用罗盘地图，仍需在游戏中选到遗物。

每次最多检查 2,000 个种子并显示 5 个匹配结果，搜索可以取消。结果中的第三幕道中先古以经过第二幕道中先古为前提，路线按领取罗盘、藏宝图等奖励之前的地图计算。点击「使用种子」会填入原版种子栏，开局仍由玩家确认。

## English

Install `Install/mods/SpireRecharted/` in the game's `mods/` directory. Move any previous FiveColumnSpire folder outside `mods/` before launching. Copy your previous `settings.json` into the new folder to retain custom weights. With RitsuLib or ModConfig, open **Settings → Mods → Spire Recharted**. The master switch applies to the next run. Integer percentages range from 0 to 200. The top bar previews up to three reachable Boss encounters in Acts I and II. Lava Rock grants two additional relics for each Act I Boss on an expanded map.

## 双版本构建

```powershell
./build-steam.ps1 -Branch main -GameDir 'C:/path/to/Steam-main-v0.111.1'
./build-steam.ps1 -Branch beta -GameDir 'C:/path/to/Steam-public-beta-v0.114.0'
dotnet run -c Release --project tests/SeedTests.csproj
```

用 PowerShell 7 运行构建脚本。脚本校验 Windows 游戏发布信息和程序集哈希，分别生成两套输出。加 `-BuildOnly` 可以只编译和准备文件。离线测试直接运行共享的地图和数值源码。

## 创意工坊版本提示

Steam 默认正式分支 v0.111.1 请安装 **main** 包。使用 public-beta v0.114.0 请安装 **beta** 包。每个游戏安装只放一份。联机时所有人使用相同分支及安装包。

Use **main** for Steam's default v0.111.1 branch, or **beta** for public-beta v0.114.0. Install one package per game installation. Everyone in co-op should use the same branch and package.

The extra Ancients in Acts II and III heal 30% of missing HP on entry. Both opening and extra Ancients offer “I don't need it!” It heals another 30% of max HP and grants 50–75 Gold and 4 max HP. Healing rounds up and cannot exceed max HP. The Act II extra Ancient rolls the curse on entry at 50%. Receiving the curse or declining the extra Ancient's reward in Act II exempts you from the curse in Act III.

Darv is eligible for the extra Ancient encounter in Acts II and III, with the same weight as every other eligible Ancient. Act III's opening Tezcatara can offer Golden Compass when its map option is enabled. The relic creates a straight, 23-floor Act III route with Elites on floors 8, 14, and 19, each immediately preceded by a Rest Site.

Press **Ctrl+Shift+F6** in a solo Custom Run to search seeds with your selected character, Ascension, progress and map settings. On public-beta, choose Standard in the mode dropdown. Filter Ancient slots or route features, then click **Use seed** to fill the native seed field. Start the run when ready.

[测试报告](TEST_REPORT.md) · [已知问题](KNOWN_ISSUES.md)

