# 服装适配与 Agent 精调

玩家无需安装 Python、模型或网络服务。运行时读取 Common/CrossFitProfiles 下的三份数据，并在首次需要某组网格时求解。旧的数值微调仍走 ProfileDatabase 的优先级。fit_rules.json 的分区修正独立于社区上传文件。

## 适配方向

第三方模组服装穿到 Human 时原样交给原版和 HAR。该方向不参与自动选版、调参、顶点变形或预览。旧的目标参数保留在数据中，不会启用该方向。所有异种族目标仍按原规则处理。离线目录中本体和官方 DLC 的来源种族都是 Human。批量审计默认选用 Axolotl/Thin 作为目标，来自 Axolotl 的衣服则改用 Ratkin/Thin。

## 数据流

- race_profiles.json 保存每个种族实际拥有的体型和三向轮廓。抽取器会读取 HAR 具体的成人 BodyType 和同包种族的服装后缀。修改来源时复核新增、消失的体型和 skipDeform 差异。
- fit_rules.json 的 garments 按服装 Def 名区分上衣、外套、披风、硬甲和连衣裙。默认上衣省略存储。没有标准后缀的完整三向服装可指定 sharedSource。cuts 按源体型给出南、东、北三个透明断开处的归一化 Y，只用于目标没有独立腿部的情况。
- targets 以 服装Def/目标种族/目标体型 为键。preferredSourceBodyType 必须在原服装已有版型中。方向字段是 south、east、north，west 复用 east 并镜像。方向内支持 neckWidth、shoulderWidth、chestWidth、waistWidth、hipWidth、hemWidth、hemLength、frontDepth、backDepth 和 regionStiffness，默认倍率 1。neckOffset 按贴图高度计算，正数朝下。anchorDelta 按躯干长度移动腰线。只有看过原始衣摆和袜子接缝后，才为特定无腿目标标记 pelvisEnd 和 hemArc，两者分别按源躯干高度和贴图高度计算。
- 版型选择在获取穿戴图时完成，网格使用相同的实际源体型。硬甲、衣摆和中央装饰通过权重近似保形。网格仍为 20×24 单元，UV 采样集中在躯干。位置及 UV 可由其他模组通过原有的 TryGetDeformedMeshInfo 查询。

## 开发机离线流程

使用 .NET 10 SDK、RimWorld 1.7 实际程序集、Python 3、Pillow、NumPy 和 OpenCV。脚本沿用工作区的 Steam、Workshop、原版贴图库和 RimPreview 路径。输出仅进入本项目的 QA 和 Source 构建目录。以下命令在项目根目录运行。

```powershell
python -B Tools/fit_assets.py --catalog
python -B Tools/fit_apparel_tuning.py --tag proposal
python -B Tools/fit_preview.py QA/AgentFit/proposal.json QA/AgentFit/ReviewNew
```

首条命令生成 QA/AgentFit/assets.json 和 catalog.json，后者是待核对的类别建议。更新类别时保留已经验收的 targets。默认搜索原版到异种族及异种族互穿样例，也可用 --defs Apparel_Duster,Apparel_Parka --targets Alien_Destrier/Hulk,Mugirl/Female 或 --targets all。仅有完整三向素材的成人版型参与搜索。缺方向、缺源图或无法解析的项目记录在 assets.json 的 unresolved 中。

Agent 应查看 RimPreview 每页四向 PNG 和 GIF，依次比较原穿法、自动选版结果及精调候选。检查领口、开襟、背部、侧缘、下摆、连续图案和前后层。空间覆盖损失与开口误封分别计算，数值只用于筛选。拒绝出现锐角、过度压扁或悬空部件的候选。对通过的候选，把对应 proposal 合入 fit_rules.json 的 targets，按需局部修正，重新运行 --final 复核写入后的真实结果。搜索工具不直接写入发布参数，也不覆盖用户配置。

```powershell
python -B Tools/fit_preview.py QA/AgentFit/proposal.json QA/AgentFit/ReviewApplied --final
dotnet build Source/UniversalApparelCrossFit -c Release
dotnet Source/FitProbe/bin/Release/net10.0/FitProbe.dll "$PWD" "D:\Steam\steamapps\common\RimWorld" check
dotnet Source/FitProbe/bin/Release/net10.0/FitProbe.dll "$PWD" "D:\Steam\steamapps\common\RimWorld" catalog
```

fit_engine 会重新编译候选，核对探针引用的 DLL 哈希。check 检查合成形变、零强度、镜像、选版、已配置例外与底边回归。catalog 使用本地素材索引，枚举所有异种族目标，验证面朝向和 UV。重新提取后须同步重建索引。旧版固定源对照脚本保持指定版型，实际自动选版请使用 fit_preview.py 或 audit_vanilla_on_races.py。

## 验证范围

离线预览回放编译后的网格、索引和 UV，采用不受光照的 alpha 合成。使用统一躯干坐标，不包含头发、头像、地图光照、动态 HAR 补丁、材质遮罩或游戏内层级重排。离线硬度由样例显式提供，游戏使用装备属性及年龄计算。几何通过不代表画面通过。侧面高度不对称、四向独立图和连体袜装仍需逐件检查。
