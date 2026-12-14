---
id: arch.client-reversing-and-vmp-guide
title: A21 客户端逆向、壳层与 VMP 流水线指南
layer: architecture
domain: architecture
status: active
protocols:
  - NOTI-0x000D
  - NOTI-0x000E
  - NOTI-0x000F
code_roots:
  - protocol/patterns/game-receive.md
  - protocol/patterns/data/probes/a21-census-anchors.md
  - protocol/game/server-to-client/NOTI-0x000D.md
  - protocol/game/server-to-client/NOTI-0x000E.md
evidence:
  - DNF-JP-86-ClientHack/Docs/a21-reversing-pipeline.md
  - DNF-JP-86-ClientHack/Docs/a21-vmp1-handler-enumeration.md
  - DNF-JP-86-ClientHack/Docs/a21-vmp1-instruction-set.md
  - DNF-JP-86-ClientHack/Docs/a21-crt-layer.md
  - DNF-JP-86-ClientHack/Docs/a21-ei4-bytecode.md
  - DNF-JP-86-ClientHack/Docs/a21-tls-runtime.md
  - DNF-JP-86-ClientHack/Docs/clean-exe-section-removal.md
  - DNF-JP-86-ClientHack/Docs/differential-crossmodule-fixups.md
  - DNF-JP-86-ClientHack/Docs/themida-api-wrapper-recovery.md
  - DNF-JP-86-ClientHack/Docs/wrapper-eligibility-census-results.md
  - DNF-JP-86-ClientHack/Docs/wrapper-rewrite-trampoline-plan.md
  - DNF-JP-86-ClientHack/Docs/a21-vmp1/vmp1-8.md
  - DNF-JP-86-ClientHack/Docs/a21-vmp1/vmp1-9.md
  - DNF-JP-86-ClientHack/Docs/a21-vmp1/vmp1-10.md
  - DNF-JP-86-ClientHack/Document/reply-to-vmp-agent.md
updated: 2026-12-14
---

# A21 客户端逆向、壳层与 VMP 流水线指南

沉淀针对 A21 客户端（`DNF.exe` SHA-256 `1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`）的壳层定性、`.vmp1` 虚拟机、Themida API 包装器、B1 重建跨 boot 重定位与防幻觉逆向流水线的常青结论。

按照五层知识模型（见 [知识库总览](../README.md#五层知识模型)），L1 详文与离线脚本/数据集归属相邻仓库 `DNF-JP-86-ClientHack`（`Docs/` 与 `ClientHack/tools/`），L0 协议线级结论归属本仓 [protocol/](../../protocol/README.md)；本页作为服务端仓内的 L3 工程索引，统一维护对协议逆向、B1 调试与安全边界仍生效的结论，避免重复踩坑。

## 一、A21 客户端保护层全景（已证实结论）

| 节区 / 层 | 实测身份与规模 | 当前处置与工程边界 | L1 详文 |
| --- | --- | --- | --- |
| `.text`（`0x02C00000`–`0x02CAA000`） | **明文、未变形的 MSVC CRT**（推翻 A12 `.,_W` CRT 变形旧判断；`__security_init_cookie` 在 `0x02C865DE`）。全 `.text` 3,769 次页首触中 99.8% 来自 `.text` 自身，来自 `.-wI` 仅 1 次且为读 | 无需重新合成 CRT；**A21 唯一构建期变换只剩 `.vmp1` 虚拟化** | `DNF-JP-86-ClientHack/Docs/a21-crt-layer.md`、`Docs/clean-exe-section-removal.md` |
| `.-wI` | Themida 壳启动支撑层（445 页 / 1.78 MB）与 1,654 个命名 Win32 API 包装器（233 页 / 0.93 MB）；字节交织但**页粒度零重叠** | 活体改写试点（`0150_WrapperPilot`）证实**壳不对 `.-wI` 做完整性报复**；禁止按地址区间粗暴删段 | `DNF-JP-86-ClientHack/Docs/a21-crt-layer.md`、`Docs/themida-api-wrapper-recovery.md` |
| `.eI4`（1.05 MB / 268 页） | 变形 CRT 解释器的**字节码池**（直接线程化虚拟机，每记录约 4–5B、异或演进密钥 + 地址累加分派；真实读点 `at=0x05C33BB0` / `target=0x04EB6243`，已更正旧记录 `-0x400000` 偏移） | 完整会话仅首触 1/268 页；保持原样不动，包装器改写不依赖解码 `.eI4` | `DNF-JP-86-ClientHack/Docs/a21-ei4-bytecode.md` |
| `.tls` | **TenProtect / az 安全运行时**（含 `az.dll` `DllEntry4/7` 握手、磁盘/网卡/注册表/窗口/反沙箱清单与 `.vmp1` 双向 6,118 边），非普通遥测 SDK | 本机私服实测**磁盘零落盘、非 127.0.0.1 外联为零**，缺失 `az.dll` 握手导出被客户端容忍；保持原样不摘除（如需加固仅需防火墙拦截非回环出站） | `DNF-JP-86-ClientHack/Docs/a21-tls-runtime.md` |
| 可删冗余段 | 107 MB 镜像中仅 **24.7 MB（1 段）**可经完整会话安全移除 | 其余段均为活体依赖，只能改写或留存，不可删段 | `DNF-JP-86-ClientHack/Docs/clean-exe-section-removal.md` |
| B1 跨模块重定位表 | 5 个不同 boot 的跨启动差分（`--refine`）消解 102 行并纠正 17 行误归属（其中 10 处为 KnownDLL `ntdll.dll` 误标 `kernel.appcore.dll`） | 剩余 15 行 `d3dx9_43.dll \| dbghelp.dll` 恒隔 `0x120000`，修正值等价；跨重启免重建仍需在下次重启后直接启动验证，若仍崩则以失败 boot 的 dump 继续 `--refine` | `DNF-JP-86-ClientHack/Docs/differential-crossmodule-fixups.md`、`ClientHack/tools/crossmodule-relocs-a21.csv` |

## 二、`.vmp1` 虚拟机指令集与去虚拟化边界

- **活体捕获解除枚举闸门**：对 53 份 `vm_entry` 克隆下 `0xCC` 陷阱并模拟被覆盖的 `call $+5`（单局捕获 1,028 个真实密钥，961/1,028 产出合法 VIP），`walk_vmp1.py` 按 handler 自身派发偏置走行 961 个真实 VM 函数（960 个干净终止于 VM 退出），得到 977 个 handler。
- **核心指令集（对抗复核定稿）**：覆盖 90% 执行的 276 个 handler 经逐字节 hex 解码包判定（276/276 零拒收）与 74 行高风险对抗复核，收敛为 **16 种虚拟操作**。其中 `VM_POP_REG`（31.9%）、`VM_PUSH_REG`（22.1%）、`VM_PUSH_IMM`（16.1%）三项占 70% 派发。
- **三条对静态还原有决定性影响的硬结论**：
  1. **全部布尔运算由 `VM_NOR` 组合实现**（27 变体 / 6% 派发），不存在原生 `AND`/`OR`/`XOR` 操作码，提升器需代数归约。
  2. **立即数含运行期 `VIP` 密钥化加密**（种子 `VIP - [CTX+4]`，经可逆位运算链编码，同常量在不同站点编码不同），直接读字节码操作数必错，必须逐站点重放解密链。
  3. **算术 handler 不压 EFLAGS**：经对抗复核证实，handler 内的 `pushfd`（`0x9C`）仅被当作 `sub esp, 4` 预留栈槽并立即被结果覆盖，提升器不得假定 ALU 后多出一格标志位。
- **日常协议逆向的使用边界**：
  - `walk_vmp1.py` / `lift_vmp1.py` 依赖对应函数的**实测 VM 密钥**，且目前尚缺 VSP 跟踪、低频 handler 与完整控制流重建，属于分析辅助工具而非通用反编译器。
  - **先判原生再碰 VMP**：绝大多数协议构包/解包与 UI 逻辑位于原生 `.text` 区（或像 `CNGameCore::NetworkProc` 那样仅被偷走 5 字节序言、原体完整可读），应优先从 B1 镜像或运行时原语取证，禁止对普通机器码展开不必要的去虚拟化。

## 三、Themida `.-wI` API 包装器改写约束

- **1,654 项全量普查结论**：确定性双对齐解码包配合机器子串门禁达成 1,654/1,654 零拒收；真实判据为**续行点**（A/D 组返回 `+5`，B/C 组返回 `R+1` 即 `+6`），而非旧任务书的“+5 单字节诱饵”（仅命中 49%）。
- **分组裁定（实机验证）**：
  - **A / B 组**：真实转移型包装器，经 `WitnessThenRewrite` 实机执行证明安全。
  - **C 组（103 项）**：实为**寄存器装载桩**（返回调用方），非转移型包装器，**必须排除**（B 组内亦混有少量装载桩，不得按组盲目全放行）。
  - **D 组（102 项）**：经实机崩溃复现（单独改写 `0x059D1D26` 或批量改写 26 项均导致栈错位跳入垃圾地址），**维持排除**。
  - **11 个高引用共享件（`refs >= 100`）**：经分析均为包装器体内共享块，入口改写不破坏其字节，不构成阻塞；`."2A`/`.code`/`.tls` 中 79/80 个 `K=0` 指针已完成命名落盘（`api-sites-named-a21.csv`）。
- **施工硬约束**：
  1. **只允许 5 字节 `E9 rel32` 跳桩**：9–10 字节原地模板实测会覆盖未命名邻居包装器而崩溃；施工清单必须同时满足 `safe_len`（外部前缀落点）与相邻命名入口间距双约束，最终清出 **1,158 项**（`wrapper-rewrite-plan.csv`）。
  2. **只可在 B1 未打包 exe 上实施**：打包版 `DNF.exe` 对 `.-wI` 调用 `VirtualProtect` / `WriteProcessMemory` 一律返回 `ERROR_ACCESS_DENIED (5)`。

## 四、协议逆向与取证方法铁律（避免重踩四类坑）

1. **禁止在变形层上迷信静态模式匹配**：在 `.vmp1`（偏置扫描、形态聚类、回溯提密钥）与 `.-wI`（递归下降拆包装器/CRT）上已连续四次证明——静态模式匹配量到的是**变形器输出分布**而非程序结构。遇“漂亮但可疑的静态统计”须改用活体插桩（`PageGuardTrace` / 一次性 `0xCC` 陷阱）配合 `symeval` 折叠。
2. **“未崩溃 ≠ 安全”**：试点曾把 16 项包装器记作“24 分钟会话稳定”，后续执行见证发现其中 13 项整局根本未执行。任何运行期补丁或协议假设都必须证明目标路径**确实被执行**且覆盖完整会话（`WitnessThenRewrite` 原则）。
3. **批量分析的防幻觉纪律**：先由确定性脚本生成带逐字节原样 hex 的解码包，再由人工/agent 判定，最后用机器脚本校验引用子串、过校准闸门并执行对抗复核；两轮近 1,930 行判定保持证据零拒收。
4. **区分已核实结构与待证假设，被实机推翻即原地标明**：静态反汇编只能定死控制流与数据结构，无法替代运行期状态证据；凡被实机证伪的假设须按 [protocol/evidence.md](../../protocol/evidence.md) 原地标注或清除，避免误导后续实现。相关协议个案的线级结论统一维护在 L0 协议页，不在本页复述：
   - 入站派发锚点与 101 字节物品记录读取点：见 [a21-census-anchors.md](../../protocol/patterns/data/probes/a21-census-anchors.md#入站派发与-101-字节记录读点补证clientstatic固定基址-0x00400000) 与 [game-receive.md](../../protocol/patterns/game-receive.md)（L1 原文 `DNF-JP-86-ClientHack/Docs/a21-vmp1/vmp1-8.md`、`vmp1-9.md`）；
   - 物品记录偏移、溢出夹紧、容器选择表与实机推翻记录：见 [NOTI-0x000D.md](../../protocol/game/server-to-client/NOTI-0x000D.md)（L1 原文 `DNF-JP-86-ClientHack/Docs/a21-vmp1/vmp1-9.md`、`vmp1-10.md` 及实机复核 `DNF-JP-86-ClientHack/Document/reply-to-vmp-agent.md`）。

## 五、L1 详文与离线工具索引（位于 `DNF-JP-86-ClientHack`）

以下原文与离线工具维护于相邻仓库 `DNF-JP-86-ClientHack` `main` 分支（调试插件 `0150_wrapper_pilot` / `0160_vm_entry_trace` 仍保留于 `client-debug-lab`，不混入生产补丁）：

| 主题 | L1 详文路径（`DNF-JP-86-ClientHack/`） | 对应离线工具 / 数据（`ClientHack/tools/`） |
| --- | --- | --- |
| 总方法与复现流水线 | `Docs/a21-reversing-pipeline.md` | 串联下方全部离线脚本与规程 |
| `.vmp1` 枚举与指令集 | `Docs/a21-vmp1-virtualization.md`、`Docs/a21-vmp1-handler-enumeration.md`、`Docs/a21-vmp1-instruction-set.md` | `walk_vmp1.py`、`lift_vmp1.py`、`build_vmp1_census_pack.py`、`vmp1-opcodes-a21.csv`、`vmp1-functions-a21.csv`、`vmp1-handlers-a21.csv`、`vmp1-walk-a21.jsonl`、`vmp1-handler-pack-a21.jsonl`、`vmp1-handler-census-rubric.md`（另保留失败样本 `discover_vmp1_handlers.py`、`cluster_vmp1_handlers.py` 防重踩） |
| `.vmp1` 协议个案 | `Docs/a21-vmp1/vmp1-8.md`、`vmp1-9.md`、`vmp1-10.md`、`Document/reply-to-vmp-agent.md`、`Document/reply-to-vmp-agent-2.md` | — |
| `.-wI` 包装器普查与跳桩 | `Docs/themida-api-wrapper-recovery.md`、`Docs/fleet-wrapper-eligibility.md`、`Docs/fleet-wrapper-eligibility-workflow.md`、`Docs/wrapper-eligibility-census-results.md`、`Docs/wrapper-rewrite-trampoline-plan.md` | `build_eligibility_worklist.py`、`build_wrapper_decode_pack.py`、`render_wrapper_batches.py`、`merge_wrapper_results.py`、`check_eligibility_results.py`、`apply_wrapper_verification.py`、`build_rewrite_plan.py`、`wrapper_rewrite_safety.py`、`wrapper-rewrite-plan.csv`、`wrapper-rewrite-eligibility.csv`、`api-sites-named-a21.csv`、`wrapper-shared-components.csv`、`wrapper-census-rubric.md` |
| CRT / `.eI4` / `.tls` / 删段 | `Docs/a21-crt-layer.md`、`Docs/a21-ei4-bytecode.md`、`Docs/a21-tls-runtime.md`、`Docs/clean-exe-section-removal.md` | `analyze_ei4.py`、`split_wi_reachability.py`（失败样本） |
| B1 跨 boot 重定位 | `Docs/differential-crossmodule-fixups.md` | `build_crossmodule_relocs.py`、`crossmodule-relocs-a21.csv` |

## 关联文档

- [服务端架构与工程规范总览](README.md)
- [传输帧、协议切片与失谐边界规范](networking-and-protocol-slices.md)
- [构建、测试、运维与工作区发布索引](ops-and-release-pointers.md)
- [A21 普查锚点与原语](../../protocol/patterns/data/probes/a21-census-anchors.md)
- [Game 接收路径（S→C）](../../protocol/patterns/game-receive.md)
- [NOTI 0x000D ITEM_LIST](../../protocol/game/server-to-client/NOTI-0x000D.md)
