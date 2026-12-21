# 将 GitHub 发行版同步到 Gitee

[GitHub Actions 同步记录](https://github.com/qiap/TiaPortalSourceBridge/actions/workflows/sync-gitee.yml) · [Gitee 发行版](https://gitee.com/qapqapqap/TiaPortalSourceBridge/releases)

## 发布新版本

1. 在 GitHub 准备 `vX.Y.Z` 标签及 Release 草稿。把下面三份文件附到同一份草稿，版本号与标签一致。以 `v4.22.0` 为例，文件是 `TiaPortalSourceBridge-4.22.0-Setup.exe`、`TiaPortalSourceBridge-4.22.0-Portable.zip` 和 `SHA256SUMS.txt`。
2. 确认校验文件含这两个软件包的 SHA-256 和文件名，点击 **Publish release**。单独推送分支、推送标签或上传构建产物不会发布软件。
3. 在 **Actions → Sync release to Gitee** 查看结果。日志列出对应提交、三个文件的 SHA-256 和 Gitee 下载页。脚本按发布标签取源码，不会把尚未发布的 GitHub 主分支改动提前推送到 Gitee。
4. Gitee 的源码压缩包由标签自动生成。安装版和便携版直接取自 GitHub 发行版，不重新打包。新建发行版时沿用标题、说明和预发布标记。

## 出现异常时

- 发布事件触发后，如果附件还未就绪，会分次等待共最多 220 秒。每天 02:37 UTC 另有一次补查，检查最近 7 天内发布的版本（最近 100 条记录内）。这也能补上由 GitHub 内置令牌创建、没有触发新工作流的发布。调度可能延迟。
- 手动补传时，在 **Actions → Sync release to Gitee → Run workflow** 选择 `main`，填入准确标签。默认只检查，取消 `dry_run` 后再次运行才会写入。相同文件不会重传，现有发行说明保持原样。中断后可按原标签重跑。
- 已有的同名附件内容不同、标签指向不同对象、分支分叉或校验不符时，工作流报错并保留现场。核对来源后决定如何处置。修正已发行的软件时，建议另发新版本。旧版重跑不会回退主分支。
- 同步只推送对应标签及可快进的 `main`，不清理 Gitee 独有分支、标签或文件，不执行双向同步。Gitee 附件逐个上传，若中途出错，网页可能暂时只显示部分文件。

## 维护授权

在 [Gitee 私人令牌](https://gitee.com/profile/personal_access_tokens) 中使用仓库级令牌，只选 `qapqapqap/TiaPortalSourceBridge` 和 `projects`，保留平台必选权限。在 [GitHub Actions 仓库密钥](https://github.com/qiap/TiaPortalSourceBridge/settings/secrets/actions) 中使用名称 `GITEE_TOKEN`。到期或撤销后在此更新，再手动运行一次。不要把令牌放进源文件、命令行参数、URL、日志或聊天。

## 本地核验

需要 Python 3.10 及以上版本和 Git。以下操作不写入远端。

```sh
python tests/test_sync_gitee.py
python scripts/sync_gitee.py --tag v4.22.0 --verify
```

第一条命令在临时 Git 仓库中模拟发布。第二条从两站公开下载文件，对比标签、提交和哈希，无需密钥。

参考 [GitHub 发布事件](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#release)、[GitHub 内置令牌的事件限制](https://docs.github.com/en/actions/concepts/security/github_token) 和 [Gitee OpenAPI](https://gitee.com/api/v5/swagger)。
