# Universal Apparel Cross-Fit（通用服装适配）

Zero-texture runtime mesh vertex deformation framework for RimWorld 1.6 / 1.7 that enables cross-race apparel fitting across profiled Humanoid Alien Races (HAR) mods.

零贴图运行时网格顶点形变框架，支持 RimWorld 1.6 / 1.7 下各 HAR 异种族之间的跨种族服装适配。

## 适配范围

原版人类（`Human`）穿第三方模组服装时，沿用原版和 HAR 的穿戴判定、贴图及网格。CrossFit 不会主动放开或禁止这种穿法。异种族穿本体、官方 DLC 或其他模组的服装仍按原设置适配。依据穿戴者的种族和服装 Def 的来源判定，异种族沿用原版体型名不受影响。

## 主要特性 / Features
- **零贴图体积**：仅内置体型轮廓、版型类别和局部数值参数，不包含任何上游种族贴图。
- **种族颗粒度开关**：在 Mod 设置中可按单个种族实时开启或关闭适配，关闭后完整退回原版 / HAR 穿戴限制、贴图与网格逻辑。
- **跨种族自动选版**。在同件服装完整的成人版型中比较三向轮廓。原生同体型保留原图，特殊参数只作用在指定目标。
- **分区顶点变形**。腰线、胸背、领口和裙摆分别适配，局部保形计算只在生成缓存网格时运行。
- **Agent 离线精调**。普通模式只需启用适配。旧调参和导出工作台保留在开发者模式，旧存档的用户设置继续生效。详见 [适配与离线检查](Tools/AGENT_FITTING.md)。

## 社区参数同步 / Community Tuning Workflow
- 中转服务源码与部署说明位于 `Tools/CommunityUploadWorker/`。
- 仓库已内置 `.github/workflows/merge-tuning.yml`：审核带 `community-tuning` 标签的 Issue 无误后打上 `approved` 标签，即可自动合并进 `Common/CrossFitProfiles/tuning_overrides.json`。
