# ArchivumU 固件 V2（V2.2.0 / P2.2 / 存储 S3.0）

V1 固件在 `../firmware_keil/` 原样保留，两者互不影响，可分别烧录。

本目录是**全二进制协议**的新固件：串口上不出现任何可打印字符（除调试用的文本兼容入口），
帧级 CRC-16/MODBUS 校验，指令集从 26 条精简到 18 条。

## 编译

```bat
cd firmware_keil_v2
"D:\Keil_v5\UV4\UV4.exe" -r archu.uvproj -j0 -o build_v2.log
```

要求 `exit=0` 且 `0 Error(s) 0 Warning(s)`。

实测（2026-12-12）：

```
Program Size: data=25.2  xdata=861  code=16837   （V2.2.0）
HEX 16838 字节   相对 16896 余 59     相对 17408 余 571
```

相对 V1（`code=16788`）只多 49B：V2.2 把省下来的空间全花在 **空间回收** 与 **GCM 元数据** 上了。
Flash 上限 16896（ISP 用户 EEPROM 设 0.5K），余 **59B**；把 ISP 改 0K（上限 17408）可余 571B。

## 目录

```
P2.c / P2.h        帧收发状态机、CRC16、状态码、命令字
st2.c / st2.h      配置区读写、运行期分区、块目录 / 键索引 / 数据记录
cmd2.c / cmd2.h    20 条命令处理 + 文本兼容入口
main.c             上电初始化 + 主循环（A5 5A 走二进制，其它走文本兼容）
Serial/            环形缓冲（128B）、Uart1_RxPeek 非阻塞接口
EEPROM/            24Cxx 驱动（顺序读、页写、超时）
Security/          FeatTag（仅口令门禁用）
legacy/            V1 的 CommandParser / ConfigMgr / StorageMgr，只作参考，不参与编译
docs/              PROTOCOL_V2.md（指令映射表）、ARCHITECTURE_V2.md（架构与布局）
```

## 烧录后必做

V2 与 V1 的**存储格式不兼容**。烧录 V2 后设备处于「未初始化」，必须先发一次 `0x50 INIT`
（上位机下一步会提供对应界面；调试阶段可用脚本）。

INIT 会按传入的 `chip0/chip1` 型号重新计算分区并擦除两片，所以：

- 0x50 若是 24C32，会自动降到 32 块 / 64 键；
- 0x51 的容量决定数据区大小与位图长度；
- 芯片型号填错不会被校验拦住，只会导致空间算错 —— **烧录前先确认板上是 24C64 还是别的**。

## 调试

文本兼容仍保留四条（`PROTOCOL_V2.md` §1）：

| 发送 | 返回 |
| --- | --- |
| `AT+VERSION` | `VERSION+V2.2.0+P2.2+S3.0`（握手识别，必留） |
| `AT+ECHO` / `AT+PING` | `RESULT+0` |
| ~~`AT+INFO/ECHO/PING`~~ | V2.2 已删除（二进制有对应命令，省 Flash） |
| 其它 `AT+...` | `ERR+4` |

其余命令必须走 `A5 5A | LEN | SEQ | CMD | payload | CRC16` 二进制帧。

## 当前实现范围

已实现：PING / VERSION / INFO / CAPACITY / CONFIG_GET / CONFIG_SET_ENC /
AUTH(VERIFY/SET/ENABLE/DISABLE/LOGOUT) / BLOCK(CREATE/RENAME/DELETE/LIST/OPEN/GET) /
KV(WRITE/WRITE_ENC/READ/DELETE/META/LIST) / INIT / FORMAT。

未实现（按计划延后）：

- `DEFRAG`（`0x52` 回 `NOT_SUPPORTED`）——删除不回收空间，位图暂不维护；
- 设备侧加密运算（按架构：设备只存 `algo/kdf/salt/blob` 与记录里的 `nonce/tag/密文`）；
- 批量命令（`BATCH`）与 `ENCINFO`（V1 文档里的空壳，不再保留）。
