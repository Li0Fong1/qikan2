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
