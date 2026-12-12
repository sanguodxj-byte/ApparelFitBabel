# Universal Apparel Cross-Fit（通用服装适配）

Zero-texture runtime mesh vertex deformation framework for RimWorld 1.6 / 1.7 that enables cross-race apparel fitting across profiled Humanoid Alien Races (HAR) mods.

零贴图运行时网格顶点形变框架，支持 RimWorld 1.6 / 1.7 下各 HAR 异种族之间的跨种族服装适配。

## 主要特性 / Features
- **零贴图体积**：仅内置轻量轮廓数值参数（`Common/CrossFitProfiles/race_profiles.json`），不包含任何上游种族贴图。
- **种族颗粒度开关**：在 Mod 设置中可按单个种族实时开启或关闭适配，关闭后完整退回原版 / HAR 穿戴限制、贴图与网格逻辑。
- **游戏内实时微调与社区共创**：内置参数微调工作台，支持按种族 / 体型 / 单件服装及三朝向微调偏移与缩放，并支持导出增量 JSON 或一键上传至社区 Issue。

## 社区参数同步 / Community Tuning Workflow
- 中转服务源码与部署说明位于 `Tools/CommunityUploadWorker/`。
- 仓库已内置 `.github/workflows/merge-tuning.yml`：审核带 `community-tuning` 标签的 Issue 无误后打上 `approved` 标签，即可自动合并进 `Common/CrossFitProfiles/tuning_overrides.json`。
