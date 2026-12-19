# DNF-Server-86-Version

一个从零编写的《地下城与勇士》日服 Act.86 版本服务端。

本项目以 .NET 10 重新实现 Act.86 客户端所需的服务端逻辑，目标是让这一版本的客户端在自建环境里完整、稳定地跑起来：登录、选角、城镇、地下城、组队、交易、活动和决斗场等核心玩法都在服务端按客户端协议实现。
项目同时整理了一套协议与玩法知识库，记录每个结论的来源和证据，方便后来者继续研究。

> 本项目是非官方的爱好者作品，仅供学习与技术研究，与游戏版权方无任何关联。
> 仓库不包含游戏客户端或任何游戏资源，运行时需要你自行准备合法持有的客户端与 `Script.pvf`。

## 已实现的玩法

| 方向 | 内容 |
| --- | --- |
| 角色成长 | 创建与删除角色、经验与升级、技能、转职与觉醒、外观与装扮、称号与成就 |
| 地下城 | 普通地下城与难度解锁、疲劳值、死亡与复活币、虚弱状态，以及深渊、各类塔和异界等特殊副本 |
| 掉落与奖励 | 怪物掉落、通关翻牌、袖珍罐、礼包与魔盒 |
| 物品与背包 | 背包、仓库与账号金库、装备强化与增幅、分解、合成、副职业制作 |
| 商店与交易 | 点券商城、NPC 商店、秘密商店、玩家面交与个人商店、拍卖行与金币寄售 |
| 契约与会员 | 黑钻会员，以及霸王、达人、成长、晶之、遗忘、魔王等契约 |
| 社交 | 组队与匹配、聊天与全服广播、好友、公会、结婚与婚房 |
| 其他系统 | 任务、邮箱、宠物、决斗场与 PVP |
| 运营活动 | 由 GM 后台统一托管开关与排期的限时活动，目前已接入数十个 |

各系统的详细规则和完成程度见 [业务领域注册表](knowledge/domains/index.md)。

## 项目特点

- **单进程、跨平台**：游戏服务、登录网关和 GM 后台运行在同一个程序里，提供 Windows 和 Linux 自包含发布包，无需另装 .NET。
- **开箱即用的数据存储**：默认使用 SQLite，数据库就是程序目录下的一个文件；版本升级附带数据库迁移工具，迁移前自动备份。
- **网页版 GM 后台**：查询账号与角色、发送官方邮件、发放点券、管理活动排期和每日补给，所有操作留有审计记录。
- **有据可查的协议研究**：每条协议结论都附带逆向证据，按业务域整理，可以从协议号反查到对应玩法。

## 快速开始

1. 从 [Releases](https://github.com/Gloria-GK-406/DNF-Server-86-Version/releases) 下载对应平台的压缩包并解压。
2. 把 `Script.pvf` 放到 `Data/Pvf/Script.pvf`，或用环境变量 `PVF_ARCHIVE_PATH` 指定位置。
3. 按需开启服务。游戏服务、登录网关和 GM 后台默认都是关闭的，可在 `appsettings.json` 中修改，也可以用环境变量开启，例如：

   ```bash
   Networking__Enabled=true GmWeb__Enabled=true ./Dfo.Server.Host
   ```

   Windows 下运行 `Dfo.Server.Host.exe`。
4. GM 后台默认地址为 `http://127.0.0.1:18081/gm/`。

部署地址、端口、登录网关令牌、管理员初始化和版本升级等完整说明，见 [服务端发布与运行手册](Document/server-ci-release.md)、[登录网关接口](Document/GateApi.md) 和 [GM 后台手册](Document/gm-web-admin.md)。

## 配套项目

客户端补丁与登录器在独立仓库中维护，目前均为私有仓库：

- [DNF-JP-86-ClientHack](https://github.com/Gloria-GK-406/DNF-JP-86-ClientHack)：客户端补丁与调试研究
- [DNF-JP-86-Launcher](https://github.com/Gloria-GK-406/DNF-JP-86-Launcher)：Windows 登录器

## 参与开发

从源码构建需要 .NET 10 SDK；GM 后台前端需要 Node 22。

```bash
dotnet build Server/86JP.Server.slnx
dotnet test Server/86JP.Server.slnx
```

动手修改代码之前，请先阅读 [`AGENTS.md`](AGENTS.md)，里面有项目结构、分层约定和按任务分类的阅读入口。主要目录如下：

| 目录 | 内容 |
| --- | --- |
| [`Server/`](Server/) | 服务端源码与测试 |
| [`Web/gm-admin/`](Web/gm-admin/) | GM 后台前端 |
| [`Tool/`](Tool/) | PVF 探查与修补、数据库迁移、发布打包等工具 |
| [`protocol/`](protocol/README.md) | 客户端协议的逆向结论与证据 |
| [`knowledge/`](knowledge/INDEX.md) | 业务规则与架构规范 |
| [`CodeWiki/`](CodeWiki/README.md) | 源码项目地图与请求路径导航 |

## 开源协议

本项目采用 [GNU Affero General Public License v3.0](LICENSE)（`AGPL-3.0-only`）开源。
修改、二次开发本项目，或者用它对外提供服务（包括架设服务器），都须依照该协议向用户提供对应的完整源代码。
