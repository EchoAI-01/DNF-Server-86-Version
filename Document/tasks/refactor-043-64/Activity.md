# Activity

- 实时核对 #64、归档 #683 的正文、评论及时间线，两单均无评论。归档 [PR #397](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/397) 将准入收回现有规则服务，[PR #672](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/672) 建立四条渠道的胶囊成交消耗及未售退回差异。以本仓派工基线为现状。
- 工作区根的 `Document` 等路径映射到共享目录。仅在本工作树内实体 `DNF-Server-86-Version/Document` 和 `Server` 写入任务文件。
- 对照现有四处记录变换，保留原调用位置及事务。应用属性时保留完整 `ItemSnapshot`，零值走替换分支。
- 拆堆需要多件可同槽容纳。真实胶囊模板上限为 1，拆堆用例使用测试限定的普通消耗品并走真实服务端结算。
