# 服装适配:巴别塔（Apparel Fit: Tower of Babel）

Zero-texture runtime mesh vertex deformation & community authoring framework for RimWorld 1.6 / 1.7 that enables cross-race apparel fitting across Humanoid Alien Races (HAR) mods.

零贴图运行时网格顶点形变与社区共建框架，支持 RimWorld 1.6 / 1.7 下各 HAR 异种族之间的跨种族服装适配。

## 架构边界：仅使用时 vs 制作与上传时
- **仅使用时（运行时）**：完全不读取任何贴图像素、不做启动扫描或穿衣自动识别。运行时只查静态规则表（`race_profiles.json`、`fit_rules.json`、`tuning_overrides.json` 及本地已保存规则）并生成缓存变形网格。
- **玩家制作与上传时（独立工作台）**：仅当玩家主动打开「制作与社区上传」工作台点击提取或调参时，才按需生成新种族-体型的纯数值轮廓、绑定第三方服装包（`1 packageId → 1 源种族`）及静态版型/切分元数据，并支持一键上传至社区仓库自动合并。

## 优先匹配服装 → 逐步回退规则
- **源种族归属**：`apparelOwner[单件服装]` → `pkgToRace[服装模组包]`（`1 包 → 1 族`）→ 原版/官方 DLC `"Human"`（原版人类穿第三方模组服装始终保持原生直通不接管）。
- **参数匹配与回退层级**（同一层级内玩家本地优先于内置库）：
  1. `apparel[服装].byTargetRace[目标种族].bodyTypes[具体体型]`（单件服装 × 目标种族 × 具体体型）
  2. `apparel[服装].byTargetRace[目标种族].default`（单件服装 × 目标种族默认）
  3. `apparel[服装].default`（单件服装跨种族全局默认）
  4. `races[目标种族].bodyTypes[具体体型]`（目标种族 × 具体体型通用回退）
  5. `races[目标种族].default`（目标种族全局默认回退）
  6. 纯三向数值轮廓选版（`FitRules.Select`）与分区保形求解（`FitSolver.Build`）

## 社区上传与自动合并 / Community Workflow
- 中转服务源码位于 `Tools/CommunityUploadWorker/`（支持 Schema v3 单叶节点与 Schema v4 新种族/服装包数值砖块 + 全 5 级回退规则校验）。
- 仓库内置 `.github/workflows/merge-tuning.yml`：审核带 `community-tuning` 标签的 Issue 无误后打上 `approved` 标签，即可自动合并进 `Common/CrossFitProfiles/`。
