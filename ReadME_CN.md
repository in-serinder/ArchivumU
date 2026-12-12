<div align="center">

<img src="doc-img/session-chan-alpha.png" width="260" alt="session-chan"/>

# ArchivumU v2

**密钥保险库 · 基于 STC8G1K17A 的离线密钥存储方案**

[English](ReadME.md) / [中文](ReadME_CN.md) · 许可：[GPL-3.0](LICENSE)

</div>

---

## 项目概述

- **主控芯片**：STC8G1K17A（17KB Flash / 1280B XRAM）
- **存储介质**：两片 24Cxx EEPROM（I²C 总线）。0x50 存索引块，0x51 存数据键值对；容量由两片 EEPROM 组合决定（最大支持 24C512 + 24C1024 = 128KB 数据区）
- **接口协议**：自定义二进制协议 P2.2，非标准 USB 大容量存储设备——操作系统原生的文件管理器无法直接访问
- **加密架构**：加解密全部在上位机执行（AES-256-GCM / RC4 / XOR / 凯撒），**设备只存密文与元数据**，不带任何密钥
- **访问控制**：设备密码 + 上位机本机口令双层保护，凭据按密文落盘

## 适用场景

- **轻量凭据**：密码、授权密钥、私有口令等短文本
- **密集资料**：加密笔记、私密文本等较长内容（单条最大约 210 字节）

> [!WARNING]
> **安全风险提示**：本方案为非常规离线存储场景设计，不含防篡改与物理攻击防护。若攻击者取得设备且具备修改固件或直读 EEPROM 的能力，存在绕过访问密钥提取原始数据的风险。建议将设备存放于物理可控环境，并叠加外部加密措施。

## 界面预览

| 主界面 | 设置 |
| --- | --- |
| ![main window](doc-img/main-window.png) | ![settings](doc-img/settings.png) |

| 快速粘贴（全局热键） | 托盘常驻 |
| --- | --- |
| ![quick paste](doc-img/quick-paste.png) | ![tray](doc-img/tray.png) |

## 功能特性

### 固件（V2.2.0 · 协议 P2.2 · 存储布局 S3.0）

- **空间回收**：删除即扣减占用；顺序扫描 + 填充记录复用空洞，零碎片浪费
- **AES-256-GCM**：密文即值 + nonce/tag 存记录头，上位机负责全部加解密
- **DEFAG 体检命令**：可回收碎片统计，配合上位机一键整理
- **分级芯片容量**：0x50 配置片 / 0x51 数据片独立选型（24C64 ~ 24C1024）

### 上位机（ArchivumU v2）

- **备份 / 恢复（.archups）**：全量分组与凭据打包，可选 AES-256-GCM 文件加密；恢复按目标设备算法重加密，跨设备跨算法可用
- **六语言界面**：简体中文 / 繁體中文 / English / Deutsch / 日本語 / Русский，切换即时生效
- **全局快捷键 + 快速粘贴**：任意界面一键唤起，凭据直贴输入框
- **开机自启 / 托盘常驻**：插入设备自动识别连接，托盘菜单直达设备
- **CH340 驱动引导**：检测驱动缺失并随包分发官方安装器

## 构建

| 部分 | 工具链 | 说明 |
| --- | --- | --- |
| 固件 | Keil C51（`UV4 -r` 命令行构建） | 源码在 `firmware_keil_v2/`，须 0 Error 0 Warning |
| 上位机 | .NET 8 + Avalonia 11 | `upper_computer_software/ArchivumU_v2/`，`dotnet build` |
| 协议自检 | 控制台工具 `pt` | `upper_computer_software/ArchivumU_v2.ProtocolTest/`，真机端到端验证 |
| 安装程序 | WiX 7 | `upper_computer_software/installer/build_installer.cmd` 一键出 MSI |

发行版为**自包含单文件**（约 38MB），目标机器无需安装 .NET Runtime；MSI 为 per-user 安装，免管理员权限。

## 目录结构

```
ArchivumU/
├─ doc-img/                        # README 展示图与立绘
├─ eda/                            # 硬件工程
├─ firmware_keil/                  # V1 固件（文本协议，存档）
├─ firmware_keil_v2/               # V2 固件（当前）
├─ lower-level_simulation/         # 下位机仿真
├─ tools/                          # 真机自检 / 诊断脚本 / i18n 生成器
└─ upper_computer_software/
   ├─ ArchivumU/                   # V1 上位机（存档）
   ├─ ArchivumU_v2/                # V2 上位机（当前）
   ├─ ArchivumU_v2.ProtocolTest/   # 协议自检工具
   └─ installer/                   # WiX 安装脚本与一键构建
```

## 许可与免责

本项目以 **GNU General Public License v3.0** 发布 —— 全文见 [LICENSE](LICENSE)。

仅供学习与个人使用。使用本方案存储敏感数据前请阅读上方安全风险提示，并自行评估适用性。
