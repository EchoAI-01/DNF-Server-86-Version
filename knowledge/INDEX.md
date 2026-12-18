# Knowledge Base Index

> 本文件由 `knowledge/scripts/build-index.py` 自动生成，请勿手工编辑。

## 状态概览

- 文档总数：**42**（架构规范：10，业务领域文档：32，业务域数：14）

| 状态 | 数量 |
| --- | ---: |
| `active` | 41 |
| `draft` | 1 |
| `stub` | 0 |
| `deprecated` | 0 |

## 常用入口

- [资料库说明](README.md)
- [业务领域注册表](domains/index.md)
- [协议反查表](protocol-map.md)
- [旧文档迁移台账说明](migration/README.md)
- [协议权威目录](../protocol/catalog.md)

## 架构与跨领域规范

| ID | 标题 | 状态 | 代码入口 | 更新日期 |
| --- | --- | --- | --- | --- |
| `architecture.overview` | [服务端架构与工程规范总览](architecture/README.md) | `active` | `Server/src/`, `Tool/ProjectReferences`, `Tool/DbMigrate` | 2026-12-17 |
| `arch.client-reversing-and-vmp-guide` | [A21 客户端逆向、壳层与 VMP 流水线指南](architecture/client-reversing-and-vmp-guide.md) | `active` | `protocol/patterns/game-receive.md`, `protocol/patterns/data/probes/a21-census-anchors.md`, `protocol/game/server-to-client/NOTI-0x000D.md` 等 4 项 | 2026-12-14 |
| `arch.executor-persistence` | [执行器数据库路径、读缓存与持久性规范](architecture/executor-persistence.md) | `active` | `Server/src/Dfo.Server.Persistence/Database/SqliteLedger.cs`, `Server/src/Dfo.Server.Persistence/Database/SqliteOwnerCache.cs`, `Server/src/Dfo.Server.Persistence/Database/SqliteResidentRows.cs` 等 8 项 | 2026-12-17 |
| `arch.inventory-and-asset-core` | [新版背包底座、统一资产赋予与副职业架构](architecture/inventory-and-asset-core.md) | `active` | `Server/src/Dfo.Server.Application/Inventory`, `Server/src/Dfo.Server.Application/ExpertJobs`, `Server/src/Dfo.Server.Application/Sessions` 等 5 项 | 2026-12-13 |
| `arch.layering-and-feature-guide` | [分层架构、领域建模与新功能接入规范](architecture/layering-and-feature-guide.md) | `active` | `Server/src/Dfo.Pvf`, `Server/src/Dfo.Server.Data`, `Server/src/Dfo.Server.Abstractions` 等 11 项 | 2026-12-18 |
| `arch.networking-and-protocol-slices` | [传输帧、协议切片与失谐边界规范](architecture/networking-and-protocol-slices.md) | `active` | `Server/src/Dfo.Server.Networking`, `Server/src/Dfo.Server.Networking/Framing`, `Server/src/Dfo.Server.Networking/Runtime` 等 5 项 | 2026-12-13 |
| `arch.ops-and-release-pointers` | [构建、测试、运维与工作区发布索引](architecture/ops-and-release-pointers.md) | `active` | `Server/src/Dfo.Server.Host`, `Server/src/Dfo.Server.HttpApi`, `Server/src/Dfo.Server.GmWeb` 等 6 项 | 2026-12-13 |
| `arch.performance-measurement` | [性能测量规范与上游对照](architecture/performance-measurement.md) | `active` | `Tool/ThroughputLab` | 2026-12-17 |
| `arch.pvf-and-gm-tooling` | [PVF 内容索引、定时任务与 GM/玩家工具链](architecture/pvf-and-gm-tooling.md) | `active` | `Server/src/Dfo.Pvf/PvfListIndex.cs`, `Server/src/Dfo.Server.Infrastructure/Content/PvfItemPathView.cs`, `Server/src/Dfo.Server.Infrastructure/Content/PvfEntryLifecycleContentSource.cs` 等 13 项 | 2026-12-13 |
| `arch.runtime-and-clock` | [宿主运行时、执行器、时钟与周期规范](architecture/runtime-and-clock.md) | `active` | `Server/src/Dfo.Server.Host`, `Server/src/Dfo.Server.GameServer`, `Server/src/Dfo.Server.Application/Execution` 等 22 项 | 2026-12-17 |

## 业务领域

| 域目录 | 标题 | 状态 | 文档数 | 关联协议 |
| --- | --- | --- | ---: | --- |
| `activities` | [活动系统总览](domains/activities/README.md) | `active` | 2 | `0x0010`, `NOTI-0x0015`, `0x001E`, `NOTI-0x0023`, `0x002C` 等 40 条 |
| `auction` | [拍卖行与金币寄售总览](domains/auction/README.md) | `active` | 1 | `NOTI-0x00A9`, `0x00B6`, `0x00B7`, `NOTI-0x00B7`, `0x00B8` 等 12 条 |
| `character` | [角色、经验、技能与外观总览](domains/character/README.md) | `active` | 4 | `NOTI-0x0002`, `0x0003`, `0x0004`, `0x0005`, `0x0006` 等 56 条 |
| `contracts` | [契约系统总览](domains/contracts/README.md) | `active` | 2 | `NOTI-0x000E`, `0x0012`, `NOTI-0x0023`, `NOTI-0x0024`, `NOTI-0x0025` 等 17 条 |
| `creature` | [宠物系统](domains/creature/README.md) | `active` | 1 | `NOTI-0x000E`, `0x002C`, `NOTI-0x0061`, `0x0064`, `NOTI-0x0064` 等 17 条 |
| `drops` | [掉落、翻牌与开罐总览](domains/drops/README.md) | `active` | 3 | `NOTI-0x000E`, `0x0015`, `0x001B`, `CMD-0x001B`, `NOTI-0x001D` 等 22 条 |
| `dungeon` | [地下城与副本域总览](domains/dungeon/README.md) | `active` | 4 | `NOTI-0x0005`, `0x0009`, `NOTI-0x000E`, `0x000F`, `0x0010` 等 109 条 |
| `guild-social` | [公会、结婚婚房与社交](domains/guild-social/README.md) | `active` | 2 | `NOTI-0x000C`, `0x0011`, `NOTI-0x003D`, `NOTI-0x0040`, `NOTI-0x0041` 等 161 条 |
| `inventory` | [背包与物品总览](domains/inventory/README.md) | `active` | 6 | `NOTI-0x0002`, `NOTI-0x000D`, `NOTI-0x000E`, `0x0012`, `0x0013` 等 103 条 |
| `mail` | [邮箱系统总览](domains/mail/README.md) | `active` | 1 | `NOTI-0x000E`, `0x001E`, `CMD-0x001E`, `0x005E`, `0x005F` 等 14 条 |
| `party-p2p` | [组队、匹配与 P2P](domains/party-p2p/README.md) | `active` | 2 | `CMD-0x0001`, `NOTI-0x0001`, `0x0002`, `NOTI-0x0002`, `NOTI-0x0007` 等 46 条 |
| `pvp` | [决斗场与 PVP 系统总览](domains/pvp/README.md) | `active` | 1 | `NOTI-0x0007`, `0x000A`, `0x000B`, `NOTI-0x000B`, `NOTI-0x000E` 等 57 条 |
| `quest` | [任务系统总览](domains/quest/README.md) | `active` | 1 | `NOTI-0x000E`, `NOTI-0x0015`, `0x001F`, `NOTI-0x001F`, `0x0020` 等 21 条 |
| `shop` | [商城系统总览](domains/shop/README.md) | `active` | 2 | `NOTI-0x0007`, `NOTI-0x0008`, `0x000A`, `0x000B`, `NOTI-0x000E` 等 56 条 |
