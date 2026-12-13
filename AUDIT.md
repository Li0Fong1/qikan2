# ImperialAutocracy 全量隐患清单

标记：✅ 已修复并构建通过 ｜ 🔴 待修（按优先级） ｜ 🟡 待观察 ｜ ➕ 可新增

## 一、稳定性与防卡退

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 元数据全表线性扫描 | IAMetaBehavior | 每次读写 O(2.4万)；改为内存索引，O(1) |
| ✅ | 授职入口未统一 | IAOfficials / IAKaoCheng / IAInstitution / IAPolitics / IASanGong / IAMilitary | 每次授职先走 StripAllOfficials 摘净旧职，再写新职，杜绝兼职与有官无俸 |
| ✅ | 直接改宗族残留 | IAClan.MoveClan | 改族后调用引擎 OnHeroRemoved/OnHeroAdded 刷新 Clan.Heroes 缓存；全部直赋已收敛到此入口 |
| ✅ | 裸索引与槽位越界 | IAJail / IAHarem | 均已加 idx 上下界校验与空行保护 |
| 🟡 | 反射依赖 | IAClan / IAPatches / IAPlayerPower / IASongNames | MoveClan 依赖 Clan 私有增删回调，已全部 try-catch；引擎升级需复验 |
| ✅ | 引擎回调未兜底 | IAMenu | Cond/Act/Text 全部 try-catch，未发现冒泡路径 |

## 二、数据一致性

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 空值/关标记写档 | IA.SetMeta / IA.SetFlag | 改为删键，清掉 jinshi=0 1064 条、office2 空值 1178 条 |
| ✅ | _entries 为 null | IAMetaBehavior | 读档补空表，防整系统静默瘫痪 |
| ✅ | 快照跨档覆盖 | IAMetaBehavior | 按 UniqueGameId 分文件 |
| ✅ | 死键残留 | 全局 | born / courtpost / waiei / wedto / pol_next / tianzi / milseljie 已停写，并在读档自愈时统一清除 |
| ✅ | 旧固定名快照 | 模块根目录 | ia_meta_snapshot.b64 已删除 |

## 三、经济与数值

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 账本 Set 覆盖 Add | ImperialCabinetBehavior | salary/hubu 改 Add，Dynasty 那笔不再被覆盖 |
| ✅ | 欠俸标志日内被抹 | IABudget | 移到日界统一清 |
| ✅ | 无王国时停摆 | ImperialCabinetBehavior | IABudget.BeginDay 提到王国门槛之前，失国也照常归档与清欠俸标志 |
| 🟡 | 职官志日发金 | IAOfficials | 每日约 2784 金，需按官职品级复核是否过高 |
| ✅ | 重复发俸历史 | Cabinet / Dynasty | IsCabinetSalaried 闸门保留，逻辑上已无重发路径 |

## 四、职权与人事

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 三套罢官不一致 | StripAllOfficials | 统一为一处全键清除 |
| ✅ | 双重结算 | IADuty / IAKaoCheng / IAOfficials | 名册去重 + 分支剥离 |
| ✅ | 封臣也领朝堂钱 | 各日结 | 统一 IsRuler 门槛 |
| ✅ | 巡抚/太守授职不摘旧职 | IAProvinces / IAKaoCheng / IAInstitution | 授职前统一 StripAllOfficials，旧任所/品级一并清除 |
| ✅ | 军职授罢刷权望 | IAJunZhi / StripAllOfficials | 统一罢官出口也调用 IAJunZhi.Strip，按 jzpow 扣回权望并清军阶 |
| ✅ | 官员不实管城镇 | IAKaoCheng.SyncGovernor | 到任守令写入引擎 Town.Governor，替换领主兼任；去职收回；每日自愈防城易主被改派 |
| ✅ | 伙伴混入宗籍 | IAClan | 新增 IsCompanion：宗籍判断、归宗候选、家族落位、夺宗计数、藩王候选全部排除伙伴；SafeChangeClan 拒绝把伙伴并入本家 |
| ✅ | 门客/进士双登记 | IAInstitution / ImperialCabinet | 既 MoveClan 入宗又 AddCompanion：同人同时出现在族谱与伙伴两处。改为只登伙伴名册 |
| ✅ | 伙伴契约被误摘 | IAClan.HealCompanionCaches | 旧逻辑按 Clan.Heroes 全量摘契，等于把门客/进士并进家族；改为只给血亲与配偶摘契 |
| ✅ | IsCompanion 判定过宽 | IAClan | 以 IsWanderer 判伙伴会误伤新造外戚/辅臣；改为只认 CompanionOf |
| ✅ | 成婚不入宗 | IAClan.JoinFamilyByMarriage | 配偶先解伙伴契再正式入族；婚配、纳妃、选秀均走此路径 |
| ✅ | 伙伴不算帝党 | IAPolitics.Classify | 伙伴挂 CompanionOf 即视为本家，归入帝党 |
| ✅ | 行省不可见 | IAEmpire / IAProvinces | 国情行新增「行省 N · 巡抚 M/N」；内廷入口改名「行省与巡抚」，空省时给出立国提示 |
| ✅ | 一键升级占第一屏 | ImperialSystemBehavior / IAEmpire | 御用天资入口从城镇/城堡/村庄首屏移除，收进内廷庶务 |
| ✅ | 一键授官补不满 | IAInstitution.OneClickStaffing | 去掉一次只补 3 职的限制；并联军府枢密/殿前、行省巡抚、郡守县令佐贰，一键补满所有空缺 |
| ✅ | 朝堂要务不可点 | IAEmpire | 待办逐条可点直达：奏折→朝会、灾害→内政财税、缺守令→职官志、缺官→朝廷制度、欠饷→锦衣卫、储君→储君页、宫闱→后宫；鸿胪寺/太史馆移入内廷庶务腾出行位 |
| ✅ | 百官名册乱序 | ImperialDynastyBehavior.OfficialListLine | 按 office2 官阶升序排列：丞相/大将军 → 尚书/都督 → 郡守/校尉 → 县令 → 加官；同阶文先武后，再按姓名 |
| ✅ | 缉贪没有处置选择 | IAJinyiwei | 点人名不再直接查抄，改为进入处置页：查抄革职／下狱问罪／罢官为民／申饬留用／免于追究 |
| ✅ | 岁末罢贪留残键 | ImperialCabinetBehavior | 只清 office2 会留下 kcf/dep/bu 等键占席；改为走 StripAllOfficials 全清 |
| ✅ | 幽灵巡抚 | IAProvinces.AutoAppoint | 旧任已失位但 xunfu_ 键仍在，先 StripXunfu 再授新抚，防幽灵领俸 |
| ✅ | 幽灵官全局自愈 | ImperialCabinetBehavior.RepairOrphanOffices | 每日检查「office2 已空但还挂职位键」的人，一律按去职清干净，修复所有只清半截的路径 |
| ➕ | 皇恩浩荡 | IAEnGao | 军府 → 藩镇旧制 → 皇恩浩荡：单独升军职（免军功、受员额）、晋节加兵权、赐军功 500、赐精兵 100（受队伍上限），全操作空值兜底 |
| ✅ | 节度使领七城 | IAProvinces | 城镇每七座划一镇（向上取整），附属城堡就近归属；疆土增减自动重划、补授；节度使从二品，日结治民、收镇课、补守军，战时逐城增防、被围驰援；考成按忠诚/治安/繁荣/兵备加权，优异加叙、劣者记过 |
| ✅ | 节度使领复检 | IAProvinces | 已修：易主城池不再被治理或驰援；俘虏不得遥领；旧「行省」镇名改名后不再撞名；繁荣归一化修正；自动补授改为一次预取中央任命名单，避免每日卡顿 |
| ✅ | 一键铨叙仍留空位 | IAInstitution / IASanGong / IAMilitary | 三公九卿硬卡爵位致白身全被拒，改为一键时破格；人才池不足按需开恩科，每次至多 16 人；枢密/殿前无将时依宋制以文臣充任；郡县补授计入完成数 |
| ✅ | 考成只记数不落地 | IAProvinces | 节度使连劣三考即实罢去职，连优三考即实加军职一等；不再只累加 kcneg |
| ✅ | 巡抚等同郡守 | IAProvinces | 巡抚改为从一品；到任后整省日结（忠诚/治安/繁荣/省课/守军），并每日自主辟署本省缺员一员 |

## 五、军事

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 守军/商队白领军功 | IAJunZhi | 排除非野战部队与部属 |
| ✅ | 军团残键 | IAArmy | Disband 清 iawait_/ordarmy |
| ✅ | 夺节到 0 不解军权 | IAMilitary | 清军号并解散队伍归兵源池 |
| ✅ | 玩家队伍自动补兵 | IADuty / IAOfficials | 兵部与军师不再向玩家队伍投兵，改拨京师守军与民兵；玩家兵力只由本人招募增加 |
| ✅ | 据点兵力越限 | IA.AddMilitia / IADuty.AddGarrison | 民兵城镇 400、城堡 300；守军以队伍上限为准；只挡增长，不砍已超上限的存量 |
| ✅ | 藩镇队伍越限 | IAClan.FillTroops | 补兵至 36 且不超队伍自身上限；玩家队伍一律跳过 |
| ✅ | 军团兵额与兵源池失真 | IAMilitary.Reconcile | 每日清掉已不存在之军的 army/cmdparty 残键，池额收敛上限；拨兵/裁兵/夺节本就双向记账 |
| ✅ | 爵不逾勋 | IARanks | 已按 XunLevelOf 设爵位上限 |
| ✅ | 宣战缺交战校验 | IAForeign | 菜单 Cond 与 DoDeclareWar 内部均校验未交战 |

## 六、后宫与继承

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 可册多名皇后 | IAHarem | 中宫唯一校验 |
| ✅ | 逐妃不离宗 | IAHarem | 清位号/恩宠/外戚键 |
| ✅ | 裁决金不足仍清事件 | IAHarem | 先校验后清事件 |
| ✅ | 多皇后历史数据 | IAHarem | 每日 RepairSingleQueen：只留首位皇后，其余降贵妃 |

## 七、外交

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 只算前 6 国 | IAForeign | 改为全部契约国 |

## 八、界面与文案

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 顶层菜单括号副标题 | IAEmpire | 22 处已精简为纯名称 |
| ✅ | 选项括号解释 163 处 | IAMenu | 统一在 IAMenu.StyleText 收口：全角括号转「·」分隔，动态与静态标签一并清洗 |
| ✅ | 通知刷屏 | 全局 | 同文 30 秒去重 + 琐事每 10 秒至多 2 条 |
| ✅ | 长列表无分页提示 | IADuty / IAOfficials / IAProvinces | 22 处翻页项统一为「上一页 · 第 x/y 页」 |
| ✅ | 国都失守无法重定 | ImperialDynastyBehavior | 国都不再属本家即清空国都键；「定都 · 迁都于此」不再要求已建国，随时可重定 |
| ✅ | 空状态文案 | 各菜单 | IAMenu.StyleText 统一清洗，界面不再出现括号说明 |

## 九、可新增（精简）

| 标记 | 项 | 说明 |
|---|---|---|
| ➕ | 度支七日趋势 | 已有 bd_hist 七日流水行 |
| ➕ | 军职晋升进度 | ✅ IAJunZhi 择人行显示「还差 N 军功」 |
| ✅ | 生成英雄重名 | IAHeroNames.Stamp 落名查重，撞名顺延加字 |
| ✅ | 朝堂要务提示 | IAEmpire.TodoLine 顶部最多三条，其余折成「另 N 项」 |
| ✅ | 官员到任倒计时 | 履职页「在途 第 N 日」，按授职日 kcday / zgday 计算 |
| ✅ | 考成自动递补 | 考成后逐级补缺：高位由下一级在任官升任，最低两阶以白身充任并进入官员序列 |
| ✅ | 武职员额强制收敛 | IAJunZhi | 太尉 1 / 都统制 2 / 统制 4 等严格卡员额；手动授职、皇恩授职、按功叙职、日结前后均校验；读档即裁、进入军职页再裁、新增「整饬员额」一键裁撤；员额按本国实员计（宗族、伙伴、本国领主），「现任 N 人」显示真实数，外国领主不占名额 |
| ✅ | 后宫恩宠实化 | IAHarem | 恩宠直接决定成孕概率与皇子皇女资质（魅力/管理/统御随生母恩宠与位分加成）；外戚求官按恩宠授郡守/县令/县丞，入真实俸禄与考课；求官事件只由恩宠≥40者发起；久不临幸恩宠自行消退 |
| ✅ | 党争实化 | IAPolitics | 廷议显示「拥 X%／阻 Y%」，反对党势力压过支持方可封驳议案；荐举任命可被敌党阻挠留中；「中旨独断」改为真正执行议案（劾罢/授官/施政/军费）并强推 |
| ✅ | 爵位食邑实化 | IARanks | 封号取实封据点；食邑月入改为按实封城镇繁荣计算（四成归受封者、六成入国库），封地易主则食邑随绝，未实封者无食邑之入；百官总览与爵位行显示实封 |

## 十、实机 QA（2026-12-04）

实际启动游戏读档，逐页检查朝廷制度 / 爵位 / 择人授职 / 朝堂党争 / 军府，并结合 `mod.log` 的运行数据修复：

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 藩镇兵额一刀切 36 | IAClan | 实机 `SELFTEST cmd-party` 显示 206 军全部 `men=36`。改为按爵位等级 + 食邑繁荣计算兵额（城堡七折），并由 `IAMil.DailyTick` 每日补足战损；藩王统御/管理随爵位成长，队伍上限由 36 提升（总管上限 16700→49700） |
| ✅ | 恩科无限造人 | IAKaoCheng | 根因：`AssignSeat` 授职即清 `jinshi` 功名，每任一名官就永久少一名进士，系统只能不断开恩科。改为功名永存，是否在任由 `kcf` / 京职判定；并新增全朝进士上限 180，复用旧员优先 |
| ✅ | 失地任所残留 | IAKaoCheng | `EnsureFiefs` 校验 `kcf` 是否仍属本国，失城则收回任所、保留官阶回待选池；`WardenPool` 不再把失地官员当成在任 |
| ✅ | 郡县图籍全显示「守缺」 | IAInstitution | `Governor` 回退到 `kcf+office2=2` 的郡守，一键铨叙任命的郡守现在正确显示为守，太守税赋加成也真正生效 |
| ✅ | 爵位菜单多行换行 | IAInstitution / IARanks | 实机每等爵位占 2~3 行。压缩为「男 功60 邑300户 俸10」单行；总览改「封爵 侯4 伯28 子89 男47」 |
| ✅ | 军府状态与军名册换行 | IAMilitary | 状态行去掉重复的皇权/兵源，军名册去掉参赞与节钺明细（点开详页看），无节者不再显示「兵36/0」 |
| ✅ | 后宫/党争/择人行换行 | IAHarem / IAPolitics / IAInstitution | 后宫状态与妃嫔行压成单行；党争「党首/怨望」改「首/怨」；择人页范围行去掉「点此切换」与重复页码 |
| ✅ | 日志刷屏 | ImperialCourtBehavior / ImperialCabinetBehavior | `SELFTEST cmd-party` 由 395 行改为 1 行汇总；`StripAllOfficials` 仅在确实清掉官职时记录 |
| ✅ | 六部/内阁换行与括号说明 | ImperialCabinetBehavior | 六部状态改「六部在任 N/6 · 户金 礼心 兵募 工城 刑贪 吏考」；大学士/侍郎/招揽/调遣行去掉括号与冗词，单行显示；择人页页码去重 |
| ✅ | 百官履职换行 | IADuty | 「名·职（地）｜在途第N日｜职责｜政绩」压成「名 职 地 在任/途N日 政N」，一屏能看更多人；页脚改「官 N 到X 途Y · 页」 |
| ✅ | 考成/节度使换行 | IAKaoCheng | 考成状态、官员行、简派守令、移镇状态全部压成单行；考等改「上考/中考/下考/未考」 |
| ✅ | 锦衣卫换行 | IAJinyiwei | 密查城池/诸侯状态、城塞与领主行、诏狱/大索、缉贪行去掉长句与括号，单行显示 |
| ✅ | 一城双封 | IAClan | `KinEnfeoff` 新增「一藩一主」校验：同一据点已有藩王时拒绝再封，避免食邑双领与总督互夺 |
| ✅ | 队将无限膨胀 | IAJunZhi | 实机 `SELFTEST junzhi` 显示队将 1057 人（在军仅 511），远超总兵 7649 所需。改为「一队五十人」动态员额（总兵/50，最低 24），并纳入超编裁撤；部将以上维持固定员额 |
| ✅ | 外戚只挂虚职 | IAHarem | 外戚入朝原先只写 `office2`，郡县图籍查无任所。新增 `IAKaoCheng.AppointVacant`，按恩宠补郡守/县令/县丞实缺，并显示任地；无缺时才保留职名候补 |
| ✅ | 州镇/百官换行 | IAProvinces / IAOfficials | 节度使状态与州镇行、百官总览状态与衙门行去掉长句、括号和职责说明，压缩为单行 |

## 十一、2026-12-05 17:20~ 代码审计（满屏旗号 + 新系统复核）

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 门客/进士部曲旗帜满屏 | IAPatches.ShouldHide / EnforceHiddenParties | 旧规则只认 `ia_cmd_*`；实机存档解包证实另有 297 支 `CharacterObject_*_party_*`（CreateBasicHero 建英雄后引擎自动建队），米白鸟旗即这批人。改为两类 id 恒隐，仅军团主帅保留旗号 |
| ✅ | 引擎把可见性写回 true | IAPatches.PatchVisibilitySetter | 可见性模型 postfix 只让引擎「跳过重算」，挡不住入城/出城/战斗/编组的直接写回；新增 `MobileParty.IsVisible` setter 前缀，隐藏队伍的 true 一律改写成 false（setter 有方法体不会被 JIT 内联） |
| ✅ | 四裔王国跨档状态 | IAForeignKingdoms / SubModule | `_done` 与 `FiefOwners` 都是进程级静态；换档后新战役不建王国、据点却绑到旧 Campaign 的 Clan 实例。新增 `Invalidate()` 并在每次 SetupBehaviors 调用；`_done` 改为全部执行成功后才置位 |
| ✅ | 四裔族长直赋宗族 | IAForeignKingdoms.EnsureKingdom | `head.Clan = c` / `mate.Clan = c` 不刷新 `Clan.Heroes` 缓存，旧族仍枚举、新族查不到；改走 `IAClan.MoveClan` |
| ✅ | 四裔王国无主 | IAForeignKingdoms.EnsureKingdom | 王室族长战死后 RulingClan 仍挂死人，情报页/外交会读空；改为按全部氏族挑第一位有活族长者 |
| ✅ | 城门兜底空引用 | IAWorldExpansion.Fix | `GatePosition` 反射字段缺失时 `_gatePos.SetValue` 会抛 NRE，连带跳过整段修复；加 null 守卫 |
| 🟡 | 旗帜补丁的第三层兜底 | IAPatches | getter 补丁已被证明会被 JIT 内联绕过，现靠「模型 postfix + setter prefix + 时点强制」三层；若引擎直接写 `_isVisible` 字段仍需补渲染层（当前版本未见此路径） |
| 🟡 | 白名单覆盖 | IAPatches.HiddenPartyHeroes | 按档清空后只由 HideCompanionParties 补；门客若不在 Clan.Heroes/Companions 列表则不补，但 id 规则已覆盖主要路径 |
| 🟡 | 四裔村庄归属 | IAForeignKingdoms / IAWorldExpansion | `FiefOwners` 只映射 town/castle，村庄继承主城归属；若引擎未继承，新村庄会留在占位族 |
| 🟡 | 日志节流跨档 | IASettlementGuard._logged | 静态 HashSet 换档不清，只影响日志打印，不影响功能 |
| 🟡 | 私有字段反射依赖 | IAWorldPatches / IAWorldExpansion / IATeleportGuard | 依赖 `SettlementComponent._owner`、`Settlement.<GatePosition>k__BackingField`、传送行为私有 List；引擎升级需复验 |
| 🟡 | 四裔王都缺失 | IAForeignKingdoms.EnsureKingdom | `Settlement.Find(sp.Towns[0])` 为空时仍 InitializeKingdom，home 为 null；当前 XML 完整，属防御性待观察 |

## 十二、实机操控 QA（2026-12-05 17:40~）

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 读档后卡死在雪地加载画面 | IAExpandLoad | **真凶找到（2026-12-06）**：saveauto2 的 8/8 次读档全部在 `Settlement.Deserialize` 内抛 NRE（堆栈 `Clan.OnFortificationRemoved ← Town.ChangeClanInternal ← Settlement.Deserialize_Patch2`），异常沿 `MBObjectManager.LoadXml` 抛穿后其后所有据点被 not-ready 摘除，世界残缺 → 3D 地图构建挂死；成功读档的运行（18:53/21:23 载 1653 部队档）零异常。此前「存档自身损坏」的结论不成立——是 12-05 03:22 新挂的 ExpandLoad 钩子在翻转 NewCampaign 语义后触发 owner 恢复块（该块只在非 SavedCampaign 语义下执行），半反序列化的 Town 尚无 Settlement 链接/BoundVillages，缓存维护解引用即炸。修复：①`Clan.OnFortificationAdded/Removed` 加前置守卫，据点处于半反序列化状态一律跳过缓存维护；②新据点反序列化异常不再向上传播（少一个据点远好于废掉整个读档） |
| ✅ | 存档定性更正 | — | saveauto2（1967 部队）非「自身损坏/过载」：14:51~18:43 八次读档均在同一点挂死且都先抛 ExpandLoad EX；saveauto1（1869 部队）与 1653 档（saveauto3 或 IA_PRE_WORLD_TEST）全程无异常。修复 ExpandLoad 后 saveauto2 预期可正常读档 |
| ✅ | 每档自愈数字 141 复活 + 187 置兵 | IAClan | 18:54/21:23 两次相同数字，中间无存档，属「读档自愈按需重跑」而非死循环；与早间 0+7 的差异源于两次运行载入的是不同存档（1869 vs 1653），非 DLL 回归 |
| ✅ | 新 DLL 部署 | IAExpandLoad | 2026-12-06 10:00 编译部署：900608B，SHA256 前16 `57664a4ae52465f5`；bak_loadfix 为修复前版本；LauncherData.xml 已同步 |

## 十三、部队膨胀与满屏徽章根治（2026-12-06 11:10）

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | 部队总数膨胀 1967（原版约 200~300） | IAClan.RepairAll | 根因：旧政策「无队族人一律配 ia_cmd_ 队伍」×「族人战死→读档复活」循环，每次读档给复活族人新配部队。实锤：威武军一处堆积 370 支、冀州 92 支；saveauto1→saveauto2 一个存读循环净增 98 支。部队越多，读档反序列化、每小时可见性扫描、AI 寻路、徽章渲染全部线性变贵——「加载慢」与「徽章密密麻麻」同源 |
| ✅ | 闲置家人停发新队 | IAClan.RepairAll.place | 改为「扶正不建队」：复活/字段修复照旧，人无队居家（引擎原生行为，族人留据点、百科可见）；只有藩王（有封地，走藩地自愈路径）与有节军职者保有队伍 |
| ✅ | 闲置部队存量收敛 | IAClan.DisbandIdleFamilyParties | 读档自愈末尾一次性解散：本家无藩镇、无节、不隶军团、非御营的族人部队全部 DestroyPartyAction 解散；保留藩王/军职/军团成员。预期把总数压回接近原版水平 |
| ✅ | 米白旗回潮（CharacterObject_*_party_* 可见） | IAPatches.ShouldHide | 12-05 曾以「隐藏导致读档卡死」为由回退该恒隐规则——真凶实锤为 IAExpandLoad NRE（AUDIT 十二），规则被冤枉。现已恢复：`CharacterObject_` 前缀部队恒隐（军团主帅除外） |
| ✅ | 读档自愈建队可见窗口 | IAClan.GiveVassalParty | 隐藏只在读档/每小时两时点扫描，自愈刚建出的队伍要等下一整点才隐——「一进游戏满屏徽章」的窗口期。改为建队当下 `IsVisible=false`（setter 补丁持续拦住引擎写回） |
| ✅ | 新 DLL 部署 | — | 2026-12-06 11:17：901632B，SHA256 前16 `e30fb29658ba4826`；LauncherData.xml 同步 |

## 十四、2026-12-06 全量复审（丢失修复追回 + 静态状态跨档清查）

背景：12-05 一天的「回退-再改-再回退」把多份已完成的修复回滚掉了。本轮以日志+代码逐项比对 AUDIT 声称状态与源码实际状态，追回全部丢失修复，并新扫一遍静态跨档状态。

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | IsVisible setter 补丁被冤枉摘除 | IAPatches.Apply | 12-05 以「导致读档卡死」为由注释掉 `PatchVisibilitySetter()`。日志平反：8/8 卡死运行（setter 开/关皆有）均先抛 ExpandLoad EX；且 21:23 成功读档属于 19:14 启动进程（patches=5，同进程幂等短路未重打日志）——setter 与卡死无关。已重新启用：入城/出城/战斗直接写回 true 的路径重新被闸住，「建队即隐」才能真正站住 |
| ✅ | 四裔王国跨档状态无失效入口 | IAForeignKingdoms | AUDIT 十一节声称的 `Invalidate()` 在回退中丢失：FiefOwners 持有旧 Campaign 的 Clan 实例、_done 挡住新档建国。已补回 Invalidate() 并接入 SetupBehaviors |
| ✅ | _done 提前置位 | IAForeignKingdoms.Ensure | 异常后永不重试（12-05 审计项丢失）。改为全部执行成功后才置位 |
| ✅ | 四裔族长直赋宗族 | IAForeignKingdoms.EnsureKingdom | `head.Clan = c` 直赋不刷新 Clan.Heroes 缓存（12-05 审计项丢失）。改走 IAClan.MoveClan |
| ✅ | 王室无活族长仍挂 RulingClan | IAForeignKingdoms.EnsureKingdom | 12-05 审计项丢失。改为按全部氏族挑第一位有活族长者 |
| ✅ | 据点护栏日志去重集跨档 | IASettlementGuard._logged | 新增 Invalidate() 并在读档时清空，新档问题不再被旧档键挡住 |
| ✅ | 城门修复连带跳过港位修复 | IAWorldExpansion.Fix | `_gatePos` 反射字段缺失时 SetValue 抛 NRE 被 catch 吞掉，同块内的港位修复随之跳过。加 null 守卫，两项独立 |
| ✅ | 考成属员缓存未随档清 | IAKaoCheng._subCache | 持有旧 Campaign 的 Hero 引用。InvalidateSubjects() 接入 SetupBehaviors |
| 🟡 | 已知不改（风险>收益） | IAClan 婚配单边绑定 Spouse / IAPolitics EnsureSnap / IATick 静态字典（有 ResetAll）/ IAMenu 文本回退 | 维持 11-30 审计结论：改动引入引擎簿记风险大于收益 |
| 🟡 | 静态状态清查结论 | 全局 | 逐一核对：IA.MetaCache/IAPick/IAClan._destroyedIds/IADuty/IAForeign/IAOfficials/IAJail/IAInstitution._jxCache/IAEquip(_pool 每档 Reset)/IAMapVisual(按 Scene 键)/IATick(ResetAll) 均已有失效路径；IADevJump 仅 probe.on 门控的开发工具；IA.NotifySeen 仅快讯去重无功能影响 |
| ✅ | 新 DLL 部署 | — | 2026-12-06 11:55：902144B，SHA256 前16 `8970906c0d73b107`；bak_fullaudit 为修复前版本；LauncherData.xml 已同步 |

## 十五、2026-12-06 17:10 现存问题全审 + 主动修复

用户指出「不要等我说一个修一个」。本轮不实机、纯静态审计（编译 + Windows 事件日志 + mod.log + rgl_log + 反编译 + 存档解剖），发现并修以下问题：

| 标记 | 项 | 位置 | 说明 |
|---|---|---|---|
| ✅ | **读档必崩（14:57 CLR20r3，最新 DLL 上）** | IAExpandLoad.GuardFiefCache | 新路径：`MBObjectManager.PreAfterLoad → Town.PreAfterLoad → Clan.OnFortificationAdded` NRE。此前只守卫 `Settlement.Deserialize` 期间（InNewPath），PreAfterLoad 阶段 Clan 的 `[LoadInitializationCallback] OnLoad → InitMembers()` 尚未执行，`_fiefsCache/_settlementsCache` 为 null，引擎 `.Add` 崩。修：反射取两缓存字段，守卫里就地补建 `MBList<Town>/MBList<Settlement>` 再放行原方法——比直接 return false 更正确（后者会让 Clan.Fiefs 永久为空，税赋/封地判断全错） |
| ✅ | 解散队伍误伤参战部队 | IAClan.DisbandIdleFamilyParties | 12-04 实机 NRE：`DestroyPartyAction → MapEventSide.RemovePartyInternal → FieldBattleEventComponent.OnRemoveInvolvedParty`。修：解散前排除 `mp.MapEvent != null` 的队伍 |
| 🟡 | **加载慢：已定量归因，部分非 mod 可控** | — | rgl_log 时间线：14:55:20→14:56:06 启动器 46s；14:56:22→14:57:02 主菜单视频/窗口失焦 26s（引擎与人工交互，mod 无从优化）；游戏真正加载 14:57:03→14:57:12 约 9s。读档 12:04:02→12:04:28 的 26s 空档是引擎反序列化 58MB 存档，期间 mod 抛 30 次 `ExpandLoad EX`（据点半初始化，异常被吞）。存档解剖：3431 个唯一 `CharacterObject_*`（1122 个近期 ID>70000）、1967 支部队、2.4 万条元数据——体型本身就是加载、寻路、可见性扫描线性变贵的根源 |
| 🟡 | 造人上限名义存在但存档仍堆积 3431 角色 | IAKaoCheng.MaxJinshi / IAInstitution.CreateScholar | 进士上限 180 在 `JinshiAlive()` 里按 flag 计，但 `PromoteTroopToHero`（行伍擢升）与后宫/外戚/四裔造人不受该上限约束；这些 ID 无法从存档文本反查前缀（引擎另编 CharacterObject_ 号）。待后续按 hero meta 归因后再决定是否设总量闸——本轮不动，避免误删玩家角色 |
| 🟡 | AUDIT 覆盖缺口 | 本文件 | 十二~十四节未覆盖 12-06 新增的 `IAAutoload / IASettlementGuard / IAPartyVisibilityBehavior / IAForeignKingdoms`，本表已补齐主要项 |
| ✅ | 新 DLL 部署 | — | 2026-12-06 17:20：904704B，SHA256 前16 `21a7b91570b765df`；LauncherData.xml 同步 904704；本轮修复**未实机验证**（用户规则：不主动实测） |

## 十六、2026-12-09 满屏部队徽章根治 + 读档缓存盲区补全

用户反馈「满屏米白徽章修不好了」，本轮专攻该问题（未实机，用户规则：不主动实测）。

**证据链（推翻此前"已修复"的判断）**：
- 用户截图（米白盾牌+黄箭头，标签"XX的部队"）拍于 12-06 凌晨——那时 `ShouldHide` 尚未恢复 `CharacterObject_` 前缀规则，所以截图反映的是旧 DLL，不能证明当前 DLL 无效。
- `mod.log` 12-06 12:04:02 `visibility enforce(load): total=1967 hidden=550`，12:04:28 session 同为 550——当前 DLL 已隐藏 550 支（旧版仅 253），规则确实生效。
- 12:04:29 `disbanded 269 idle family parties` 后队伍数 1967→1697、hidden 550→285，被解散的正是被隐藏的闲置家臣队，属预期。
- 存档解剖：`ia_cmd_` 470 + `CharacterObject_*_party_*` 338 = 808 支应隐队伍；引擎 `FindNextUniqueStringId` 可能改写 id，纯前缀判定有漏网风险。

| 标记 | 项 | 位置 | 修复 |
|---|---|---|---|
| ✅ | 隐藏判定太窄，漏网队伍成满屏徽章 | IAPatches.ShouldHide | 由「只看队伍 id 前缀」升级为双判据：`队伍id前缀(ia_cmd_/ia_lordp_/CharacterObject_)` **或** `首领英雄id前缀(ia_/CharacterObject_)` **或** 家臣名单。覆盖 id 被引擎改写但英雄仍是 mod 造的队伍；玩家主队、玩家亲帅军团主帅恒显 |
| ✅ | 新建队伍到下一整点存在可见窗口期 | IAPartyVisibilityBehavior | 挂 `CampaignEvents.TickEvent`，每 30 tick 节流调 `EnforceHiddenParties("frame")`，把漏网可见队伍按回 false（幂等）。原先只想挂 IADevFrame，但那是 DevMode-only 钩子，正式游戏不运行——已撤回改到无条件注册的 behavior |
| ✅ | 读档缓存盲区（17:20 修复不完整） | IAExpandLoad | `Clan.OnFortificationAdded` 内部还会碰 `Clan._villagesCache` 和 `_kingdom.OnFortificationAdded`（Kingdom 的 fiefs/towns/settlements/villages 四缓存），读档期同为 null。全部加反射 FieldRef 就地补建，彻底闭合 PreAfterLoad 路径 |
| ✅ | frame 扫描日志刷屏 | IAPatches.EnforceHiddenParties | frame 时点仅在 hidden 数变化时记一行 |
| ✅ | 新 DLL 部署 | — | 2026-12-09：906240B，SHA256 前16 `f426bec75bffdbbb`；LauncherData.xml 同步 906240；**未实机验证** |

**仍存在的已知问题（未动，需用户确认才处理）**：
- 🟡 造人无总量闸：存档 3431 角色、1967 部队、58MB，加载慢的体量根源；进士上限 180 只管 jinshi flag，行伍擢升/后宫/四裔造人不受限。清理旧角色有误删风险，本轮不动。
- 🟡 `IAArmy.cs` 54 处、`IAClan.cs` 47 处空 `catch { }`，吞异常增加定位难度。

## 十七、2026-12-10 存档体量止血（用户要求「设计方案并执行」）

用户要求主动设计并执行存档膨胀/加载慢方案。原则：**零误删**——不删任何已有角色/队伍，只封顶增量。

**体量实证**：saveauto2.sav 压缩后 9.45MB（原版 save006 5.7MB，仅 1.7 倍），解压流 58MB；唯一 CharacterObject 3431（>50000 的 mod 造角色约 2198）、部队 1967。26s 读档空档瓶颈是**对象数量**而非文件体积。

| 标记 | 项 | 位置 | 方案 |
|---|---|---|---|
| ✅ | 自动造人无统一上限 | IAInstitution.MakeScholar | 所有自动取士（恩科/贡士/国子监考校/枢密补授）统一入口加硬闸 `ScholarHardCap=900`。判据用 `CountModHeroes()`（id 前缀 ia_/CharacterObject_ 的活英雄）而非 jinshi flag——旧档大量造人未打 jinshi，只数 jinshi 闸形同虚设。旧档立即封顶止血，已有角色一个不删；每 100 次拦截记一行日志 |
| ✅ | 家臣建队无上限导致 1967 支部队 | IAClan.GiveVassalParty | 建队前检查 `MobileParty.All.Count >= 700` 则不再新建。人照封、官照任，只不额外配队；已有队伍一律不动。四裔开局建队（一次性）不加闸避免误伤 |
| — | Flatten 元数据去重 | IAMetaBehavior | 核查后已有空值剔除，无冗余可去，不改（避免引入新风险） |
| — | 手动科举 HoldExam→CreateScholar | IAInstitution | 刻意不加上限：玩家花 gold、90 天一次，是需要保留的正常玩法 |
| ✅ | 新 DLL 部署 | — | 2026-12-10：906752B，SHA256 前16 `c27002d76f533501`；LauncherData 同步；未实机验证 |

**未做（需用户点头）**：深度清理已有的 2198 个 mod 角色。误删风险高（可能是玩家养的官/后宫/藩王），本轮绝不自动清。若要清，须按 hero meta 归因 + 备份存档 + 列名单确认，单独走一轮。
