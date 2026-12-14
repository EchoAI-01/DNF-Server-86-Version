# 旧资料定位

[台账](ledger.tsv)记录一次迁移的去向。按文件名或原路径搜索，查看 `target_path` 指向的现行专题。任务和输出按目录汇总，未逐篇登记。日常修订无需刷新台账。

## 取回原文

- 服务端仓库的完整迁移前版本为 `eacd6d2797318ef9acf926cf1ac6019a2e47a135`。在仓库根执行下列命令即可离线检索，包含已退役的附件、脚本、实机记录以及原有相对链接。需要全文搜索时限定历史路径，避免混入日常检索。
- 工作区的顶层资料留在 `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/`，子目录证据按原工作区路径查。工作区资料不属于服务端 Git 历史。
- 先前的本地备份 `E:/Project/DNF/Backups/docs-retired-202612/server-repo/` 对应整理起点 `2aa0330ad` 的 3,401 个旧文件。后续主线补入契约插件等内容，按上面的 Git 版本查全。

```powershell
git show "eacd6d279731:Document/Architecture.md"
git -c core.quotepath=false ls-tree -r --name-only eacd6d279731 -- Docs Document
git grep -n -F "成长契约" eacd6d279731 -- Document
```

旧文中的历史链接固定到迁移前版本。无网络时取链接中提交号后的仓库相对路径，配合 `git show` 读取。浅克隆需先取得对应提交。原文只用于溯源，当前实现和实机结论分别查[知识库](../INDEX.md)和[协议库](../../protocol/catalog.md)。

## 台账口径

`server-docs` 和 `server-document-root` 相对仓库根，`workspace-document-root` 相对工作区根。前两列共同定位来源。建议分类与动作保留初次清点结果，实际处理看状态、去向和备注。`migrated` 表示已提取结论，`retired` 表示原文归档，均不表示实机验证通过。发布手册和仍被引用的证据继续保留原路径。
