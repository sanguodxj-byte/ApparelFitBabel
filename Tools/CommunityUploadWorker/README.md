# UniversalApparelCrossFit 社区参数上传中转服务部署指南（Cloudflare Worker）

玩家在游戏内点击「一键上传至社区」时，模组会将增量 JSON POST 到你的 Cloudflare Worker，由 Worker 校验参数范围、限流后调用 GitHub API 自动创建 Issue（模组本体不包含任何密钥）。

## 3 分钟部署步骤

### 1. 创建 GitHub Fine-Grained Token
1. 打开 GitHub → **Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token**。
2. **Repository access**：仅选择 `UniversalApparelCrossFit` 这一个仓库。
3. **Repository permissions**：只勾选 **Issues → Read and write**（其余全部保持 No access）。
4. 生成并复制 Token。

### 2. 部署 Cloudflare Worker
1. 编辑本目录下的 `wrangler.toml`，把 `GITHUB_OWNER` 和 `GITHUB_REPO` 改成你的 GitHub 用户名和仓库名。
2. 在本目录执行：
   ```powershell
   npx wrangler login
   npx wrangler secret put GITHUB_TOKEN
   npx wrangler deploy
   ```
3. 部署成功后终端会输出类似 `https://universal-apparel-crossfit-submit.<你的子域>.workers.dev` 的地址。

### 3. 填入模组配置（无需重新编译 DLL）
打开 `Common\CrossFitProfiles\submit_config.json`，将 `workerEndpoint` 改为：
```json
{
  "workerEndpoint": "https://universal-apparel-crossfit-submit.<你的子域>.workers.dev/submit"
}
```
随后同步到 Steam 工坊即可生效。

### 4. （可选）一键审核自动合并进 `tuning_overrides.json`
将 `github-action-merge-tuning.yml` 复制到你的 GitHub 仓库的 `.github/workflows/merge-tuning.yml`。
以后收到玩家提交的 `community-tuning` Issue 时，你审核无误只需给 Issue 打上 **`approved`** 标签，GitHub Actions 就会自动把它深度合并进 `Common/CrossFitProfiles/tuning_overrides.json` 并关闭 Issue，拉取仓库后直接推送工坊即可。
