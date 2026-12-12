# ArchivumU 固件 V2 · 二进制指令协议（P2.2 / 固件 2.2.0 / 存储 S3.0）

> **实现状态（2026-12-12）**：`firmware_keil_v2/` 已按本文件实现并编译通过
> （`code=14639 data=25.2 xdata=799`，0 Error / 0 Warning，HEX 14640 字节）。
> 与本文的差异只有三处，已在对应条目注明：BLOCK_CREATE 带 `ts`、位图暂不维护、文本兼容仅 4 条命令。

> 状态：设计稿（待确认后实现）。V1 固件与 P1.0 文本协议原样保留，互不影响。
> 目标：全十六进制传输、带完整性校验、指令集精简、支持容量/加密/时间戳。

---

## 1. 物理层

| 项 | 值 |
| --- | --- |
| 波特率 | 115200 |
| 数据格式 | 8N1，无流控 |
| 编码 | **纯二进制**，不出现任何可打印字符 |
| 单帧上限 | 258 字节（`LEN` 1 字节 → 负载 ≤ 253） |

> 串口助手仍可用于排查：设备在收到 ASCII `A`（0x41）开头的数据时，回一行
> `VERSION+V2.2.0+P2.2+S3.0`。**这条文本命令是握手识别的唯一入口，必须保留**；
> 原来的 `AT+ECHO / AT+PING / AT+INFO` 已删除（二进制里都有对应命令，省 ~150B Flash）。
> 版本串由 `FW_MAJ/FW_MIN/FW_PATCH/PROTO_VER/PROTO_MIN/STORAGE_VER` 宏拼接，
> 不再手写死字符串——上一版就是因为写死 `V2.0.0+P2.0` 让上位机按旧字段宽度解析。

---

## 2. 帧格式

```
请求帧
┌──────┬──────┬──────┬──────┬──────────┬──────┬─────────────────┬──────────────┐
│ 0xA5 │ 0x5A │ LEN  │ SEQ  │   CMD    │  …   │     PAYLOAD     │  CRC16 (LE)  │
└──────┴──────┴──────┴──────┴──────────┴──────┴─────────────────┴──────────────┘

应答帧
┌──────┬──────┬──────┬──────┬──────────┬─────────────────┬──────────────┐
│ 0xA5 │ 0x5A │ LEN  │ SEQ  │  STATUS  │     PAYLOAD     │  CRC16 (LE)  │
└──────┴──────┴──────┴──────┴──────────┴─────────────────┴──────────────┘
```

| 字段 | 长度 | 说明 |
| --- | --- | --- |
| H1/H2 | 2 | 固定 `A5 5A`，用于重同步 |
| LEN | 1 | **从 SEQ 到 PAYLOAD 末字节**的字节数（= 2 + 负载长度），不含 CRC |
| SEQ | 1 | 请求由主机递增；应答**原样回填**，用于配对与丢弃过期应答 |
| CMD / STATUS | 1 | 请求 = 命令字；应答 = 状态码（见 §4） |
| PAYLOAD | 0..253 | 见 §5 |
| CRC16 | 2 | CRC-16/MODBUS（poly 0xA001，初值 0xFFFF），小端，覆盖 `A5` 起到负载末字节 |

### 2.1 CRC 参考实现（C51 友好，位运算，不查表）

```c
static uint16_t Proto2_Crc16(const uint8_t *p, uint8_t n) {
  uint16_t crc = 0xFFFF;
  while (n--) {
    uint8_t i;
    crc ^= *p++;
    for (i = 0; i < 8; i++)
      crc = (crc & 1) ? (uint16_t)((crc >> 1) ^ 0xA001) : (uint16_t)(crc >> 1);
  }
  return crc;
}
```

### 2.2 测试向量（实现后必须逐条对上）

| 报文 | 原始字节 | CRC | 完整帧 |
| --- | --- | --- | --- |
| PING 请求 | `A5 5A 02 01 01` | `1B 51` | `A5 5A 02 01 01 1B 51` |
| PING 应答 | `A5 5A 02 01 00` | `91DA` | `A5 5A 02 01 00 DA 91` |
| AUTH_VERIFY（"508324"） | `A5 5A 0A 02 10 06 35 30 38 33 32 34` | `2339` | `… 34 39 23` |
| VERSION 应答 | `A5 5A 0B 03 00 02 00 00 02 00 02 00 00` | `65DB` | `… 00 DB 65` |

---

## 3. 接收与容错

| 情况 | 处理 |
| --- | --- |
| 帧头不对 | 丢弃 1 字节继续找 `A5 5A`（滑动重同步） |
| LEN < 2 或 LEN > 253 | 丢弃整帧，返回不上报（静默重同步） |
| CRC 错 | **静默丢弃**，不回应答（主机超时重发）；调试开关下可回 `FRAME_CRC` |
| 未知 CMD | 回 `UNKNOWN_CMD` |
| 负载长度与 CMD 不符 | 回 `PARAM`(4) |
| 同一 SEQ 重复请求 | 正常执行并回同样 SEQ（幂等命令可安全重发） |
| 处理超时 | 回 `BUSY`（例如 INIT 正在擦片） |

> 注意：`A5`/`5A` 可能出现在负载里，重同步只在**帧边界丢失后**才扫描，正常路径按 LEN 定长读取。

---

## 4. 状态码

低段沿用 V1，便于复用错误文案；0x80 以上为协议层新增。

| 值 | 名称 | 说明 |
| --- | --- | --- |
| 0x00 | OK | 成功 |
| 0x01 | FAIL | 通用失败 |
| 0x02 | NO_PASS | 未设置密码 |
| 0x03 | NOT_AUTH | 未通过验证 |
| 0x04 | PARAM | 参数/长度非法 |
| 0x05 | UNKNOWN | 未知错误 |
| 0x06 | DATA_FULL | 数据区已满 |
| 0x07 | DATA_NOT_INIT | 数据区未初始化 |
| 0x08 | BITMAP_FULL | 索引/位图已满 |
| 0x09 | BLOCK_NOT_FOUND | 分组不存在 |
| 0x0A | KEY_NOT_FOUND | 凭据不存在 |
| 0x0B | BLOCK_EXIST | 分组名已存在 |
| 0x0C | KEY_EXIST | 凭据已存在 |
| 0x0D | SIZE_CODE_INVALID | 芯片容量代码非法 |
| 0x0E | WRITE_PROTECT | 只读锁 |
| 0x0F | CRC_FAIL | 记录校验失败 |
| 0x10 | ENC_UNSUPPORTED | 加密算法不支持 |
| 0x11 | TIMEOUT | 超时 |
| 0x80 | FRAME_CRC | 帧 CRC 错（仅调试模式回） |
| 0x81 | FRAME_LEN | 帧长度非法 |
| 0x82 | UNKNOWN_CMD | 未知命令字 |
| 0x83 | BUSY | 设备忙，稍后重试 |
| 0x84 | NOT_SUPPORTED | 未实现（如 DEFRAG） |
| 0x85 | LAYOUT_INVALID | 分区表/配置校验失败，需要 INIT |

---

## 5. 指令映射表

### 5.1 约定

- 多字节整数一律 **小端**；`u8/u16/u32` 指无符号整数。
- 所有 `*_len` 为 1 字节长度（凭据值长度用 `u16`，因为要支持 >255 字节的密文块）。
- 需要鉴权的命令在表中标注 **A**（`AUTH_VERIFY` 成功后放行）。

### 5.2 系统类

| CMD | 名称 | 鉴权 | 请求负载 | 应答负载 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `0x01` | PING | — | 空 | 空 | 在线探测，最轻量 |
| `0x02` | VERSION | — | 空 | `fw[3] proto_major u8 storage u8 proto_minor u8 0` | `fw` 如 `02 02 00` = V2.2.0；`proto_major`=2；`storage`=3；`proto_minor`=2 → P2.2（**字节 5 由 P2.2 起才有意义**，老固件为 0） |
| `0x03` | INFO | — | 空 | `flags u8, enc u8, pwd u8, nlen u8, name[], fw[3], access u16, chip0 u8, chip1 u8, data_total u32, blocks u8, kvs u16` | 替代 V1 `AT+INFO`；**`data_total` 在 P2.0 是 2 字节、P2.1+ 是 4 字节**；未初始化时状态=7，负载只有 `0,0,0,0,fw[3]` |
| `0x04` | CAPACITY | — | 空 | `chip0 u8, chip1 u8, total u32, used u32, free u32, usage u8, hwm u32, next u32`（23B） | **合并** V1 `GET+SIZE` + `USAGE`；P2.1 起改为 4 字节容量字段 |
| `0x05` | CONFIG_GET | — | 空 | `enc u8, kdf u8, salt[16], blob_len u8, blob[]` | 上位机派生密钥需要 salt；blob 为 DEK 包裹 |
| `0x06` | CONFIG_SET_ENC | A | `enc u8, kdf u8, salt[16], blob_len u8, blob[]` | 空 | 初始化后再改加密参数（会要求重写全部记录，慎用） |

### 5.3 身份验证类

| CMD | 名称 | 鉴权 | 请求负载 | 应答负载 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `0x10` | AUTH_VERIFY | — | `plen u8, pwd[]` | 空 | 状态 0/1/2；成功置会话 |
| `0x11` | AUTH_SET | — | `olen u8, old[], nlen u8, new[]` | 空 | **合并** V1 的 CREATE / CHANGE：`olen=0` 且无密码 = 创建 |
| `0x12` | AUTH_ENABLE | A | 空 | 空 | 置鉴权标志 |
| `0x13` | AUTH_DISABLE | A | 空 | 空 | 清鉴权标志 |
| `0x14` | AUTH_LOGOUT | — | 空 | 空 | 替代 V1 `VERIFYOUT` |

### 5.4 分组（块）类

| CMD | 名称 | 鉴权 | 请求负载 | 应答负载 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `0x20` | BLOCK_CREATE | A | `nlen u8, name[], ts u32` | `id u16` | `ts` 同时写入块的 ctime 与 mtime |
| `0x21` | BLOCK_RENAME | A | `id u16, nlen u8, name[]` | 空 | |
| `0x22` | BLOCK_DELETE | A | `id u16` | 空 | 数据区碎片由写入时的自动复用处理（见 §7.3） |
| `0x23` | BLOCK_LIST | A | `start u8, max u8` | `count u8, {id u16, kv u16, mtime u32, atime u32, nlen u8, name[]}…` | **替代** V1 `READ+BLOCK` / `GET+ALL+BLOCK`（只回结构，不回值） |
| `0x24` | BLOCK_OPEN | A | `id u16, ts u32` | `prev u32` | 打开分组：**先回上次打开时间，再写入本次时间**。主机用回包里的 `prev` 显示「上次打开：…」，设备侧 atime 立即更新（每次打开 1 次写） |
| `0x25` | ~~BLOCK_GET~~ | — | — | — | **V2.2 删除**：`BLOCK_LIST` 已含全部字段，上位机从未调用（省 396B） |

### 5.5 键值对（凭据）类

| CMD | 名称 | 鉴权 | 请求负载 | 应答负载 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `0x30` | KV_WRITE | A | `block u16, mtime u32, klen u8, key[], vlen u16, val[]` | `addr u16, flags u8` | **合并** V1 `WRITE` / `CREATE+KEY` / `UPDATE+KEY`（存在即覆盖，不存在即追加） |
| `0x31` | KV_WRITE_ENC | A | `block u16, mtime u32, klen u8, key[], vlen u16, nonce[12] tag[16] ct[]` | `addr u16, flags u8` | 密文写入；`vlen` = 12+16+密文长度 |
| `0x32` | KV_READ | A | `block u16, klen u8, key[], off u16, max u8` | `flags u8, algo u8, mtime u32, total u16, clen u8, chunk[]` | **分块读**；`off` 从 0 开始，`total` 为整值长度 |
| `0x33` | KV_DELETE | A | `block u16, klen u8, key[]` | 空 | |
| `0x34` | ~~KV_META~~ | — | — | — | **V2.2 删除**：nonce/tag 改由 `0x32 KV_READ` 首包末尾带回（省 441B） |
| `0x41` | KV_LIST | A | `block u16, start u8, max u8` | `count u8, {klen u8, key[], flags u8, algo u8, mtime u32, vlen u16}…` | **替代** V1 `GET+ALL+KEY` / `READ+BLOCK+<id>`；值不随列表下发 |

### 5.6 维护类

| CMD | 名称 | 鉴权 | 请求负载 | 应答负载 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `0x50` | INIT | — | `chip0 u8, chip1 u8, enc u8, kdf u8, salt[16], plen u8, pwd[], nlen u8, name[]` | `chip0_bytes u16, chip1_bytes u16, block_max u8, kv_max u8` | 擦两片、按芯片型号算分区、写配置 |
| `0x51` | FORMAT | A | `keep_cred u8` | 空 | `keep_cred=1` 保留密码与加密参数 |
| `0x52` | DEFRAG | A | 空 | `reclaimable u32, used u32, free u32`（12B） | P2.2 起实现：回报数据区里**可复用碎片**大小。真正的回收发生在写入时（见 §7.3），本命令只做体检，不搬数据 |

### 5.7 相对 V1 的删减

| V1 命令 | 处理 | 理由 |
| --- | --- | --- |
| `AT+WRITE+RAW` | 删除 | 二进制协议本身就传裸字节，不需要 hex 解码 |
| `AT+CREATE+KEY` | 并入 `0x30` | `WRITE` 已是「不存在则追加」 |
| `AT+UPDATE+KEY` | 并入 `0x30` | 等长覆盖/不等长搬迁，同一实现 |
| `AT+UPDATE+BLOCK` | 拆成 `0x21` | 语义保留，命名统一 |
| `AT+READ+BLOCK`（全部） | 并入 `0x23` | 且统一了回包格式（V1 两套格式不一致） |
| `AT+READ+BLOCK+<id>` | 拆成 `0x25` + `0x41` | 元数据与键列表分开，避免大帧 |
| `AT+GET+ALL+BLOCK` | 并入 `0x23` | 同上 |
| `AT+GET+ALL+KEY` | 并入 `0x41` | 同上 |
| `AT+USAGE` | 并入 `0x04` | 字段重叠 |
| `AT+FORMAT+BLOCK` | 删除 | 与 `0x22 BLOCK_DELETE` 等价 |
| `AT+AUTH+PASSWORD+CREATE/CHANGE` | 并入 `0x11` | 旧密码为空即创建 |
| `AT+ECHO` | 改名 `0x01 PING` | |
| `AT+STATUS` | 早已删除 | |
| `AT+ENCINFO / ENC+* / BATCH+*` | 不实现 | 文档声明的空壳，PB 级需求 |

---

## 6. 载荷布局细节

### 6.1 `0x03 INFO` 应答（示例长度 24~41）

```
00 flags        1   bit0 已初始化 / bit1 只读锁 / bit2 已鉴权
01 enc          1   ENC_ALGO_*（0 无 / 1 AES-CBC / 2 AES-GCM / 3 XOR / 4 Caesar / 5 RC4）
02 pwd          1   0 未设密码 / 1 已设
03 nlen         1
04 name         nlen
   fw          3   主/次/修订
   access      2
   chip0       1   DATA_SIZE_*（第一片，1..5）
   chip1       1   DATA_SIZE_*（第二片，1..6；6 = 24C1024）
   data_total  4   数据区总容量（字节，S3.0 起 4 字节，最大 131072）
   blocks      1   已用分组数
   kvs         2   已用凭据数
```

> **P2.1 / S3.0 变更**：`data_total` 由 2 字节扩到 4 字节，`0x04 CAPACITY` 同步改为 23 字节布局
> （`chip0 u8 | chip1 u8 | total u32 | used u32 | free u32 | usage u8 | hwm u32 | next u32`）。
> 上位机必须按 `VERSION` 的 storage 版本区分，否则会把 4 字节当 2 字节读、后续字段全部错位。

### 6.2 `0x32 KV_READ` 应答

```
00 flags    1   记录标志（valid/encrypted/compressed）
01 algo     1   该记录的加密算法（明文为 0）
02 mtime    4
06 total    2   整条值的总长度
08 clen     1   本次返回的分块长度（≤ max）
09 chunk    clen
[首包且 flags&0x02]  nonce 12 + tag 16     ← P2.2 新增
```

主机循环：`off += clen` 直到 `off >= total`。单帧上限 253，建议 `max=200`。

> **P2.2 起**：加密记录在 `off == 0` 的那一包里，`chunk` 之后追加 `nonce[12] + tag[16]`。
> 这是为了让上位机做 **AES-256-GCM** 的验签（GCM 必须拿到 nonce 与 tag 才能校验）。
> 205 + 28 = 237 < 264（`p2_buf`），所以分块上限不受影响。
> 老固件（P2.0/P2.1）不会带这 28 字节，上位机按“负载剩余长度 ≥ 28”判断即可。

### 6.2.1 数据区如何回收已删除记录（P2.2）

数据区是**首尾相接**的一串记录，删除只清 `RF_VALID`，记录头（含长度）原样保留。于是：

1. 写入时先扫一遍记录：连续若干个「无效记录」凑够长度，就地把新记录放进去，
   剩下的零头用**填充记录**（`0xA5` + `flags=0` + `vlen`）占住，保证下次还能逐条对齐；
2. 扫完一整段（从上次写入位置到 hwm）没有再从头扫一遍，相当于把碎片从低地址填平；
3. 都放不下才在 `hwm` 后面追加。

因此**不需要位图、不需要空闲链表，也不需要任何额外持久状态**，删除出来的空间下一次写入就能用上。
代价是写入前多一次"读记录头"的扫描（8KB 片约 200 次 10 字节读，几十毫秒）。

> 实测数据：4000 次随机增删（8KB 片）下 `hwm` 稳定在 8.1KB 附近、`used` 与实际活记录字节数完全一致，
> 记录链从不断裂。模拟脚本见 `tools/alloc_sim.py`。

### 6.3 时间戳打包（4 字节，主机负责打包/解包）

```
bit 31..26  year - 2020      (6 bit, 2020~2083)
bit 25..22  month            (4 bit, 1~12)
bit 21..17  day              (5 bit, 1~31)
bit 16..12  hour             (5 bit, 0~23)
bit 11..6   minute           (6 bit, 0~59)
bit 5..0    保留（0）
```

设备只**存储与回传**，不做格式化——彻底避免 V1 那种「32 位十进制打印要拉 long 库」的问题。

---

## 7. 典型时序

**连接**
```
主机 → 0x02 VERSION          设备 → fw/proto/storage
主机 → 0x03 INFO             设备 → 名称/加密/密码状态/芯片型号/容量
（若 pwd=1）主机 → 0x10 AUTH_VERIFY(pwd)
主机 → 0x04 CAPACITY         设备 → chip0/chip1 代码 + total/used/free/hwm/next（各 4B）+ usage
主机 → 0x23 BLOCK_LIST(0,16) 设备 → 分组 + mtime/atime
```

**打开一个分组**
```
主机 → 0x24 BLOCK_OPEN(id, now) 设备 → prev（上次打开时间）；设备把 atime 更新为 now
主机 → 0x25 BLOCK_GET(id)       设备 → 详情（此刻 atime 已是 now）
主机 → 0x41 KV_LIST(id,0,32)    设备 → 键 + 各自 mtime/vlen
UI 上显示的「上次打开」取自 0x24 的 prev，而不是 BLOCK_GET 的 atime
```

**读一条凭据（分块）**
```
主机 → 0x34 KV_META(id,key)  设备 → total/algo/flags
主机 → 0x32 KV_READ(id,key,0,200)   → chunk
主机 → 0x32 KV_READ(id,key,clen,200) → chunk …
```

**写入**
```
主机 → 0x30 KV_WRITE(id, mtime, key, val)        明文
主机 → 0x31 KV_WRITE_ENC(id, mtime, key, n+t+ct) 密文
设备 → addr/flags
```

**初始化（空片或换芯片）**
```
主机 → 0x50 INIT(chip0=2, chip1=2, enc=2, kdf=1, salt, pwd, name)
设备 → chip0_bytes/chip1_bytes/block_max/kv_max
```

---

## 8. 与 V1 的并存

| 项 | V1 | V2 |
| --- | --- | --- |
| 协议 | P1.0 文本 | P2.0 二进制 |
| 存储格式 | S1.0 | S2.0 |
| 识别 | `AT+VERSION` → `VERSION+V1.0.12+P1.0+S1.0` | `0x02` 应答含 `proto=2 storage=2`；另保留文本兼容 |
| 数据 | **不兼容** | 必须重新 `0x50 INIT` |

上位机侧：`ProtocolV2` 实现本文件，`ProtocolRegistry` 按 `VERSION` 的 proto 字段选择；
UI 与 ViewModel 不需要改动。

---

## 9. 上位机侧加密（V2.0 已实现）

设备**不做任何加解密运算**，只把 value 当普通字节存起来；算法标签写进配置区
`enc` 字段（INIT 时由主机指定）。因此密文必须**自描述**：读回来时不需要设备
额外提供 IV/TAG，也不需要 `0x31 KV_WRITE_ENC` 命令。

### 9.1 信封格式

```
偏移   0        1       2            3 .. 3+plen-1      3+plen ..
     0x9A    algo   param_len    param[]            cipher[]
```

| 字节 | 含义 |
| --- | --- |
| `0x9A` | 魔数；首字节不是它 → 按明文处理（兼容未加密的旧记录） |
| `algo` | 1=凯撒 / 2=XOR / 3=RC4 |
| `param_len` | 参数长度（1..4） |
| `param` | 见下表 |
| `cipher` | 密文，长度与明文一致（三种算法都是流式/逐字节） |

| 算法 | param | 说明 |
| --- | --- | --- |
| 凯撒 | `[shift, check]` | `shift` 1..255；`check` 是密码校验字节，用来区分「密码错」和「数据坏」 |
| XOR | `[nonce × 4]` | 密钥流 = SHA-256 计数器模式 |
| RC4 | `[nonce × 4]` | 会话密钥 = SHA-256(pwd/salt/nonce) 前 16 字节 |

### 9.2 密钥派生

```
KEK_seed = SHA256("xor|" + password + "|" || salt [|| nonce])
shift    = 1 + SHA256("caesar|" + password + "|" || salt)[0] % 255
check    = SHA256("caesar-check|" + password + "|" || salt)[0]
```

* `salt` 是配置区 `C_SALT(0x3C)` 的 16 字节，**每次 INIT 由主机重新生成**，
  所以同一个密码在两台设备上派生出的密钥不同；
* 密码**只存在上位机内存**（`DeviceSession.Password`），不掉盘。

### 9.3 强度说明（必须如实告知用户）

这三种都**不是安全加密**：

* 口令熵低时离线爆破很容易（6 位数字约 20 bit）；
* 没有完整性校验 —— 密文被改一个字节不会报警，只会解出乱码（凯撒靠 `check`
  能识别密码错，但识别不了篡改）；
* 目的只是「防串口助手直接读明文 / 防随手窥探」。

要真安全，需要 AES-GCM + PBKDF2 高迭代 + 强口令。那一版需要设备返回
nonce/tag（当前 `0x32 KV_READ` 不返回），属于 V2.1 的范围。

### 9.4 写入位置的取舍

密文直接走 `0x30 KV_WRITE`（`enc` 标志位不置），理由：

1. `0x31 KV_WRITE_ENC` 会在记录头多占 28 字节（nonce 16 + tag 16，明文头只有 10）；
2. `0x32 KV_READ` 只返回 `flags/enc/mtime/total/clen/data`，**不返回 nonce/tag**，
   走 ENC 通道反而拿不到解密素材；
3. 信封自描述后，设备只当它是普通字节，V1/V2、明文/密文可以混存。

代价：每条加密记录多 7 字节（`0x9A + algo + plen + param`）。

### 9.5 列表与读取策略

* `0x41 KV_LIST` 只返回 `key / flags / enc / mtime / vlen`，**不含值**；
* 值在用户点「显示」或「编辑」时才单条 `0x32 KV_READ`；
* 这样界面列表阶段不会把整段密文搬到内存，也不会因为值里有 `,` `)` 把列表解析打崩
  （V1 的老问题）。
