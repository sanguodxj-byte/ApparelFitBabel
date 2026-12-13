# 服装适配:巴别塔（Apparel Fit: Tower of Babel）

Zero-texture runtime mesh vertex deformation & community co-building framework for RimWorld 1.6 / 1.7 that enables cross-race apparel fitting across Humanoid Alien Races (HAR) mods.

零贴图运行时网格顶点形变与社区共建框架，支持 RimWorld 1.6 / 1.7 下各 HAR 异种族之间的跨种族服装自动配对与网格适配。

## 适配范围

原版人类（`Human`）穿第三方模组服装时，沿用原版和 HAR 的穿戴判定、贴图及网格，本模组不会主动接管这种穿法。异种族穿本体、官方 DLC 或其他模组的服装按设置自动适配。依据穿戴者的种族和服装模组包的源种族判定，异种族沿用原版体型名不受影响。

## 主要特性 / Features
- **零贴图体积**：仅记录 25 行归一化体型轮廓、版型类别和局部数值参数，不包含、不保存、不上传任何上游种族或服装像素贴图。
- **未知种族与服装包运行时自动配对**：
  - 启动时对未内置的新 HAR 种族自动提取三向躯干与下肢数值轮廓（自动剥离烘焙尾巴/翅膀等外延块），缓存在本地 `Config/ApparelFitBabel/AutoExtractedCache.json`（贴图比例变更时按几何哈希自动刷新）。
  - 按 **`1 模组包 → 1 源种族`** 规则自动绑定第三方服装包（同包种族直绑 → HAR `raceRestriction` / `<modDependencies>` 母种族绑定 → 通用人类比例服装包回退），并在首次穿戴时自动识别版型、分离鞋靴透明切分线与连裤袜分叉裁切（`legToBean`）。
- **种族颗粒度开关**：在 Mod 设置中可按单个种族实时开启或关闭网格适配，也可单独恢复某个种族的原生穿戴限制。
- **跨种族自动选版与分区变形**：在同件服装成人版型中比较三向几何轮廓，腰线、胸背、领口和裙摆分区保形映射，网格按参数键缓存复用。
- **巴别塔社区共建与一键云端热同步**：
  - 所有玩家均可在 Mod 设置打开 **「微调与社区共建」** 工作台，按单种族 + 单体型 + 单件服装微调偏移/缩放，或一键上传本地自动提取的新种族与服装包轮廓（Schema v3 / v4）。
  - Mod 设置内置 **「同步巴别塔云端库」** 按钮，手动点击即可从 GitHub 拉取最新经审核合并的社区规则库并游戏内热重载生效（优先级：`玩家本地微调 > 云端同步/内置精调库 > 本地自动提取缓存`）。

## 社区参数同步 / Community Co-Building Workflow
- 中转服务源码与部署说明位于 `Tools/CommunityUploadWorker/`（支持 Schema v3 微调参数与 Schema v4 新种族/服装包数值砖块校验）。
- 仓库内置 `.github/workflows/merge-tuning.yml`：审核带 `community-tuning` 标签的 Issue 无误后打上 `approved` 标签，即自动校验并合并进 `Common/CrossFitProfiles/`（`race_profiles.json`、`fit_rules.json`、`tuning_overrides.json`）。
