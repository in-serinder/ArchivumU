# ArchivumU 固件指令集验收报告

- **串口**：COM5 @ 115200 8N1
- **测试时间**：2026-11-25 01:20:04
- **模式**：允许擦除（--allow-wipe）

## 1. 结果总览

| 指标 | 数值 |
| --- | --- |
| 用例总数 | 39 |
| 通过 | **39** |
| 失败 | **0** |
| 跳过/参考 | 0 |
| 通过率 | 100.0% |

## 2. 设备环境

| 项 | 值 |
| --- | --- |
| 固件版本 | `V1.0.10` |
| 协议版本 | `P1.0` |
| 存储格式版本 | `S1.0` |
| 设备名 | `TestDP` |
| 密码状态 | `DISABLED` |
| 加密算法 | `NON` |
| 单片容量(字节) | `8192` |
| 整机总容量(字节) | `16384` |
| 数据区总量 | `8192` |
| 已用 | `0` |
| 空闲 | `8192` |
| 块数量 | `0` |
| 键值对数量 | `0` |
| 测试块ID | `1` |

## 3. 逐条明细

| # | 用例 | 指令 | 期望 | 实测 | 耗时 | 判定 |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | 设备在线预检 | `AT+ECHO` | RESULT+0 | `RESULT+0` | 0ms | PASS |
| 2 | 版本信息 | `AT+VERSION` | VERSION+<固件>+<协议>+<存储格式> | `VERSION+V1.0.10+P1.0+S1.0` | 165ms | PASS |
| 3 | 设备信息 | `AT+INFO` | INFO+名字+版本+密码状态+计数+块数+键值数+加密+总容量 | `INFO+TestDP+V1.0.10+DISABLED+0+0+0+NON+16384` | 251ms | PASS |
| 4 | 设备初始化 | `AT+INIT+TestDP+UPASS+0+2` | RESULT+0 | `RESULT+0` | 4328ms | PASS |
| 5 | 初始化后信息回读 | `AT+INFO` | INFO+TestDP+... | `INFO+TestDP+V1.0.10+DISABLED+0+0+0+NON+16384` | 246ms | PASS |
| 6 | 容量查询 | `AT+GET+SIZE` | DATA+<单片容量>+<数据区总>+<已用>+<空闲> | `DATA+8192+8192+0+8192` | 164ms | PASS |
| 7 | 使用统计 | `AT+USAGE` | USAGE+总容量+已用+空闲+水位+下一地址+使用率 | `USAGE+8192+0+8192+16+16+0` | 170ms | PASS |
| 8 | 读取全部块 | `AT+READ+BLOCK` | DATA+ 开头 | `DATA+` | 253ms | PASS |
| 9 | 创建块 | `AT+CREATE+BLOCK+Notes+USIZE` | DATA+<块ID> 或 RESULT+0 | `DATA+1` | 637ms | PASS |
| 10 | 重复创建块（负向） | `AT+CREATE+BLOCK+Notes+USIZE` | ERR+11 块已存在 | `ERR+11` | 224ms | PASS |
| 11 | 写入键值 | `AT+WRITE+1+user+alice` | RESULT+0 | `RESULT+0` | 2882ms | PASS |
| 12 | 读取键值 | `AT+READ+KEY+1+user` | DATA+alice | `DATA+alice` | 219ms | PASS |
| 13 | 写入第二个键 | `AT+WRITE+1+pin+1234` | RESULT+0 | `RESULT+0` | 2854ms | PASS |
| 14 | 读取整块 | `AT+READ+BLOCK+1` | DATA+1;Notes|user|pin | `DATA+1;Notes\|user\|pin` | 1123ms | PASS |
| 15 | 更新键值 | `AT+UPDATE+KEY+1+user+bob` | RESULT+0 | `RESULT+0` | 729ms | PASS |
| 16 | 更新后回读 | `AT+READ+KEY+1+user` | DATA+bob | `DATA+bob` | 220ms | PASS |
| 17 | 写入后统计（total>0 且 used>0） | `AT+GET+SIZE` | DATA+<单片>+<total>>0+<used>>0+... | `DATA+8192+8192+167+8025` | 161ms | PASS |
| 18 | USAGE 与 GET+SIZE 一致 | `AT+USAGE` | USAGE+total+used... 与 SIZE 完全相同 | `USAGE+8192+167+8025+183+183+1` | 167ms | PASS |
| 19 | 全获取键（单块） | `AT+GET+ALL+KEY+1` | DATA+ 开头 | `DATA+[Notes;1](user=bob,pin=1234)` | 1136ms | PASS |
| 20 | 全获取块 | `AT+GET+ALL+BLOCK` | DATA+[块名;ID](k=v)|... | `DATA+[Notes;1](user=bob,pin=1234)` | 1207ms | PASS |
| 21 | 读取不存在的键（负向） | `AT+READ+KEY+1+nokey` | ERR+10 键不存在 | `ERR+10` | 1121ms | PASS |
| 22 | 删除键值 | `AT+DELETE+KEY+1+1+pin` | RESULT+0 | `RESULT+0` | 562ms | PASS |
| 23 | 删除后回读（负向） | `AT+READ+KEY+1+pin` | ERR+10 键不存在 | `ERR+10` | 1119ms | PASS |
| 24 | 删除块 | `AT+DELETE+BLOCK+1` | RESULT+0 | `RESULT+0` | 1402ms | PASS |
| 25 | 删除块后回读（负向） | `AT+READ+BLOCK+1` | ERR+9 块不存在 | `ERR+9` | 254ms | PASS |
| 26 | 启用密码校验 | `AT+AUTH+PASSWORD+ENABLE` | AUTH+0 | `AUTH+0` | 591ms | PASS |
| 27 | 创建密码 | `AT+AUTH+PASSWORD+CREATE+k3y` | AUTH+0 | `AUTH+0` | 594ms | PASS |
| 28 | 验证密码 | `AT+AUTH+PASSWORD+VERIFY+k3y` | AUTH+0 | `AUTH+0` | 192ms | PASS |
| 29 | 错误密码（负向） | `AT+AUTH+PASSWORD+VERIFY+wrong` | AUTH+1 | `AUTH+1` | 187ms | PASS |
| 30 | 禁用密码校验 | `AT+AUTH+PASSWORD+DISABLE` | AUTH+0 | `AUTH+0` | 587ms | PASS |
| 31 | 未知指令（负向） | `AT+FOOBAR` | ERR+4 参数错误 | `ERR+4` | 165ms | PASS |
| 32 | 缺少参数（负向） | `AT+WRITE+1` | ERR+4 参数错误 | `ERR+4` | 164ms | PASS |
| 33 | 不存在的块（负向） | `AT+READ+BLOCK+65535` | ERR+9 块不存在 | `ERR+9` | 257ms | PASS |
| 34 | 已废弃指令（负向） | `AT+STATUS` | ERR+4（机制已移除） | `ERR+4` | 160ms | PASS |
| 35 | 文档已声明但未实现 | `AT+ENCINFO` | ERR+4（尚未接入导航） | `ERR+4` | 164ms | PASS |
| 36 | 文档已声明但未实现 | `AT+DEFRAG` | ERR+4（尚未接入导航） | `ERR+4` | 159ms | PASS |
| 37 | 文档已声明但未实现 | `AT+REFRESH` | ERR+4（尚未接入导航） | `ERR+4` | 159ms | PASS |
| 38 | 文档已声明但未实现 | `AT+ENC+SET+1` | ERR+4（尚未接入导航） | `ERR+4` | 163ms | PASS |
| 39 | 文档已声明但未实现 | `AT+BATCH+WRITE+1+2` | ERR+4（尚未接入导航） | `ERR+4` | 165ms | PASS |

## 4. 失败用例分析

无失败用例。
