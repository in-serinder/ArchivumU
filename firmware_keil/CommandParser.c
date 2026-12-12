#include "CommandParser.h"
#include "ConfigMgr.h"
#include "StorageMgr.h"
#include "FeatTag.h"
#include "BuildCfg.h"
#include <string.h>

/* Command parser layer. Full implementation per CMD.md.
 * Target MCU: 8051 (AT89C55WD, IROM 0x5000 = 20KB).
 *
 * Dual EEPROM layout (see StorageMgr.h):
 *   chip0 0x50 metadata:
 *     FIRST_BLOCK_CFG_OFF  0x0000 config zone (256B)
 *     FIRST_BLOCK_BLOCKTAB 0x0100 block table (block_entry_t fixed array)
 *     FIRST_BLOCK_KVIDX    0x1000 kv index zone (kv_entry_t serialized)
 *     FIRST_BLOCK_BITMAP   0x1C00 allocation bitmap (reserved)
 *   chip1 0x51 data:
 *     0x0000 data head (16B), then KV_RECORD appended sequentially.
 */

#define FIRMWARE_VERSION   "V1.0.12"  /* IIC 提速：251kHz + 顺序读批量取字段 */
#define PROTOCOL_VERSION   "P1.0"
#define STORAGE_FMT_VER    "S1.0"

#define SESSION_TIMEOUT_TICKS  300u
#define DATA_BODY_START    DATA_HEAD_SIZE

/* ★ 块表 / 键索引上限必须和第一片的区域划分对得上，别凭感觉写：
 *
 *   0x0000~0x00FF  配置区            256 B
 *   0x0100~0x1000  块表区           3840 B  -> 3840/37 = 103 个槽
 *   0x1000~0x1C00  键索引区 + key 池 3072 B
 *   0x1C00~0x2000  分配位图         1024 B
 *
 *   原来 BLOCK_TAB_MAX=256、KVIDX_MAX=256 两个都是错的：
 *     - 256 个块槽 x 37B = 9472 B，比块表区大 5632 B，直接盖住键索引区；
 *     - 256 个键索引 x 13B = 3328 B，比 3072 B 多 256 B，正好压到分配位图上。
 *   后果：块表和键索引互相踩、位图被 key 字符串覆盖，越用越乱。
 *
 *   现在取 64 / 128：
 *     - 块表    64 x 37 = 2368 B  (0x0100~0x0A40)
 *     - 键索引 128 x 13 = 1664 B  (0x1000~0x1680)
 *     - key 池 0x1680~0x1C00 = 1408 B，够 128 个键平均 11 字节
 *   注：这两个数一改存储格式就变了，旧片子必须重新 AT+INIT。
 */
#define BLOCK_TAB_MAX      64u
#define KVIDX_MAX          128u
#define BLK_REC_SIZE   ((uint16_t)sizeof(block_entry_t))
#define KVIDX_REC_SIZE 13u

#if ARCHU_KEEP_UNUSED_API
static uint16_t s_storage_size = 0;   /* 仅被 CMD_PARSER_SET_STORAGE 写入，无读取者 */
#endif
static uint8_t  s_authed    = 0;

static uint16_t s_auth_tick = 0;

static uint16_t CMD_ReadU16(uint16_t addr) {
  uint8_t b[2];
  /* 一次事务读 2 字节，别拆成两次完整事务（省一半开销） */
  EEPROM_ReadBytes(addr, b, 2);
  return (uint16_t)b[0] | ((uint16_t)b[1] << 8);
}

static void CMD_WriteU16(uint16_t addr, uint16_t val) {
  EEPROM_WriteByte(addr, (uint8_t)(val & 0xFF));
  EEPROM_WriteByte(addr + 1, (uint8_t)(val >> 8));
}

static void CMD_Reply(const char *tag, uint8_t val) {
  Uart1_SendString((char *)tag);
  Uart1_SendString("+");
  Uart1_SendNumber(val);
  Uart1_SendString("\r\n");
}

static int CMD_Compare(const char *a, const char *b) {
  if (a == 0 || b == 0) return 0;
  return strcmp(a, b) == 0;
}

static char *CMD_StripQuote(char *s) {
  uint8_t len;
  if (s == 0) return s;
  len = (uint8_t)strlen(s);
  if (len >= 2 && s[0] == '"' && s[len - 1] == '"') {
    s[len - 1] = '\0';
    return s + 1;
  }
  if (len >= 1 && s[0] == '"') return s + 1;
  return s;
}

/* 十进制转 u16。全程 16 位运算：8051 的 long 库(?C?LADD/?C?LMUL)要吃掉
 * 数百字节 Flash，这里用"乘法前先判溢出"的写法避免引入任何 32 位运算。
 * 边界：val==6553 时只有末位 d<=5 才不溢出，必须单独判，
 * 否则 "65536" 会被乘回 0（旧实现是钳到 0xFFFF）。 */
static uint16_t CMD_AtoU16(char *str) {
  uint16_t val = 0, d;
  if (str == 0) return 0;
  while (*str >= '0' && *str <= '9') {
    d = (uint16_t)(*str - '0');
    if (val > 6553u) return 0xFFFFu;                 /* 再乘 10 必溢出 */
    if (val == 6553u && d > 5u) return 0xFFFFu;      /* 65530+d > 65535 */
    val = (uint16_t)(val * 10u + d);
    str++;
  }
  return val;
}

static uint8_t CMD_Atoi(char *str) {
  uint16_t v = CMD_AtoU16(str);
  return (uint8_t)(v > 0xFFu ? 0xFFu : v);
}

/* 使用率(%)：全 16 位实现，替代 (uint32_t)used*100/total 的 long 运算。
 * 做法：把 used/total 同步右移，直到两者都 <=255，此时 used*100 最大 25500，
 * 一次 16 位除法就能得到结果；同步移位只损失 1 个百分点的精度（旧 long 写法
 * 需要链接 ?C?ULDIV/?C?LMUL，约 150 字节）。 */
static uint8_t CMD_UsagePct(uint16_t used, uint16_t total) {
  if (total == 0) return 0;
  if (used >= total) return 100;
  while (used > 255u || total > 255u) {
    used  >>= 1;
    total >>= 1;
  }
  return (uint8_t)((used * 100u) / total);
}

static uint8_t CMD_HexNibble(char c) {
  if (c >= '0' && c <= '9') return (uint8_t)(c - '0');
  if (c >= 'A' && c <= 'F') return (uint8_t)(c - 'A' + 10);
  if (c >= 'a' && c <= 'f') return (uint8_t)(c - 'a' + 10);
  return 0xFF;
}

static uint8_t CMD_HexToBytes(char *hex, uint8_t *buf, uint8_t max) {
  uint8_t n = 0, hi, lo;
  if (hex == 0) return 0;
  while (hex[0] && hex[1] && n < max) {
    hi = CMD_HexNibble(hex[0]);
    lo = CMD_HexNibble(hex[1]);
    if (hi == 0xFF || lo == 0xFF) break;
    buf[n++] = (uint8_t)((hi << 4) | lo);
    hex += 2;
  }
  return n;
}

static int CMD_Split(char *str, char delim, char **tokens, int max_tokens) {
  int count = 0;
  if (str == 0) return 0;
  while (count < max_tokens) {
    tokens[count++] = str;
    while (*str != '\0' && *str != delim) str++;
    if (*str == '\0') break;
    *str++ = '\0';
  }
  return count;
}

/* 标志字节是否明显损坏：正常只用到低 5 位（FLAG_INITIALIZED ~ FLAG_FILE_ENCRYPT）。
 * 空片/未编程的 24C64 读出来是 0xFF，高位全 1，这里一眼就能挡掉。 */
static uint8_t CMD_FlagsBroken(uint8_t flags) {
  return (uint8_t)((flags & (uint8_t)~0x1Fu) != 0);
}

static uint8_t CMD_CheckAuth(void) {
  cfg_t cfg;
  ConfigMgr_Load(&cfg);
  /* 空片(全 0xFF)必须当成「未初始化」：0xFF 的 bit0 正好等于 FLAG_INITIALIZED，
   * 只判这一位会把没写过的片子误判成已初始化。正常标志字节只有低 5 位有效。 */
  if (CMD_FlagsBroken(cfg.flags) || !(cfg.flags & FLAG_INITIALIZED)) {
    CMD_Reply("ERR", ERR_NOT_AUTH); return 0;
  }
  if ((cfg.flags & FLAG_PWD_AUTH) && !s_authed) {
    uint8_t i, allzero = 1;
    for (i = 0; i < 16; i++) { if (cfg.pwd_hash[i] != 0) { allzero = 0; break; } }
    if (!allzero) { CMD_Reply("ERR", ERR_NOT_AUTH); return 0; }
    s_authed = 1;
  }
  return 1;
}

static uint8_t CMD_CheckWriteProtect(void) {
  cfg_t cfg;
  ConfigMgr_Load(&cfg);
  if (cfg.flags & FLAG_READ_ONLY) { CMD_Reply("ERR", ERR_WRITE_PROTECT); return 0; }
  return 1;
}

/* 密码比对：返回 1 匹配、0 不匹配、2 未设置密码。
 * 复用调用方已有的 cfg 缓存，不额外占用持久变量。 */
static uint8_t CMD_PwdMatches(cfg_t *cfg, char *pass) {
  uint8_t hash[16];
  uint8_t i, match = 1, allzero = 1;
  for (i = 0; i < 16; i++) { if (cfg->pwd_hash[i] != 0) { allzero = 0; break; } }
  if (allzero) return 2;
  FeatTag_Checksum(pass, (uint8_t)strlen(pass), hash);
  for (i = 0; i < 16; i++) { if (cfg->pwd_hash[i] != hash[i]) { match = 0; break; } }
  return match;
}

/* 命令统一前置：鉴权 (+ 只读锁)。
 * need_write=1 时同时检查写保护。返回 0 表示已被拒绝（已回 ERR）。
 * 注：原来的"任务状态码"(s_task / TASK_*)机制已移除——AT+STATUS 这条指令
 * 上位机侧早已废弃（ParserCoreModel/ParserMiscModel 都注明不再处理 STATUS），
 * 保留下来的只是每次命令进出各写一次全局变量，纯浪费 Flash。 */
static uint8_t CMD_Begin(uint8_t need_write) {
  if (!CMD_CheckAuth()) return 0;
  if (need_write && !CMD_CheckWriteProtect()) return 0;
  return 1;
}

#if ARCHU_KEEP_UNUSED_API
/* 会话超时相关接口：本工程没有定时器中断去周期调用 CMD_SessionTick()，
 * 所以 s_auth_tick 只被赋值、从不递减，鉴权会话实际不会超时。
 * 真要启用"验证后 N 个 tick 自动失效"，需要一个定时器 ISR 调 CMD_SessionTick()，
 * 那时把 ARCHU_KEEP_UNUSED_API 置 1 即可。 */
uint8_t CMD_IsAuthorized(void) { return s_authed; }

void CMD_SessionTick(void) {
  if (s_authed && s_auth_tick > 0) { if (--s_auth_tick == 0) s_authed = 0; }
}

void CMD_PARSER_SET_STORAGE(uint16_t addr) { s_storage_size = addr; }
#endif /* ARCHU_KEEP_UNUSED_API */

/* ---- Block table management ---- */

/* 块目录项落盘只占 29 字节（2B ID + 20B 名字 + 1B flags + 3×2B），
 * structure 里的 data_start/data_used 从不落盘，所以槽间距仍是 37。
 * 一次顺序读 29 字节即可拿到全部字段 —— 原来是 1 次 2B + 20 次单字节 + 1 次 + 3 次 2B
 * 共 25 个 I2C 事务，扫 64 个槽就是 1600 个事务，光总线开销就要几十毫秒。 */
#define BLK_REC_USED   29u
static uint8_t xdata s_blkbuf[BLK_REC_USED];

static uint8_t CMD_ReadBlockSlot(uint16_t idx, block_entry_t *out) {
  uint16_t off = (uint16_t)(FIRST_BLOCK_BLOCKTAB + idx * BLK_REC_SIZE);
  uint8_t  j;
  if (idx >= BLOCK_TAB_MAX) return 0;
  EEPROM_SetAddress(IC_0_24C64);   /* 本函数只碰第一片，别依赖调用者的残留状态 */
  if (!EEPROM_ReadBytes(off, s_blkbuf, (uint8_t)BLK_REC_USED)) return 0;
  out->block_id = (uint16_t)s_blkbuf[0] | ((uint16_t)s_blkbuf[1] << 8);
  /* ★ 空槽有两种表示，必须都挡掉：
   *   - 0xFFFF：被 CMD_WriteU16(off, 0xFFFF) 主动清空过的槽；
   *   - 0x0000：整片被 AT+INIT / 格式化填 0x00 之后的样子。
   * 只挡 0xFFFF 时，清完片的块表会被当成 64 个全 0 的合法块，
   * AT+INFO / AT+GET+ALL+BLOCK 再逐块扫键索引，一条命令能跑好几分钟。
   * 块 ID 从 1 开始分配，0 永远不是合法 ID。 */
  if (out->block_id == 0xFFFF || out->block_id == 0x0000) return 0;
  for (j = 0; j < BLOCK_NAME_LEN; j++)
    out->name[j] = s_blkbuf[2 + j];
  out->flags        = s_blkbuf[2 + BLOCK_NAME_LEN];
  out->kv_count     = (uint16_t)s_blkbuf[3 + BLOCK_NAME_LEN]
                    | ((uint16_t)s_blkbuf[4 + BLOCK_NAME_LEN] << 8);
  out->kv_index_off = (uint16_t)s_blkbuf[5 + BLOCK_NAME_LEN]
                    | ((uint16_t)s_blkbuf[6 + BLOCK_NAME_LEN] << 8);
  out->kv_index_len = (uint16_t)s_blkbuf[7 + BLOCK_NAME_LEN]
                    | ((uint16_t)s_blkbuf[8 + BLOCK_NAME_LEN] << 8);
  out->data_start   = 0;
  out->data_used    = 0;
  return 1;
}

static void CMD_WriteBlockSlot(uint16_t idx, const block_entry_t *blk) {
  uint16_t off = (uint16_t)(FIRST_BLOCK_BLOCKTAB + idx * BLK_REC_SIZE);
  uint8_t  j;
  EEPROM_SetAddress(IC_0_24C64);   /* 本函数只碰第一片，显式设片选，别依赖调用者的残留状态 */
  CMD_WriteU16(off, blk->block_id);
  for (j = 0; j < BLOCK_NAME_LEN; j++)
    EEPROM_WriteByte((uint16_t)(off + 2 + j), blk->name[j]);
  EEPROM_WriteByte((uint16_t)(off + 2 + BLOCK_NAME_LEN), blk->flags);
  CMD_WriteU16((uint16_t)(off + 3 + BLOCK_NAME_LEN), blk->kv_count);
  CMD_WriteU16((uint16_t)(off + 5 + BLOCK_NAME_LEN), blk->kv_index_off);
  CMD_WriteU16((uint16_t)(off + 7 + BLOCK_NAME_LEN), blk->kv_index_len);
}

static void CMD_ClearBlockSlot(uint16_t idx) {
  uint16_t off = (uint16_t)(FIRST_BLOCK_BLOCKTAB + idx * BLK_REC_SIZE);
  uint8_t  j;
  CMD_WriteU16(off, 0xFFFF);
  for (j = 0; j < BLOCK_NAME_LEN; j++) EEPROM_WriteByte((uint16_t)(off + 2 + j), 0x00);
  EEPROM_WriteByte((uint16_t)(off + 2 + BLOCK_NAME_LEN), 0x00);
}

static uint16_t CMD_FindFreeBlockSlot(void) {
  uint16_t i, id;
  EEPROM_SetAddress(IC_0_24C64);   /* 块表在第一片 */
  for (i = 0; i < BLOCK_TAB_MAX; i++) {
    id = CMD_ReadU16((uint16_t)(FIRST_BLOCK_BLOCKTAB + i * BLK_REC_SIZE));
    /* 0xFFFF = 主动清空过；0x0000 = 刚被 AT+INIT 清片。
     * 只认 0xFFFF 的话，初始化完的片子会「一个空槽都找不到」，
     * AT+CREATE+BLOCK 直接回 ERR+8（位图满）。 */
    if (id == 0xFFFF || id == 0x0000) return i;
  }
  return 0xFFFF;
}

static uint16_t CMD_NextBlockId(void) {
  uint16_t i, max_id = 0;
  for (i = 0; i < BLOCK_TAB_MAX; i++) {
    block_entry_t b;
    if (!CMD_ReadBlockSlot(i, &b)) continue;
    if (b.block_id > max_id) max_id = b.block_id;
  }
  return (uint16_t)(max_id + 1);
}

static uint16_t CMD_LoadBlockById(uint16_t want_id, block_entry_t *out) {
  uint16_t i;
  for (i = 0; i < BLOCK_TAB_MAX; i++) {
    if (!CMD_ReadBlockSlot(i, out)) continue;
    if (out->block_id == want_id) return i;
  }
  return 0xFFFF;
}

static uint16_t CMD_LoadBlockByName(char *name, block_entry_t *out) {
  uint16_t i;
  uint8_t  j;
  for (i = 0; i < BLOCK_TAB_MAX; i++) {
    if (!CMD_ReadBlockSlot(i, out)) continue;
    for (j = 0; j < BLOCK_NAME_LEN; j++) {
      if (name[j] == '\0') break;
      if (out->name[j] != (uint8_t)name[j]) break;
    }
    if (name[j] == '\0') return i;
  }
  return 0xFFFF;
}

static uint8_t CMD_BlockNameExists(char *name) {
  block_entry_t b;
  return (CMD_LoadBlockByName(name, &b) != 0xFFFF) ? 1 : 0;
}

static void CMD_SetBlockName(block_entry_t *blk, char *name) {
  uint8_t j;
  for (j = 0; j < BLOCK_NAME_LEN; j++) blk->name[j] = 0;
  if (name == 0) return;
  for (j = 0; j < BLOCK_NAME_LEN && name[j] != '\0'; j++) blk->name[j] = (uint8_t)name[j];
}

static void CMD_GetBlockName(const block_entry_t *blk, char *out) {
  uint8_t j;
  for (j = 0; j < BLOCK_NAME_LEN; j++) out[j] = (char)blk->name[j];
  out[BLOCK_NAME_LEN] = '\0';
}

/* ---- KV index management ---- */

static uint16_t CMD_KvEntryOff(uint16_t idx) {
  return (uint16_t)(FIRST_BLOCK_KVIDX + idx * KVIDX_REC_SIZE);
}

/* 键索引项一次性读进来再拆字段。
 * 原来调 7 次 CMD_ReadU16/EEPROM_ReadByte，等于发 7 个完整 I2C 事务（35 字节开销）；
 * 现在 1 个事务读 13 字节，快 3~4 倍。CMD_FindKeyIdx 要扫 128 项，这个差别是秒级的。 */
static uint8_t xdata s_kvbuf[KVIDX_REC_SIZE];

static void CMD_ReadKvEntry(uint16_t idx, kv_entry_t *e) {
  uint16_t off = CMD_KvEntryOff(idx);
  EEPROM_SetAddress(IC_0_24C64);   /* 本函数只碰第一片，别依赖调用者的残留状态 */
  if (!EEPROM_ReadBytes(off, s_kvbuf, (uint8_t)KVIDX_REC_SIZE)) {
    e->block_id = 0xFFFF;          /* 读失败当作空槽，避免上层误判 */
    e->flags    = 0;
    return;
  }
  e->block_id  = (uint16_t)s_kvbuf[0] | ((uint16_t)s_kvbuf[1] << 8);
  e->key_len   = (uint16_t)s_kvbuf[2] | ((uint16_t)s_kvbuf[3] << 8);
  e->key_off   = (uint16_t)s_kvbuf[4] | ((uint16_t)s_kvbuf[5] << 8);
  e->slave     = s_kvbuf[6];
  e->data_addr = (uint16_t)s_kvbuf[7]  | ((uint16_t)s_kvbuf[8]  << 8);
  e->data_len  = (uint16_t)s_kvbuf[9]  | ((uint16_t)s_kvbuf[10] << 8);
  e->enc_algo  = s_kvbuf[11];
  e->flags     = s_kvbuf[12];
}

static void CMD_WriteKvEntry(uint16_t idx, const kv_entry_t *e) {
  uint16_t off = CMD_KvEntryOff(idx);
  EEPROM_SetAddress(IC_0_24C64);   /* 本函数只碰第一片，显式设片选，别依赖调用者的残留状态 */
  CMD_WriteU16((uint16_t)(off + 0), e->block_id);
  CMD_WriteU16((uint16_t)(off + 2), e->key_len);
  CMD_WriteU16((uint16_t)(off + 4), e->key_off);
  EEPROM_WriteByte((uint16_t)(off + 6), e->slave);
  CMD_WriteU16((uint16_t)(off + 7), e->data_addr);
  CMD_WriteU16((uint16_t)(off + 9), e->data_len);
  EEPROM_WriteByte((uint16_t)(off + 11), e->enc_algo);
  EEPROM_WriteByte((uint16_t)(off + 12), e->flags);
}

static uint16_t CMD_FindKeyIdx(uint16_t block_id, const char *key) {
  uint16_t klen = (uint16_t)strlen(key);
  uint16_t i;
  for (i = 0; i < KVIDX_MAX; i++) {
    kv_entry_t e;
    uint16_t k;
    CMD_ReadKvEntry(i, &e);
    if (e.block_id != block_id) continue;
    if (!(e.flags & KV_FLAG_VALID)) continue;
    if (e.key_len != klen) continue;
    for (k = 0; k < klen; k++) {
      if (EEPROM_ReadByte((uint16_t)(e.key_off + k)) != (uint8_t)key[k]) break;
    }
    if (k == klen) return i;
  }
  return 0xFFFF;
}

static uint16_t CMD_AllocKvSlot(void) {
  uint16_t i, id;
  EEPROM_SetAddress(IC_0_24C64);   /* 键索引在第一片 */
  for (i = 0; i < KVIDX_MAX; i++) {
    id = CMD_ReadU16(CMD_KvEntryOff(i));
    if (id == 0xFFFF || id == 0x0000) return i;   /* 0 = 清片后的空槽，理由同块表 */
  }
  return 0xFFFF;
}

static uint16_t CMD_KeyPoolAlloc(uint16_t len) {
  uint16_t i, end = (uint16_t)(FIRST_BLOCK_KVIDX + KVIDX_MAX * KVIDX_REC_SIZE);
  for (i = 0; i < KVIDX_MAX; i++) {
    kv_entry_t e;
    CMD_ReadKvEntry(i, &e);
    if (e.block_id == 0xFFFF) continue;
    if ((uint16_t)(e.key_off + e.key_len) > end) end = (uint16_t)(e.key_off + e.key_len);
  }
  /* 原来的 (uint32_t)end + len > FIRST_BLOCK_BITMAP 会拉进 long 运算库；
   * 改成先判 len 上限、再比较，全 16 位。 */
  if (len > FIRST_BLOCK_BITMAP) return 0xFFFF;
  if (end > (uint16_t)(FIRST_BLOCK_BITMAP - len)) return 0xFFFF;
  return end;
}

/* ---- Data plane KV_RECORD serialization ---- */

static uint16_t CMD_KvRecLen(uint16_t key_len, uint16_t val_len) {
  return (uint16_t)(KV_REC_HDR_LEN + key_len + val_len + 2 + 1 + 1);
}

static uint16_t CMD_AppendKvRecord(uint16_t block_id, const char *key,
                                   const uint8_t *value, uint16_t val_len,
                                   uint8_t enc_algo, uint8_t flags) {
  uint16_t key_len = (uint16_t)strlen(key);
  uint16_t total   = CMD_KvRecLen(key_len, val_len);
  uint16_t addr, total_cap;
  uint16_t i;

  /* ★★★ 必须先切回第一片再读配置区。
   * 调用者常常刚从 CMD_DeleteKvRecord() 出来，而后者在结尾把片选停在了第二片
   * （EEPROM_SetAddress(IC_1_24CXX)）。如果这里直接 CMD_ReadU16(CFG_ADDR_DATA_NEXT)，
   * 读到的是**第二片数据区的内容**而不是第一片的配置字段，于是「下一可用地址」
   * 变成垃圾值 → 越界判定返回 0xFFFF → 上层报 ERR+6 数据片已满，
   * 而实际空闲 8KB。这个 bug 在 AT+UPDATE+KEY 上稳定复现。 */
  EEPROM_SetAddress(IC_0_24C64);
  addr      = CMD_ReadU16(CFG_ADDR_DATA_NEXT);
  total_cap = CMD_ReadU16(CFG_ADDR_DATA_TOTAL);

  if (total_cap < DATA_BODY_START) return 0xFFFF;
  if (addr < DATA_BODY_START) return 0xFFFF;
  /* 原 (uint32_t)addr + total > total_cap；改 16 位减法比较，避免 long 库 */
  if (addr > total_cap) return 0xFFFF;
  if (total > (uint16_t)(total_cap - addr)) return 0xFFFF;

  EEPROM_SetAddress(IC_1_24CXX);
  EEPROM_WriteByte((uint16_t)(addr + 0x00), KV_REC_MAGIC);
  EEPROM_WriteByte((uint16_t)(addr + 0x01), KV_REC_STATE_VALID);
  CMD_WriteU16((uint16_t)(addr + KV_OFF_BLOCK_ID), block_id);
  CMD_WriteU16((uint16_t)(addr + KV_OFF_KEY_LEN), key_len);
  CMD_WriteU16((uint16_t)(addr + KV_OFF_VAL_LEN), val_len);
  EEPROM_WriteByte((uint16_t)(addr + KV_OFF_ENC_ALGO), enc_algo);
  EEPROM_WriteByte((uint16_t)(addr + KV_OFF_FLAGS), flags);
  EEPROM_WriteByte((uint16_t)(addr + KV_OFF_IV_LEN), 0);
  EEPROM_Fill((uint16_t)(addr + KV_OFF_IV), 16, 0x00);
  EEPROM_WriteByte((uint16_t)(addr + KV_OFF_TAG_LEN), 0);
  EEPROM_Fill((uint16_t)(addr + KV_OFF_TAG), 16, 0x00);
  for (i = 0; i < key_len; i++)
    EEPROM_WriteByte((uint16_t)(addr + KV_OFF_KEY + i), (uint8_t)key[i]);
  for (i = 0; i < val_len; i++)
    EEPROM_WriteByte((uint16_t)(addr + KV_OFF_KEY + key_len + i), value[i]);
  {
    uint16_t crc_addr = (uint16_t)(addr + KV_OFF_KEY + key_len + val_len);
    uint16_t crc = 0;
    for (i = 0; i < val_len; i++) crc = (uint16_t)(crc + (uint16_t)value[i] * (i + 1));
    CMD_WriteU16(crc_addr, crc);
    EEPROM_WriteByte((uint16_t)(crc_addr + 2), KV_REC_VER);
    EEPROM_WriteByte((uint16_t)(crc_addr + 3), KV_REC_ETX);
  }
  addr = (uint16_t)(addr + total);
  /* 上面写记录时片选被切到了第二片，统计字段在第一片，这里必须切回来，
   * 否则 DATA_NEXT/USED/FREE/USAGE 全被写到第二片的数据区里，
   * 表现为「每写一次就覆盖上一次的记录」且 GET+SIZE 永远显示 used=0。 */
  EEPROM_SetAddress(IC_0_24C64);
  CMD_WriteU16(CFG_ADDR_DATA_NEXT, addr);
  {
    uint16_t used = CMD_ReadU16(CFG_ADDR_DATA_USED);
    uint16_t hwm  = CMD_ReadU16(CFG_ADDR_DATA_HWM);
    used = (uint16_t)(used + total);
    if (addr > hwm) hwm = addr;
    CMD_WriteU16(CFG_ADDR_DATA_USED, used);
    CMD_WriteU16(CFG_ADDR_DATA_HWM, hwm);
    if (total_cap > 0) {
      CMD_WriteU16(CFG_ADDR_DATA_FREE, (uint16_t)(total_cap - used));
      EEPROM_WriteByte(CFG_ADDR_DATA_USAGE, CMD_UsagePct(used, total_cap));
    }
  }
  return (uint16_t)(addr - total);
}

/* 读记录头部长度字段：val_len 经 *val_len 返回，key_len 作返回值。
 * 记录地址非法或魔数不符时返回 0xFFFF。集中处理、避免各站重复算偏移。 */
static uint16_t CMD_ReadKvRecordLens(uint16_t data_addr, uint16_t *val_len) {
  if (data_addr < DATA_BODY_START) return 0xFFFF;
  EEPROM_SetAddress(IC_1_24CXX);
  if (EEPROM_ReadByte(data_addr) != KV_REC_MAGIC) return 0xFFFF;
  *val_len = CMD_ReadU16((uint16_t)(data_addr + KV_OFF_VAL_LEN));
  return CMD_ReadU16((uint16_t)(data_addr + KV_OFF_KEY_LEN));
}

static void CMD_DeleteKvRecord(uint16_t data_addr) {
  if (data_addr < DATA_BODY_START) return;
  EEPROM_SetAddress(IC_1_24CXX);
  EEPROM_WriteByte((uint16_t)(data_addr + 0x01), KV_REC_STATE_DEL);
}

/* 通用槽位释放：删数据记录(墓碑) + 清索引项(block_id 置 0xFFFF)。
 * 复用于 DELETE KEY / 块清理 / 块格式化，避免三处各写一遍。 */
static void CMD_FreeKvSlot(uint16_t idx) {
  kv_entry_t e;
  CMD_ReadKvEntry(idx, &e);
  if (e.block_id == 0xFFFF) return;
  if (e.flags & KV_FLAG_VALID) CMD_DeleteKvRecord(e.data_addr);
  EEPROM_SetAddress(IC_0_24C64);
  CMD_WriteU16(CMD_KvEntryOff(idx), 0xFFFF);
}

static uint8_t CMD_UpdateKvRecordValue(uint16_t data_addr, const uint8_t *value, uint16_t val_len) {
  uint16_t key_len, i;
  if (data_addr < DATA_BODY_START) return 0;
  EEPROM_SetAddress(IC_1_24CXX);
  if (EEPROM_ReadByte(data_addr) != KV_REC_MAGIC) return 0;
  key_len = CMD_ReadU16((uint16_t)(data_addr + KV_OFF_KEY_LEN));
  for (i = 0; i < val_len; i++)
    EEPROM_WriteByte((uint16_t)(data_addr + KV_OFF_KEY + key_len + i), value[i]);
  return 1;
}

/* 统一入口：block_flag=="0" 时按名字定位，否则按数字 id 定位。
 * 找到返回槽位索引(0..BLOCK_TAB_MAX-1)，未找到返回 0xFFFF。 */
static uint16_t CMD_ResolveBlock(char *block_flag, char *block_identifier,
                                 block_entry_t *out) {
  if (CMD_Compare(block_flag, "0"))
    return CMD_LoadBlockByName(block_identifier, out);
  return CMD_LoadBlockById(CMD_AtoU16(block_identifier), out);
}

/* 统一的 KV 写入：idx==0xFFFF 表示新建（分配槽位/键池，kv_count+1），
 * 否则更新既有槽位（等长原地覆写，否则删旧记录+追新记录+回写索引）。
 * 成功返回 ERR_OK；已回带 ERR 应答。 */
static uint8_t CMD_PutKeyValue(block_entry_t *blk, uint16_t blk_slot,
                               uint16_t idx, const char *key,
                               const uint8_t *value, uint16_t val_len) {
  kv_entry_t e;
  uint16_t key_len = (uint16_t)strlen(key);
  uint16_t kv_slot = idx, key_off, data_addr;

  if (key_len == 0) { CMD_Reply("ERR", ERR_PARAM); return ERR_PARAM; }

  if (idx == 0xFFFF) {
    /* 新建：分配索引槽 + 键池空间 */
    kv_slot = CMD_AllocKvSlot();
    if (kv_slot == 0xFFFF) { CMD_Reply("ERR", ERR_BITMAP_FULL); return ERR_BITMAP_FULL; }
    EEPROM_SetAddress(IC_0_24C64);
    key_off = CMD_KeyPoolAlloc(key_len);
    if (key_off == 0xFFFF) { CMD_Reply("ERR", ERR_DATA_FULL); return ERR_DATA_FULL; }
    { uint16_t i; for (i = 0; i < key_len; i++)
        EEPROM_WriteByte((uint16_t)(key_off + i), (uint8_t)key[i]); }
    e.enc_algo = ENC_ALGO_NONE;
    e.flags    = KV_FLAG_VALID;
  } else {
    /* 更新：读旧索引项，等长就地覆写，否则删旧+追新 */
    CMD_ReadKvEntry(idx, &e);
    if (e.data_len == val_len && CMD_UpdateKvRecordValue(e.data_addr, value, val_len)) {
      return ERR_OK;
    }
    key_off = e.key_off;
    if (e.flags & KV_FLAG_VALID) CMD_DeleteKvRecord(e.data_addr);
  }

  data_addr = CMD_AppendKvRecord(blk->block_id, key, value, val_len,
                                 e.enc_algo, KV_FLAG_VALID);
  if (data_addr == 0xFFFF) { CMD_Reply("ERR", ERR_DATA_FULL); return ERR_DATA_FULL; }

  e.block_id  = blk->block_id;
  e.key_len   = key_len;
  e.key_off   = key_off;
  e.slave     = IC_1_24CXX;
  e.data_addr = data_addr;
  e.data_len  = val_len;
  EEPROM_SetAddress(IC_0_24C64);
  CMD_WriteKvEntry(kv_slot, &e);
  if (idx == 0xFFFF) {
    blk->kv_count = (uint16_t)(blk->kv_count + 1);
    CMD_WriteBlockSlot(blk_slot, blk);
  }
  return ERR_OK;
}

static uint8_t CMD_DoCreateBlock(char *name) {
  block_entry_t blk;
  uint16_t slot;
  if (name == 0 || strlen(name) == 0) { CMD_Reply("ERR", ERR_PARAM); return 0; }
  if (CMD_BlockNameExists(name)) { CMD_Reply("ERR", ERR_BLOCK_EXIST); return 0; }
  slot = CMD_FindFreeBlockSlot();
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BITMAP_FULL); return 0; }
  blk.block_id     = CMD_NextBlockId();
  CMD_SetBlockName(&blk, name);
  blk.flags        = 0;
  blk.kv_count     = 0;
  blk.kv_index_off = FIRST_BLOCK_KVIDX;
  blk.kv_index_len = 0;
  CMD_WriteBlockSlot(slot, &blk);
  Uart1_SendString("DATA+");
  Uart1_SendNumber(blk.block_id);
  Uart1_SendString("\r\n");
  return 1;
}

static uint8_t CMD_DoCreateKey(char *block_flag, char *block_identifier,
                               char *key, char *value) {
  block_entry_t blk;
  uint16_t slot;
  uint16_t val_len = (uint16_t)strlen(value);

  slot = CMD_ResolveBlock(block_flag, block_identifier, &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return 0; }
  if (CMD_FindKeyIdx(blk.block_id, key) != 0xFFFF) { CMD_Reply("ERR", ERR_KEY_EXIST); return 0; }
  return (CMD_PutKeyValue(&blk, slot, 0xFFFF, key, (const uint8_t *)value, val_len) == ERR_OK);
}

static void CMD_EmitBlockKv(uint16_t block_id) {
  uint16_t i, count = 0;
  for (i = 0; i < KVIDX_MAX; i++) {
    kv_entry_t e;
    uint16_t k, val_len, key_len;
    CMD_ReadKvEntry(i, &e);
    if (e.block_id != block_id) continue;
    if (!(e.flags & KV_FLAG_VALID)) continue;
    if (count > 0) Uart1_SendString(",");
    for (k = 0; k < e.key_len; k++)
      Uart1_SendByte(EEPROM_ReadByte((uint16_t)(e.key_off + k)));
    Uart1_SendString("=");
    key_len = CMD_ReadKvRecordLens(e.data_addr, &val_len);
    if (key_len == 0xFFFF) { count++; continue; }
    for (k = 0; k < val_len; k++)
      Uart1_SendByte(EEPROM_ReadByte((uint16_t)(e.data_addr + KV_OFF_KEY + key_len + k)));
    count++;
  }
}

static void CMD_EmitBlockEntry(block_entry_t *blk) {
  char name[BLOCK_NAME_LEN + 1];
  CMD_GetBlockName(blk, name);
  Uart1_SendString("[");
  Uart1_SendString(name);
  Uart1_SendString(";");
  Uart1_SendNumber(blk->block_id);
  Uart1_SendString("](");
  /* ★ 空块直接闭合，别再去扫那 128 项键索引。
   *   CMD_EmitBlockKv() 每项要读 14 个 EEPROM 字节，128 项 ≈ 1.8 秒；
   *   而 AT+GET+ALL+BLOCK 是逐块输出的，于是每个空块之间都会停顿 1.8 秒。
   *   上位机的静默窗口等不了这么久，只收到 "DATA+[set;1](" 就收工了，
   *   块列表里一个块都解析不出来（现场症状：提示创建成功但列表空白、块数 0）。
   *   块目录里本来就存了 kv_count，为 0 说明该块没有键，直接给 "()" 即可。 */
  if (blk->kv_count > 0) {
    CMD_EmitBlockKv(blk->block_id);
  }
  Uart1_SendString(")");
}

static void CMD_PurgeBlockKv(uint16_t block_id) {
  uint16_t i;
  for (i = 0; i < KVIDX_MAX; i++) {
    kv_entry_t e;
    CMD_ReadKvEntry(i, &e);
    if (e.block_id != block_id) continue;
    CMD_FreeKvSlot(i);
  }
}

static void CMD_EmitAllBlocks(void) {
  block_entry_t blk;
  uint16_t i, n = 0;
  Uart1_SendString("DATA+");
  for (i = 0; i < BLOCK_TAB_MAX; i++) {
    if (!CMD_ReadBlockSlot(i, &blk)) continue;
    if (n > 0) Uart1_SendString("|");
    CMD_EmitBlockEntry(&blk);
    n++;
  }
  Uart1_SendString("\r\n");
}

/* 删除一个已定位的块：清空其 KV 并释放块表槽位。block_flag=="0" 用名字定位。 */
static void CMD_DoDeleteBlock(char *block_flag, char *block_identifier, uint8_t by_id) {
  block_entry_t blk;
  uint16_t slot;
  if (by_id)
    slot = CMD_LoadBlockById(CMD_AtoU16(block_identifier), &blk);
  else
    slot = CMD_ResolveBlock(block_flag, block_identifier, &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  CMD_PurgeBlockKv(blk.block_id);
  EEPROM_SetAddress(IC_0_24C64);
  CMD_ClearBlockSlot(slot);
  CMD_Reply("RESULT", ERR_OK);
}

/* ---- Start commands ---- */

void CMD_INIT(char *device_name, char *password,
              uint8_t encrypt_type, uint8_t data_size_code) {
  cfg_t cfg;
  if (device_name == 0 || strlen(device_name) == 0) { CMD_Reply("ERR", ERR_PARAM); return; }
  if (data_size_code > DATA_SIZE_MAX) { CMD_Reply("ERR", ERR_SIZE_CODE_INVALID); return; }
  if (data_size_code == 0) data_size_code = DATA_SIZE_24C64;

  /* ★ 顺序很重要，别倒过来：
   *   StorageMgr_InitDevice() 内部会 EEPROM_Fill(0, 8KB, 0x00) 整片清零。
   *   旧代码先 ConfigMgr_Save() 再调它，结果设备名和密码摘要刚写进去就被
   *   下一次整片清零擦掉了（表现为 AT+INIT 之后 INFO 里设备名空白、密码变 DISABLED）。
   *   现在改成：先清片+写布局裸字段，最后写配置区（名字/密码/校验和）。
   *   顺带把重复的那次 8KB 清零也去掉，AT+INIT 的耗时从约 82 秒降到 1.3 秒。 */
#if ARCHU_INIT_TRACE
  Uart1_SendString("<I1>"); Uart1_SendString("\r\n");
#endif

  StorageMgr_InitDevice(data_size_code);

#if ARCHU_INIT_TRACE
  Uart1_SendString("<I2>"); Uart1_SendString("\r\n");
#endif

  ConfigMgr_Defaults(&cfg);
  ConfigMgr_SetName(&cfg, device_name);
  ConfigMgr_SetPassword(&cfg, password);
  cfg.encrypt = encrypt_type;
  cfg.flags |= FLAG_INITIALIZED;

#if ARCHU_INIT_TRACE
  Uart1_SendString("<I3>"); Uart1_SendString("\r\n");
#endif

  ConfigMgr_Save(&cfg);

  s_authed = 1;
  s_auth_tick = SESSION_TIMEOUT_TICKS;
  CMD_Reply("RESULT", ERR_OK);
}

void CMD_ECHO(void) { CMD_Reply("RESULT", ERR_OK); }

void CMD_INFO(void) {
  uint8_t i;
  uint8_t flags, enc_type, block_cnt = 0;
  uint16_t key_cnt = 0;
  char name[CFG_NAME_LEN + 1];

  flags = ConfigMgr_GetFlags();
  /* 空片(全 0xFF) 或标志字节损坏 -> 回 INIT=0+版本，让主机走初始化流程。
   * 否则 INFO 会带着一片 0xFF 的垃圾设备名出去，
   * 上位机 ParseInfoResponse 拿到非空名字，判定成「不是 ArchivumU 设备」。 */
  if (CMD_FlagsBroken(flags) || !(flags & FLAG_INITIALIZED)) {
    Uart1_SendString("INIT=0+");
    Uart1_SendString(FIRMWARE_VERSION);
    Uart1_SendString("\r\n");
    return;
  }
  for (i = 0; i < CFG_NAME_LEN; i++) name[i] = (char)EEPROM_ReadByte(CFG_ADDR_NAME + i);
  name[CFG_NAME_LEN] = '\0';
  {
    block_entry_t blk;
    uint16_t b;
    for (b = 0; b < BLOCK_TAB_MAX; b++) {
      if (!CMD_ReadBlockSlot(b, &blk)) continue;
      block_cnt++;
      /* ★ 这里原来是对每个块再扫一遍全部 KVIDX 项来找归属：
       *     64 个块 x 128 项 x 每次 CMD_ReadKvEntry 的 14 个 EEPROM 访问
       *     = 约 11 万次字节读，AT+INFO 要跑几十秒到几分钟。
       *   块目录项里本来就存了 kv_count（CMD_WriteBlockSlot 维护），直接用即可。
       *   代价是 kv_count 一旦写坏，INFO 的键数会跟着错——但换来的是
       *   一条查询从「分钟级」变成「百毫秒级」，这个取舍值得。 */
      key_cnt = (uint16_t)(key_cnt + blk.kv_count);
    }
  }
  enc_type = EEPROM_ReadByte(CFG_ADDR_ENC_ALGO);
  Uart1_SendString("INFO+");
  Uart1_SendString(name);
  Uart1_SendString("+");
  Uart1_SendString(FIRMWARE_VERSION);
  Uart1_SendString("+");
  Uart1_SendString((flags & FLAG_PWD_AUTH) ? "ENABLED" : "DISABLED");
  Uart1_SendString("+");
  Uart1_SendNumber(ConfigMgr_GetAccessCount());
  Uart1_SendString("+");
  Uart1_SendNumber(block_cnt);
  Uart1_SendString("+");
  Uart1_SendNumber(key_cnt);
  Uart1_SendString("+");
  switch (enc_type) {
    case ENC_ALGO_AES128_CBC: Uart1_SendString("AES");   break;
    case ENC_ALGO_AES128_GCM: Uart1_SendString("AES");   break;
    case ENC_ALGO_XOR:        Uart1_SendString("XOR");   break;
    case ENC_ALGO_CAESAR:     Uart1_SendString("CESAR"); break;
    case ENC_ALGO_RC4:        Uart1_SendString("RC4");   break;
    default:                  Uart1_SendString("NON");   break;
  }
  Uart1_SendString("+");
  Uart1_SendNumber((uint16_t)((uint16_t)EEPROM_ReadByte(CFG_ADDR_DEV_SIZE) * 2048));
  Uart1_SendString("\r\n");
}

void CMD_USAGE(void) {
  Uart1_SendString("USAGE+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_TOTAL));
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_USED));
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_FREE));
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_HWM));
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_NEXT));
  Uart1_SendString("+");
  Uart1_SendNumber(EEPROM_ReadByte(CFG_ADDR_DATA_USAGE));
  Uart1_SendString("\r\n");
}

void CMD_VERSION(void) {
  Uart1_SendString("VERSION+");
  Uart1_SendString(FIRMWARE_VERSION);
  Uart1_SendString("+");
  Uart1_SendString(PROTOCOL_VERSION);
  Uart1_SendString("+");
  Uart1_SendString(STORAGE_FMT_VER);
  Uart1_SendString("\r\n");
}

/* ---- AUTH ---- */

void CMD_AUTH_CREATE(char *password) {
  cfg_t cfg;
  ConfigMgr_Load(&cfg);
  ConfigMgr_SetPassword(&cfg, password);
  cfg.flags |= (FLAG_PWD_AUTH | FLAG_INITIALIZED);
  ConfigMgr_Save(&cfg);
  s_authed = 1;
  s_auth_tick = SESSION_TIMEOUT_TICKS;
  Uart1_SendString("AUTH+0\r\n");
}

void CMD_AUTH_VERIFY(char *password) {
  cfg_t cfg;
  uint8_t r;
  ConfigMgr_Load(&cfg);
  r = CMD_PwdMatches(&cfg, password);
  if (r == 2) { Uart1_SendString("AUTH+2\r\n"); s_authed = 1; return; }
  if (r) {
    s_authed = 1;
    s_auth_tick = SESSION_TIMEOUT_TICKS;
    Uart1_SendString("AUTH+0\r\n");
  } else {
    s_authed = 0;
    Uart1_SendString("AUTH+1\r\n");
  }
}

void CMD_AUTH_ENABLE(void) {
  cfg_t cfg;
  ConfigMgr_Load(&cfg);
  cfg.flags |= FLAG_PWD_AUTH;
  ConfigMgr_Save(&cfg);
  Uart1_SendString("AUTH+0\r\n");
}

void CMD_AUTH_DISABLE(void) {
  cfg_t cfg;
  ConfigMgr_Load(&cfg);
  cfg.flags &= (uint8_t)~FLAG_PWD_AUTH;
  ConfigMgr_Save(&cfg);
  s_authed = 1;
  Uart1_SendString("AUTH+0\r\n");
}

void CMD_AUTH_VERIFYOUT(void) {
  s_authed = 0;
  s_auth_tick = 0;
  Uart1_SendString("AUTH+0\r\n");
}

void CMD_AUTH_CHANGE(char *old_pass, char *new_pass) {
  cfg_t cfg;
  ConfigMgr_Load(&cfg);
  /* 已设密码则必须校验旧密码；未设密码直接改 */
  if (CMD_PwdMatches(&cfg, old_pass) == 0) { Uart1_SendString("AUTH+1\r\n"); return; }
  ConfigMgr_SetPassword(&cfg, new_pass);
  cfg.flags |= FLAG_PWD_AUTH;
  ConfigMgr_Save(&cfg);
  Uart1_SendString("AUTH+0\r\n");
}

void CMD_AUTH_RESET(char *recovery_key) {
  if (CMD_Compare(recovery_key, "ARCHIVUM")) {
    cfg_t cfg;
    uint8_t i;
    ConfigMgr_Load(&cfg);
    cfg.flags &= (uint8_t)~FLAG_PWD_AUTH;
    for (i = 0; i < 16; i++) cfg.pwd_hash[i] = 0;
    ConfigMgr_Save(&cfg);
    Uart1_SendString("AUTH+0\r\n");
  } else {
    Uart1_SendString("AUTH+1\r\n");
  }
}

/* ---- READ ---- */

void CMD_READ(char *unit) {
  if (CMD_Compare(unit, "BLOCK")) CMD_READ_ALL_BLOCK();
  else CMD_Reply("ERR", ERR_PARAM);
}

void CMD_READ_ALL_BLOCK(void) {
  if (!CMD_Begin(0)) return;
  CMD_EmitAllBlocks();
}

void CMD_READ_BLOCK(char *block_id) {
  block_entry_t blk;
  uint16_t slot;
  char name[BLOCK_NAME_LEN + 1];
  uint16_t i, n = 0;
  if (!CMD_Begin(0)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  CMD_GetBlockName(&blk, name);
  Uart1_SendString("DATA+");
  Uart1_SendNumber(blk.block_id);
  Uart1_SendString(";");
  Uart1_SendString(name);
  Uart1_SendString("|");
  /* 空块不用扫索引表（理由同 CMD_EmitBlockEntry：128 项 × 14 次读 ≈ 1.8 秒） */
  if (blk.kv_count > 0) {
    for (i = 0; i < KVIDX_MAX; i++) {
      kv_entry_t e;
      uint16_t k;
      CMD_ReadKvEntry(i, &e);
      if (e.block_id != blk.block_id) continue;
      if (!(e.flags & KV_FLAG_VALID)) continue;
      if (n > 0) Uart1_SendString("|");
      for (k = 0; k < e.key_len; k++)
        Uart1_SendByte(EEPROM_ReadByte((uint16_t)(e.key_off + k)));
      n++;
    }
  }
  Uart1_SendString("\r\n");
}

void CMD_READ_BLOCK_NAME(char *block_name) {
  block_entry_t blk;
  uint16_t slot;
  char name[BLOCK_NAME_LEN + 1];
  if (!CMD_Begin(0)) return;
  slot = CMD_LoadBlockByName(block_name, &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  CMD_GetBlockName(&blk, name);
  Uart1_SendString("DATA+");
  Uart1_SendString(name);
  Uart1_SendString("?id=");
  Uart1_SendNumber(blk.block_id);
  Uart1_SendString("\r\n");
}

void CMD_READ_KEY(char *block_id, char *key) {
  block_entry_t blk;
  uint16_t slot, idx;
  kv_entry_t e;
  uint16_t i, val_len, key_len;
  if (!CMD_Begin(0)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  idx = CMD_FindKeyIdx(blk.block_id, key);
  if (idx == 0xFFFF) { CMD_Reply("ERR", ERR_KEY_NOT_FOUND); return; }
  CMD_ReadKvEntry(idx, &e);
  key_len = CMD_ReadKvRecordLens(e.data_addr, &val_len);
  if (key_len == 0xFFFF) { CMD_Reply("ERR", ERR_KEY_NOT_FOUND); return; }
  Uart1_SendString("DATA+");
  for (i = 0; i < val_len; i++)
    Uart1_SendByte(EEPROM_ReadByte((uint16_t)(e.data_addr + KV_OFF_KEY + key_len + i)));
  Uart1_SendString("\r\n");
}

/* ---- WRITE ---- */

void CMD_WRITE(char *block_id, char *key, char *key_value) {
  block_entry_t blk;
  uint16_t slot, idx;
  uint16_t val_len;
  if (!CMD_Begin(1)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  val_len = (uint16_t)strlen(key_value);
  idx = CMD_FindKeyIdx(blk.block_id, key);
  /* idx==0xFFFF 时 CMD_PutKeyValue 内部走新建路径 */
  if (CMD_PutKeyValue(&blk, slot, idx, key, (const uint8_t *)key_value, val_len) == ERR_OK)
    CMD_Reply("RESULT", ERR_OK);
}

void CMD_WRITE_RAW(char *block_id, char *key, char *hex) {
  uint8_t bin[64];
  uint8_t n;
  block_entry_t blk;
  uint16_t slot, idx;
  if (!CMD_Begin(1)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  n = CMD_HexToBytes(hex, bin, sizeof(bin));
  idx = CMD_FindKeyIdx(blk.block_id, key);
  if (CMD_PutKeyValue(&blk, slot, idx, key, bin, n) == ERR_OK)
    CMD_Reply("RESULT", ERR_OK);
}

/* ---- CREATE ---- */

void CMD_CREATE_BLOCK(char *block_name, char *block_size) {
  /* 协议里 <块大小|USIZE> 是必填项，但当前实现按统一容量处理（块目录里没有
   * "每块容量"字段），所以只校验 token 是否存在，不参与容量计算。
   * 注意：C51 对 "(void)block_size;" 会报 C275、完全不引用又会报 C280，
   * 因此这里用一个真实的判空来消掉两条告警。 */
  if (block_size == 0) { CMD_Reply("ERR", ERR_PARAM); return; }
  if (!CMD_Begin(1)) return;
  CMD_DoCreateBlock(block_name);
}

void CMD_CREATE_KEY(char *block_flag, char *block_identifier, char *key, char *value) {
  if (!CMD_Begin(1)) return;
  if (CMD_DoCreateKey(block_flag, block_identifier, key, value)) CMD_Reply("RESULT", ERR_OK);
}

/* ---- DELETE ---- */

void CMD_DELETE_BLOCK(char *block_id) {
  if (!CMD_Begin(1)) return;
  CMD_DoDeleteBlock(0, block_id, 1);
}

void CMD_DELETE_BLOCK_NAME(char *block_name) {
  if (!CMD_Begin(1)) return;
  CMD_DoDeleteBlock("0", block_name, 0);
}

void CMD_DELETE_KEY(char *block_flag, char *block_identifier, char *key) {
  block_entry_t blk;
  uint16_t slot, idx;
  if (!CMD_Begin(1)) return;
  slot = CMD_ResolveBlock(block_flag, block_identifier, &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  idx = CMD_FindKeyIdx(blk.block_id, key);
  if (idx == 0xFFFF) { CMD_Reply("ERR", ERR_KEY_NOT_FOUND); return; }
  CMD_FreeKvSlot(idx);
  if (blk.kv_count > 0) blk.kv_count--;
  CMD_WriteBlockSlot(slot, &blk);
  CMD_Reply("RESULT", ERR_OK);
}

/* ---- UPDATE ---- */

void CMD_UPDATE_BLOCK(char *block_id, char *new_name) {
  block_entry_t blk;
  uint16_t slot;
  if (!CMD_Begin(1)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  if (new_name && strlen(new_name) > 0) {
    CMD_SetBlockName(&blk, new_name);
    EEPROM_SetAddress(IC_0_24C64);
    CMD_WriteBlockSlot(slot, &blk);
  }
  CMD_Reply("RESULT", ERR_OK);
}

void CMD_UPDATE_KEY(char *block_id, char *key, char *key_value) {
  block_entry_t blk;
  uint16_t slot, idx;
  uint16_t val_len;
  if (!CMD_Begin(1)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  idx = CMD_FindKeyIdx(blk.block_id, key);
  if (idx == 0xFFFF) { CMD_Reply("ERR", ERR_KEY_NOT_FOUND); return; }
  val_len = (uint16_t)strlen(key_value);
  if (CMD_PutKeyValue(&blk, slot, idx, key, (const uint8_t *)key_value, val_len) != ERR_OK) {
    return;
  }
  CMD_Reply("RESULT", ERR_OK);
}

/* ---- GET ALL ---- */

void CMD_GET_ALL_BLOCK(void) {
  if (!CMD_Begin(0)) return;
  CMD_EmitAllBlocks();
}

void CMD_GET_ALL_KEY(char *block_id) {
  block_entry_t blk;
  uint16_t slot;
  char name[BLOCK_NAME_LEN + 1];
  if (!CMD_Begin(0)) return;
  slot = CMD_LoadBlockById(CMD_AtoU16(block_id), &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  CMD_GetBlockName(&blk, name);
  Uart1_SendString("DATA+[");
  Uart1_SendString(name);
  Uart1_SendString(";");
  Uart1_SendNumber(blk.block_id);
  Uart1_SendString("](");
  CMD_EmitBlockKv(blk.block_id);
  Uart1_SendString(")\r\n");
}

void CMD_GET_SIZE(void) {
  Uart1_SendString("DATA+");
  Uart1_SendNumber(DEV_EEPROM_SIZE);
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_TOTAL));
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_USED));
  Uart1_SendString("+");
  Uart1_SendNumber(CMD_ReadU16(CFG_ADDR_DATA_FREE));
  Uart1_SendString("\r\n");
}

/* ---- FORMAT / maintenance ---- */

void CMD_FORMAT_DEV(void) {
  if (!CMD_Begin(1)) return;
  StorageMgr_Format_BlockZone();
  StorageMgr_Format_EEPROMZone();
  CMD_Reply("RESULT", ERR_OK);
}

void CMD_FORMAT_BLOCK(char *block_flag, char *block_identifier) {
  block_entry_t blk;
  uint16_t slot;
  if (!CMD_Begin(1)) return;
  slot = CMD_ResolveBlock(block_flag, block_identifier, &blk);
  if (slot == 0xFFFF) { CMD_Reply("ERR", ERR_BLOCK_NOT_FOUND); return; }
  CMD_PurgeBlockKv(blk.block_id);
  EEPROM_SetAddress(IC_0_24C64);
  blk.kv_count = 0;
  CMD_WriteBlockSlot(slot, &blk);
  CMD_Reply("RESULT", ERR_OK);
}

/* ---- Main AT dispatcher ---- */

void CMD_Parser(char *cmd) {
  char *tokens[10];
  int tc = CMD_Split(cmd, '+', tokens, 10);
  int i;
  char *a2, *a3, *a4, *a5, *a6;

  /* ★★★ 每条命令都从第一片开始。
   * EEPROM_ADDR 是全局片选，底层很多函数中途会切到第二片且**不复位**：
   *   - CMD_ReadKvRecordLens() 读 value 前切 IC_1，提前 return 时也不恢复；
   *   - CMD_DeleteKvRecord()   最后一步停在 IC_1。
   * 如果不在入口复位，下一条命令就会从第二片读配置区字段，拿到全 0。
   * 实测症状：UPDATE 或 READ+KEY 之后紧跟 AT+GET+SIZE，会回
   *   DATA+8192+0+0+0（total/used/free 全 0），而同一时刻 AT+USAGE 又是对的
   *   ——因为 USAGE 恰好在上一条命令复位过片选的状态下执行。
   * 一行 SetAddress 把这类「跨命令串片」全部堵住。 */
  EEPROM_SetAddress(IC_0_24C64);

  if (tc < 2) return;                    /* 单字符/空行：静默忽略，别刷屏 */
  /* 注意：不匹配 AT 时以前是静默 return，调试时完全看不出「到底收没收到」。
   * 现在回一个 ERR+4，至少能看到「有一条不认识的指令进来了」。 */
  if (!CMD_Compare(tokens[0], "AT")) { CMD_Reply("ERR", ERR_PARAM); return; }

  for (i = 2; i < tc; i++) tokens[i] = CMD_StripQuote(tokens[i]);
  a2 = (tc >= 3) ? tokens[2] : 0;
  a3 = (tc >= 4) ? tokens[3] : 0;
  a4 = (tc >= 5) ? tokens[4] : 0;
  a5 = (tc >= 6) ? tokens[5] : 0;
  a6 = (tc >= 7) ? tokens[6] : 0;

  if (CMD_Compare(tokens[1], "INIT")) {
    if (tc >= 5)
      CMD_INIT(a2, a3, CMD_Atoi(a4), (tc >= 6) ? CMD_Atoi(a5) : DATA_SIZE_24C64);
    else
      CMD_Reply("ERR", ERR_PARAM);
    return;
  }
  if (CMD_Compare(tokens[1], "ECHO")) { CMD_ECHO(); return; }
  if (CMD_Compare(tokens[1], "INFO")) { CMD_INFO(); return; }
  if (CMD_Compare(tokens[1], "USAGE")) { CMD_USAGE(); return; }

  if (CMD_Compare(tokens[1], "VERSION")) { CMD_VERSION(); return; }

  if (CMD_Compare(tokens[1], "AUTH")) {
    if (a2 && a3 && CMD_Compare(a2, "PASSWORD")) {
      if (CMD_Compare(a3, "CREATE") && a4) { CMD_AUTH_CREATE(a4); return; }
      if (CMD_Compare(a3, "VERIFY") && a4) { CMD_AUTH_VERIFY(a4); return; }
      if (CMD_Compare(a3, "ENABLE")) { CMD_AUTH_ENABLE(); return; }
      if (CMD_Compare(a3, "DISABLE")) { CMD_AUTH_DISABLE(); return; }
      if (CMD_Compare(a3, "VERIFYOUT")) { CMD_AUTH_VERIFYOUT(); return; }
      if (CMD_Compare(a3, "CHANGE") && a4) { CMD_AUTH_CHANGE(a4, a5); return; }
      if (CMD_Compare(a3, "RESET") && a4) { CMD_AUTH_RESET(a4); return; }
    }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  if (CMD_Compare(tokens[1], "READ")) {
    if (a2 && CMD_Compare(a2, "BLOCK")) {
      if (a3 && CMD_Compare(a3, "NAME") && a4) { CMD_READ_BLOCK_NAME(a4); return; }
      if (a3) { CMD_READ_BLOCK(a3); return; }
      CMD_READ_ALL_BLOCK(); return;
    }
    if (a2 && CMD_Compare(a2, "KEY") && a3 && a4) { CMD_READ_KEY(a3, a4); return; }
    CMD_READ(a2);
    return;
  }

  if (CMD_Compare(tokens[1], "WRITE")) {
    if (a2 && CMD_Compare(a2, "RAW") && a3 && a4 && a5) { CMD_WRITE_RAW(a3, a4, a5); return; }
    if (a2 && a3 && a4) { CMD_WRITE(a2, a3, a4); return; }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  if (CMD_Compare(tokens[1], "CREATE")) {
    if (a2 && CMD_Compare(a2, "BLOCK") && a3 && a4) { CMD_CREATE_BLOCK(a3, a4); return; }
    if (a2 && CMD_Compare(a2, "KEY") && a3 && a4 && a5 && a6) { CMD_CREATE_KEY(a3, a4, a5, a6); return; }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  if (CMD_Compare(tokens[1], "DELETE")) {
    if (a2 && CMD_Compare(a2, "BLOCK")) {
      if (a3 && CMD_Compare(a3, "NAME") && a4) { CMD_DELETE_BLOCK_NAME(a4); return; }
      if (a3) { CMD_DELETE_BLOCK(a3); return; }
    }
    if (a2 && CMD_Compare(a2, "KEY") && a3 && a4 && a5) { CMD_DELETE_KEY(a3, a4, a5); return; }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  if (CMD_Compare(tokens[1], "UPDATE")) {
    if (a2 && CMD_Compare(a2, "BLOCK") && a3) { CMD_UPDATE_BLOCK(a3, a4); return; }
    if (a2 && CMD_Compare(a2, "KEY") && a3 && a4 && a5) { CMD_UPDATE_KEY(a3, a4, a5); return; }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  if (CMD_Compare(tokens[1], "GET")) {
    if (a2 && CMD_Compare(a2, "ALL") && a3) {
      if (CMD_Compare(a3, "BLOCK")) { CMD_GET_ALL_BLOCK(); return; }
      if (CMD_Compare(a3, "KEY") && a4) { CMD_GET_ALL_KEY(a4); return; }
    }
    if (a2 && CMD_Compare(a2, "SIZE")) { CMD_GET_SIZE(); return; }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  if (CMD_Compare(tokens[1], "FORMAT")) {
    if (a2 && CMD_Compare(a2, "DEV")) { CMD_FORMAT_DEV(); return; }
    if (a2 && CMD_Compare(a2, "BLOCK") && a3 && a4) { CMD_FORMAT_BLOCK(a3, a4); return; }
    CMD_Reply("ERR", ERR_PARAM);
    return;
  }

  CMD_Reply("ERR", ERR_PARAM);
}