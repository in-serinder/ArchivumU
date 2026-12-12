#include "st2.h"
#include "P2.h"
#include "EEPROM/HW_24c64.h"
#include "Security/FeatTag.h"

uint8_t xdata g_slot[SLOT_SIZE];
uint8_t xdata g_idx[IDX_SIZE];
uint8_t xdata g_rec[REC_HDR_ENC];
uint8_t xdata g_key[KLEN_MAX];

uint8_t  g_flags, g_enc, g_kdf, g_chip0, g_chip1, g_authed;
uint8_t  g_bmax, g_kmax, g_blob_len;
uint32_t g_total, g_used, g_free, g_hwm, g_next;   /* 可达 128KB */
uint8_t  g_usage;
uint16_t g_access;
uint16_t g_bt_off, g_ki_off, g_kp_off, g_bm_off;
uint16_t g_kp_len, g_bm_len, g_kp_next;
uint8_t  g_pwd[16];
uint8_t  g_salt[16];
uint8_t  xdata g_blob[44];
char     g_name[18];

static uint8_t xdata g_chk[32];

/* ------------------------------------------------------------ 基础读写 */
static uint8_t cfg_rd8(uint16_t off) {
  EEPROM_SetAddress(IC0);
  return EEPROM_ReadByte(off);
}

static void cfg_wr8(uint16_t off, uint8_t v) {
  EEPROM_SetAddress(IC0);
  EEPROM_WriteByte(off, v);
}

static uint16_t cfg_rd16(uint16_t off) {
  uint8_t t[2];
  EEPROM_SetAddress(IC0);
  if (!EEPROM_ReadBytes(off, t, 2)) return 0;
  return (uint16_t)t[0] | ((uint16_t)t[1] << 8);
}

static void cfg_wr16(uint16_t off, uint16_t v) {
  EEPROM_SetAddress(IC0);
  EEPROM_WriteByte(off, (uint8_t)(v & 0xFF));
  EEPROM_WriteByte((uint16_t)(off + 1), (uint8_t)(v >> 8));
}

/* 4 字节配置字段：容量/统计需要到 131072，2 字节装不下 */
static uint32_t cfg_rd32(uint16_t off) {
  uint8_t t[4];
  EEPROM_SetAddress(IC0);
  if (!EEPROM_ReadBytes(off, t, 4)) return 0;
  return (uint32_t)t[0] | ((uint32_t)t[1] << 8)
       | ((uint32_t)t[2] << 16) | ((uint32_t)t[3] << 24);
}

static void cfg_wr32(uint16_t off, uint32_t v) {
  EEPROM_SetAddress(IC0);
  EEPROM_WriteByte((uint32_t)off,       (uint8_t)(v & 0xFF));
  EEPROM_WriteByte((uint32_t)(off + 1), (uint8_t)((v >> 8) & 0xFF));
  EEPROM_WriteByte((uint32_t)(off + 2), (uint8_t)((v >> 16) & 0xFF));
  EEPROM_WriteByte((uint32_t)(off + 3), (uint8_t)((v >> 24) & 0xFF));
}


uint16_t St_BufGet16(uint8_t *b, uint8_t off) {
  return (uint16_t)b[off] | ((uint16_t)b[off + 1] << 8);
}

void St_BufPut16(uint8_t *b, uint8_t off, uint16_t v) {
  b[off] = (uint8_t)(v & 0xFF);
  b[off + 1] = (uint8_t)(v >> 8);
}

uint32_t St_BufGet32(uint8_t *b, uint8_t off) {
  return (uint32_t)b[off] | ((uint32_t)b[off + 1] << 8)
       | ((uint32_t)b[off + 2] << 16) | ((uint32_t)b[off + 3] << 24);
}

void St_BufPut32(uint8_t *b, uint8_t off, uint32_t v) {
  b[off]     = (uint8_t)(v & 0xFF);
  b[off + 1] = (uint8_t)((v >> 8) & 0xFF);
  b[off + 2] = (uint8_t)((v >> 16) & 0xFF);
  b[off + 3] = (uint8_t)((v >> 24) & 0xFF);
}

void St_CfgWrite8(uint16_t off, uint8_t v) {
  cfg_wr8(off, v);
}

void St_CfgWriteBytes(uint16_t off, const uint8_t *src, uint8_t n) {
  uint8_t i;
  EEPROM_SetAddress(IC0);
  for (i = 0; i < n; i++) EEPROM_WriteByte((uint16_t)(off + i), src[i]);
}

/* 百分比：先把 32 位右移 8 位降到 16 位再算，避免引入 32 位除法库
 * （total 最大 131072，右移 8 位后最大 512，100 分比的误差 < 1%）。 */
static uint8_t st_pct(uint32_t used, uint32_t total) {
  uint16_t u, t, unit, p;
  if (total == 0) return 0;
  u = (uint16_t)(used >> 8);
  t = (uint16_t)(total >> 8);
  if (t == 0) return (used > 0) ? 100 : 0;
  unit = (uint16_t)(t / 100 + 1);
  p = (uint16_t)(u / unit);
  return (p > 100) ? 100 : (uint8_t)p;
}

uint32_t St_ChipBytes(uint8_t sz) {
  switch (sz) {
    case 1: return 4096;      /* 24C32  */
    case 2: return 8192;      /* 24C64  */
    case 3: return 16384;     /* 24C128 */
    case 4: return 32768;     /* 24C256 */
    case 5: return 65536;     /* 24C512 */
    case 6: return 131072UL;  /* 24C1024 */
    default: return 0;
  }
}

/* ------------------------------------------------------------ 数据区分配
 * 数据区是一串**首尾相接**的记录：删除只把合法性位清掉，记录头（含长度）
 * 原样保留。于是"扫描一遍所有记录"就能同时知道哪些是活数据、哪些是死亡的
 * 空地——不需要位图、不需要空闲链表、也不需要任何额外的持久状态。
 *
 * 分配策略：从上次写入位置往后找第一段够长的死亡连续段；找不到再从底部扫一遍
 * （相当于把碎片从低地址开始填平），最后才在尾部追加。
 * 段尾剩下的零头用「填充记录」占住，保证下次扫描仍然能逐条对齐。 */

#define PAD_MIN   (REC_HDR_PLAIN + REC_TAIL)   /* 12B，小于它没法造填充记录 */
#define PAD_MAX   252                          /* 12 + vlen(<=240) */

/* 读 addr 处记录的长度；返回 0 = 这里没有可解析的记录头 */
static uint16_t rec_len_at(uint32_t a) {
  EEPROM_SetAddress(IC1);
  if (!EEPROM_ReadBytes(a, g_rec, REC_HDR_PLAIN)) return 0;
  if (g_rec[R_MAGIC] != 0xA5) return 0;
  return (uint16_t)((uint16_t)((g_rec[R_FLAGS] & RF_ENC) ? REC_HDR_ENC : REC_HDR_PLAIN)
                    + (uint16_t)g_rec[R_KLEN] + (uint16_t)g_rec[R_VLEN] + REC_TAIL);
}

static void rec_pad(uint32_t a, uint16_t sz) {
  uint8_t i;
  for (i = 0; i < REC_HDR_PLAIN; i++) g_rec[i] = 0;
  g_rec[R_MAGIC] = 0xA5;                /* 无 RF_VALID：永远算死亡段 */
  g_rec[R_VLEN]  = (uint8_t)(sz - PAD_MIN);
  EEPROM_SetAddress(IC1);
  for (i = 0; i < REC_HDR_PLAIN; i++) EEPROM_WriteByte((uint32_t)(a + i), g_rec[i]);
}

/* 把 [a, a+rest) 用填充记录铺满（每块 12~252B） */
static void rec_fill(uint32_t a, uint16_t rest) {
  uint16_t sz;

  while (rest >= PAD_MIN) {
    if (rest <= PAD_MAX) {
      rec_pad(a, rest);                /* 最后一块正好铺到段尾 */
      return;
    }
    sz = PAD_MAX;
    /* ★ 254 这种长度如果按 252 切，会剩 2 字节碎渣，下次扫描就断在这儿。
     *   一旦剩余不足 PAD_MIN，就把这一块劈成两半。 */
    if ((uint16_t)(rest - sz) < PAD_MIN) sz = (uint16_t)(rest >> 1);
    rec_pad(a, sz);
    a    = a + (uint32_t)sz;
    rest = (uint16_t)(rest - sz);
  }
}

static uint32_t alloc_scan(uint32_t lo, uint32_t hi, uint16_t len) {
  uint32_t p, start;
  uint16_t rl, run, rest;

  if (lo < DATA_HEAD_SIZE) lo = DATA_HEAD_SIZE;
  if (hi > g_hwm) hi = g_hwm;

  p = lo;
  run = 0;
  start = 0;
  while (p + (uint32_t)REC_HDR_PLAIN <= hi) {
    rl = rec_len_at(p);
    if (rl == 0) break;                 /* 头坏了/到边界，交给上层 */
    if (g_rec[R_FLAGS] & RF_VALID) {
      run = 0;
    } else {
      if (run == 0) start = p;
      run = (uint16_t)(run + rl);
      /* 零头 1~11 字节造不出填充记录，会让下次扫描对不齐 —— 宁可继续攒，
       * 攒到够长（或走到尾部由上层追加）再返回。 */
      if (run >= len) {
        rest = (uint16_t)(run - len);
        if ((rest == 0 || rest >= PAD_MIN)
            && ((start & 0xFFFFUL) + (uint32_t)run) <= 0x10000UL) {
          rec_fill((uint32_t)(start + (uint32_t)len), rest);
          return start;
        }
      }
    }
    p = p + (uint32_t)rl;
  }
  return 0;
}

uint32_t St_AllocRec(uint16_t len) {
  uint32_t a;

  if (len == 0) return 0xFFFFFFFFUL;

  a = alloc_scan(g_next, g_hwm, len);
  if (a == 0) a = alloc_scan(DATA_HEAD_SIZE, g_next, len);
  if (a != 0) return a;

  /* 尾部追加 */
  a = g_hwm;
  if (a < DATA_HEAD_SIZE) a = DATA_HEAD_SIZE;
  if ((a & 0xFFFFUL) + (uint32_t)len > 0x10000UL)
    a = (a & 0xFFFF0000UL) + 0x10000UL;
  if (a > g_total) return 0xFFFFFFFFUL;
  if ((uint32_t)len > (g_total - a)) return 0xFFFFFFFFUL;

  g_hwm  = a + (uint32_t)len;
  g_next = g_hwm;
  return a;
}

/* 0x52：回报可回收碎片（下次写入会自动填回），不做数据搬移 */
uint32_t St_Gc(void) {
  uint32_t dead = g_hwm - DATA_HEAD_SIZE;
  dead = (dead > g_used) ? (dead - g_used) : 0;
  return dead;
}


/* ------------------------------------------------------------ 配置校验 */
static uint8_t St_CalcChk(void) {
  uint16_t off;
  uint8_t i, sum = 0;
  uint8_t n;

  EEPROM_SetAddress(IC0);
  for (off = 1; off < CFG_SIZE; off = (uint16_t)(off + 32)) {
    n = (uint8_t)((CFG_SIZE - off) > 32 ? 32 : (CFG_SIZE - off));
    if (!EEPROM_ReadBytes(off, g_chk, n)) return 0;
    for (i = 0; i < n; i++) sum = (uint8_t)(sum + g_chk[i]);
  }
  return sum;
}

void St_TouchCfg(void) {
  cfg_wr8(C_CHK, St_CalcChk());
}

uint8_t St_Load(void) {
  uint8_t chk, i;
  uint16_t kp_end;

  g_authed = 0;
  g_flags = 0;

  chk = cfg_rd8(C_CHK);
  if (chk != St_CalcChk()) return 0;            /* 校验失败 = 未初始化 */

  g_flags = cfg_rd8(C_FLAGS);
  g_enc   = cfg_rd8(C_ENC);
  g_kdf   = cfg_rd8(C_KDF);
  g_chip0 = cfg_rd8(C_CHIP0);
  g_chip1 = cfg_rd8(C_CHIP1);
  EEPROM_Config(g_chip1);        /* 让后续对 0x51 的访问用正确的 A16/页大小 */
  g_bmax  = cfg_rd8(C_BMAX);
  g_kmax  = cfg_rd8(C_KMAX);
  g_usage = cfg_rd8(C_USAGE);
  g_blob_len = cfg_rd8(C_BLOB_LEN);
  g_access = cfg_rd16(C_ACCESS);

  g_bt_off = cfg_rd16(C_BT_OFF);
  g_ki_off = cfg_rd16(C_KI_OFF);
  g_kp_off = cfg_rd16(C_KP_OFF);
  g_kp_len = cfg_rd16(C_KP_LEN);
  g_bm_off = cfg_rd16(C_BM_OFF);
  g_bm_len = cfg_rd16(C_BM_LEN);

  g_total = cfg_rd32(C_TOTAL);
  g_used  = cfg_rd32(C_USED);
  g_free  = cfg_rd32(C_FREE);
  g_hwm   = cfg_rd32(C_HWM);
  g_next  = cfg_rd32(C_NEXT);

  kp_end = (uint16_t)(g_kp_off + g_kp_len);
  g_kp_next = cfg_rd16(C_EXT);
  if (g_kp_next < g_kp_off || g_kp_next > kp_end) g_kp_next = g_kp_off;


  if (cfg_rd8(C_SVER) != SVER_V2) { g_flags = 0; return 0; }
  if (g_bt_off < CFG_SIZE || g_bmax == 0 || g_kmax == 0) { g_flags = 0; return 0; }
  if (g_kp_len == 0 || g_total <= DATA_HEAD_SIZE) { g_flags = 0; return 0; }

  EEPROM_SetAddress(IC0);
  EEPROM_ReadBytes((uint16_t)(C_PWD), g_pwd, 16);
  EEPROM_ReadBytes((uint16_t)(C_SALT), g_salt, 16);
  for (i = 0; i < 18; i++) g_name[i] = 0;
  EEPROM_ReadBytes((uint16_t)(C_NAME), (uint8_t *)g_name, 18);

  if (g_blob_len > 44) g_blob_len = 0;
  if (g_blob_len > 0) {
    EEPROM_ReadBytes((uint16_t)(C_BLOB), g_blob, 44);
  }

  return (g_flags & F_INIT) ? 1 : 0;}

void St_Save(void) {
  uint8_t i;

  cfg_wr8(C_FLAGS, g_flags);
  cfg_wr8(C_ENC, g_enc);
  cfg_wr8(C_KDF, g_kdf);
  cfg_wr8(C_CHIP0, g_chip0);
  cfg_wr8(C_CHIP1, g_chip1);
  cfg_wr8(C_BMAX, g_bmax);
  cfg_wr8(C_KMAX, g_kmax);
  cfg_wr8(C_SVER, SVER_V2);
  cfg_wr8(C_USAGE, g_usage);
  cfg_wr8(C_BLOB_LEN, g_blob_len);

  cfg_wr16(C_ACCESS, g_access);
  cfg_wr16(C_BT_OFF, g_bt_off);
  cfg_wr16(C_KI_OFF, g_ki_off);
  cfg_wr16(C_KP_OFF, g_kp_off);
  cfg_wr16(C_KP_LEN, g_kp_len);
  cfg_wr16(C_BM_OFF, g_bm_off);
  cfg_wr16(C_BM_LEN, g_bm_len);
  cfg_wr32(C_TOTAL, g_total);
  cfg_wr32(C_USED, g_used);
  cfg_wr32(C_FREE, g_free);
  cfg_wr32(C_HWM, g_hwm);
  cfg_wr32(C_NEXT, g_next);
  cfg_wr16(C_EXT, g_kp_next);

  EEPROM_SetAddress(IC0);
  for (i = 0; i < 16; i++) EEPROM_WriteByte((uint16_t)(C_PWD + i), g_pwd[i]);
  for (i = 0; i < 16; i++) EEPROM_WriteByte((uint16_t)(C_SALT + i), g_salt[i]);
  for (i = 0; i < 18; i++) EEPROM_WriteByte((uint16_t)(C_NAME + i), (uint8_t)g_name[i]);
  if (g_blob_len > 0) {
    for (i = 0; i < 44; i++) EEPROM_WriteByte((uint16_t)(C_BLOB + i), g_blob[i]);
  }

  cfg_wr8(C_CHK, St_CalcChk());
}

void St_SaveStats(void) {
  cfg_wr32(C_USED, g_used);
  cfg_wr32(C_FREE, g_free);
  cfg_wr32(C_HWM, g_hwm);
  cfg_wr32(C_NEXT, g_next);
  cfg_wr8(C_USAGE, g_usage);
  cfg_wr16(C_EXT, g_kp_next);
  cfg_wr8(C_CHK, St_CalcChk());
}

/* ------------------------------------------------------------ 块目录 */
uint8_t St_ReadSlot(uint8_t idx) {
  uint16_t off = (uint16_t)(g_bt_off + (uint16_t)idx * SLOT_SIZE);
  if (idx >= g_bmax) return 0;
  EEPROM_SetAddress(IC0);
  if (!EEPROM_ReadBytes(off, g_slot, SLOT_SIZE)) return 0;
  if (g_slot[S_ID] == 0xFF && g_slot[S_ID + 1] == 0xFF) return 0;
  if (g_slot[S_ID] == 0x00 && g_slot[S_ID + 1] == 0x00) return 0;
  return 1;
}

void St_WriteSlot(uint8_t idx) {
  uint16_t off = (uint16_t)(g_bt_off + (uint16_t)idx * SLOT_SIZE);
  uint8_t i;
  EEPROM_SetAddress(IC0);
  for (i = 0; i < SLOT_SIZE; i++) EEPROM_WriteByte((uint16_t)(off + i), g_slot[i]);
}

uint8_t St_FindSlotById(uint16_t id) {
  uint8_t i;
  for (i = 0; i < g_bmax; i++) {
    if (St_ReadSlot(i) && St_BufGet16(g_slot, S_ID) == id) return i;
  }
  return 0xFF;
}

uint8_t St_FindSlotByName(const uint8_t *name, uint8_t nlen) {
  uint8_t i, j, ok;
  for (i = 0; i < g_bmax; i++) {
    if (!St_ReadSlot(i)) continue;
    ok = 1;
    for (j = 0; j < 20; j++) {
      uint8_t a = g_slot[S_NAME + j];
      uint8_t b = (j < nlen) ? name[j] : 0;
      if (a != b) { ok = 0; break; }
    }
    if (ok) return i;
  }
  return 0xFF;
}

uint16_t St_NextBlockId(void) {
  uint8_t i;
  uint16_t id, max = 0;
  for (i = 0; i < g_bmax; i++) {
    if (!St_ReadSlot(i)) continue;
    id = St_BufGet16(g_slot, S_ID);
    if (id > max) max = id;
  }
  return (uint16_t)(max + 1);
}

uint8_t St_CountBlocks(void) {
  uint8_t i, n = 0;
  for (i = 0; i < g_bmax; i++) if (St_ReadSlot(i)) n++;
  return n;
}

uint16_t St_CountKeys(void) {
  uint8_t i;
  uint16_t n = 0;
  for (i = 0; i < g_bmax; i++) {
    if (!St_ReadSlot(i)) continue;
    n = (uint16_t)(n + St_BufGet16(g_slot, S_KV));
  }
  return n;
}

/* ------------------------------------------------------------ 键索引 */
void St_ReadIdx(uint16_t i) {
  EEPROM_SetAddress(IC0);
  EEPROM_ReadBytes((uint16_t)(g_ki_off + i * IDX_SIZE), g_idx, IDX_SIZE);
}

void St_WriteIdx(uint16_t i) {
  uint8_t k;
  EEPROM_SetAddress(IC0);
  for (k = 0; k < IDX_SIZE; k++) {
    EEPROM_WriteByte((uint16_t)(g_ki_off + i * IDX_SIZE + k), g_idx[k]);
  }
}

uint16_t St_AllocIdx(void) {
  uint16_t i;
  for (i = 0; i < g_kmax; i++) {
    uint16_t bid;
    St_ReadIdx(i);
    bid = St_BufGet16(g_idx, I_BLOCK);
    if (bid == 0xFFFF || bid == 0x0000) return i;
  }
  return 0xFFFF;
}

uint16_t St_KeyPoolAlloc(uint8_t klen) {
  uint16_t off = g_kp_next;
  if ((uint16_t)(klen) > (uint16_t)(g_kp_off + g_kp_len - off)) return 0xFFFF;
  g_kp_next = (uint16_t)(off + klen);
  return off;
}

uint16_t St_FindKey(uint16_t block, const uint8_t *key, uint8_t klen) {
  uint16_t i;
  uint16_t koff;
  uint8_t k;

  for (i = 0; i < g_kmax; i++) {
    St_ReadIdx(i);
    if (St_BufGet16(g_idx, I_BLOCK) != block) continue;
    if (!(g_idx[I_FLAGS] & RF_VALID)) continue;
    if (g_idx[I_KLEN] != klen) continue;

    koff = St_BufGet16(g_idx, I_KOFF);
    EEPROM_SetAddress(IC0);
    if (!EEPROM_ReadBytes(koff, g_key, klen)) continue;
    for (k = 0; k < klen; k++) {
      if (g_key[k] != key[k]) break;
    }
    if (k == klen) return i;
  }
  return 0xFFFF;
}

/* ------------------------------------------------------------ 记录 */

uint8_t St_ReadRec(uint32_t addr) {
  EEPROM_SetAddress(IC1);
  if (!EEPROM_ReadBytes(addr, g_rec, REC_HDR_PLAIN)) return 0xFF;
  if (g_rec[R_MAGIC] != 0xA5) return 0xFF;
  if (g_rec[R_FLAGS] & RF_ENC) {
    if (!EEPROM_ReadBytes((uint32_t)(addr + REC_HDR_PLAIN), g_rec + REC_HDR_PLAIN,
                          (uint8_t)(REC_HDR_ENC - REC_HDR_PLAIN))) return 0xFF;
  }
  return g_rec[R_KLEN];
}

static uint16_t st_crc_step(uint16_t crc, uint8_t b) {
  uint8_t i;
  crc ^= b;
  for (i = 0; i < 8; i++) {
    if (crc & 1) crc = (uint16_t)((crc >> 1) ^ 0xA001);
    else         crc = (uint16_t)(crc >> 1);
  }
  return crc;
}

uint32_t St_AppendRec(uint16_t block, const uint8_t *key, uint8_t klen,
                      const uint8_t *val, uint16_t vlen, const uint8_t *ts4,
                      uint8_t enc, const uint8_t *nonce, const uint8_t *tag) {
  uint32_t addr;
  uint16_t len;
  uint8_t hdr, crc_lo, j;
  uint16_t crc;

  hdr = enc ? REC_HDR_ENC : REC_HDR_PLAIN;
  len = (uint16_t)(hdr + klen + vlen + REC_TAIL);

  addr = St_AllocRec(len);
  if (addr == 0xFFFFFFFFUL) return 0xFFFFFFFFUL;

  /* 组装头到 g_rec */
  g_rec[R_MAGIC] = 0xA5;
  g_rec[R_FLAGS] = (uint8_t)(RF_VALID | (enc ? RF_ENC : 0));
  g_rec[R_KLEN]  = klen;
  g_rec[R_VLEN]  = (uint8_t)vlen;
  St_BufPut16(g_rec, R_BLOCK, block);
  for (j = 0; j < 4; j++) g_rec[R_MTIME + j] = ts4[j];
  if (enc) {
    for (j = 0; j < 12; j++) g_rec[R_NONCE + j] = nonce[j];
    for (j = 0; j < 16; j++) g_rec[R_TAG + j] = tag[j];
  }

  crc = 0xFFFF;
  EEPROM_SetAddress(IC1);
  for (j = 0; j < hdr; j++) {
    EEPROM_WriteByte((uint32_t)(addr + j), g_rec[j]);
    crc = st_crc_step(crc, g_rec[j]);
  }
  for (j = 0; j < klen; j++) {
    EEPROM_WriteByte((uint32_t)(addr + hdr + j), key[j]);
    crc = st_crc_step(crc, key[j]);
  }
  for (j = 0; j < vlen; j++) {
    EEPROM_WriteByte((uint32_t)(addr + hdr + klen + j), val[j]);
    crc = st_crc_step(crc, val[j]);
  }
  crc_lo = (uint8_t)(crc & 0xFF);
  EEPROM_WriteByte((uint32_t)(addr + hdr + klen + vlen), crc_lo);
  EEPROM_WriteByte((uint32_t)(addr + hdr + klen + vlen + 1), (uint8_t)(crc >> 8));

  g_next = addr + len;
  g_used = g_used + len;
  if (g_next > g_hwm) g_hwm = g_next;
  g_free = g_total - g_used;
  g_usage = st_pct(g_used, g_total);
  St_SaveStats();

  return addr;
}

void St_DelRec(uint32_t addr) {
  uint8_t f;
  uint16_t len;

  EEPROM_SetAddress(IC1);
  if (!EEPROM_ReadBytes(addr, g_rec, REC_HDR_PLAIN)) return;
  if (g_rec[R_MAGIC] != 0xA5) return;

  len = (uint16_t)((uint16_t)((g_rec[R_FLAGS] & RF_ENC) ? REC_HDR_ENC : REC_HDR_PLAIN)
                   + (uint16_t)g_rec[R_KLEN] + (uint16_t)g_rec[R_VLEN] + REC_TAIL);

  f = (uint8_t)(g_rec[R_FLAGS] & (uint8_t)~RF_VALID);
  EEPROM_WriteByte((uint32_t)(addr + R_FLAGS), f);

  /* 关键：删掉就把占用的单元还回去，否则数据区只增不减、越用越满。
   * used 同步减少，界面上的占用率才会跟着降。 */
  if (g_used >= (uint32_t)len) g_used = g_used - (uint32_t)len;
  else g_used = 0;
  g_free = (g_total > g_used) ? (g_total - g_used) : 0;
  g_usage = st_pct(g_used, g_total);
}

/* ------------------------------------------------------------ 初始化 / 格式化 */
static void st_make_layout(uint8_t c0, uint8_t c1) {
  uint32_t bytes0 = St_ChipBytes(c0);
  uint32_t bytes1 = St_ChipBytes(c1);
  uint16_t bm_len;

  if (bytes0 <= 4096)      { g_bmax = 32;  g_kmax = 64;  }
  else if (bytes0 <= 8192) { g_bmax = 64;  g_kmax = 128; }
  else                     { g_bmax = 128; g_kmax = 255; }

  g_bt_off = CFG_SIZE;
  g_ki_off = (uint16_t)(g_bt_off + (uint16_t)g_bmax * SLOT_SIZE);
  g_kp_off = (uint16_t)(g_ki_off + (uint16_t)g_kmax * IDX_SIZE);

  /* 位图 1 bit / 16B 分配单位 → bytes1/128；用移位，避免 32 位除法库 */
  bm_len = (uint16_t)(bytes1 >> 7);
  g_bm_len = bm_len;
  g_bm_off = (uint16_t)(bytes0 - bm_len);
  if (g_bm_off < g_kp_off) { g_bm_len = 0; g_bm_off = (uint16_t)bytes0; }
  g_kp_len = (uint16_t)(g_bm_off - g_kp_off);

  g_total = bytes1;
  g_used  = 0;
  g_hwm   = DATA_HEAD_SIZE;
  g_next  = DATA_HEAD_SIZE;
  g_free  = g_total - DATA_HEAD_SIZE;
  g_usage = 0;
  g_kp_next = g_kp_off;
}

uint8_t St_InitDevice(const uint8_t *name, uint8_t nlen, const uint8_t *pwd, uint8_t plen,
                      uint8_t enc, uint8_t kdf, const uint8_t *salt,
                      uint8_t chip0, uint8_t chip1) {
  uint32_t bytes0 = St_ChipBytes(chip0);
  uint32_t bytes1 = St_ChipBytes(chip1);
  uint8_t i;
  uint8_t hash[16];

  if (bytes0 == 0 || bytes1 == 0) return ST_SIZE_INVALID;
  if (chip1 == 6 && chip0 == 6) return ST_SIZE_INVALID;   /* 两片不能都是 24C1024（A0/A1 被 P0 占用） */

  /* 先按 0x51 的型号配置驱动（A16 / 页大小），再做任何 EEPROM 访问 */
  EEPROM_Config(chip1);

  g_chip0 = chip0;
  g_chip1 = chip1;
  g_enc = enc;
  g_kdf = kdf;
  g_blob_len = 0;
  for (i = 0; i < 16; i++) g_salt[i] = salt[i];
  for (i = 0; i < 44; i++) g_blob[i] = 0;

  st_make_layout(chip0, chip1);
  if (g_kp_len < 128) return ST_SIZE_INVALID;

  /* 清两片 */
  EEPROM_SetAddress(IC0);
  EEPROM_Fill(0, bytes0, 0x00);
  EEPROM_SetAddress(IC1);
  EEPROM_Fill(0, bytes1, 0x00);

  /* 名称 */
  for (i = 0; i < 18; i++) g_name[i] = 0;
  for (i = 0; i < nlen && i < 17; i++) g_name[i] = (char)name[i];

  /* 密码摘要 */
  for (i = 0; i < 16; i++) g_pwd[i] = 0;
  if (plen > 0) {
    FeatTag_Checksum((const char *)pwd, plen, hash);
    for (i = 0; i < 16; i++) g_pwd[i] = hash[i];
  }

  g_flags = F_INIT;
  if (plen > 0) g_flags |= F_PWD_AUTH;
  if (enc != 0) g_flags |= F_ENC;
  g_access = 0;

  /* 数据片头 */
  EEPROM_SetAddress(IC1);
  EEPROM_WriteByte(0, DH_MAGIC);
  EEPROM_WriteByte(1, DH_VER);
  EEPROM_WriteByte(2, chip1);
  EEPROM_WriteByte(3, (uint8_t)(g_total & 0xFF));
  EEPROM_WriteByte(4, (uint8_t)((g_total >> 8) & 0xFF));
  EEPROM_WriteByte(5, (uint8_t)((g_total >> 16) & 0xFF));
  EEPROM_WriteByte(6, (uint8_t)((g_total >> 24) & 0xFF));

  St_Save();
  g_authed = 1;
  return ST_OK;
}

uint8_t St_Format(void) {
  EEPROM_SetAddress(IC0);
  EEPROM_Fill(g_bt_off, (uint16_t)((uint16_t)g_bmax * SLOT_SIZE), 0x00);
  EEPROM_Fill(g_ki_off, (uint16_t)((uint16_t)g_kmax * IDX_SIZE), 0x00);
  g_kp_next = g_kp_off;

  EEPROM_SetAddress(IC1);
  EEPROM_Fill(DATA_HEAD_SIZE, g_total - DATA_HEAD_SIZE, 0x00);
  EEPROM_WriteByte(0, DH_MAGIC);
  EEPROM_WriteByte(1, DH_VER);

  g_used  = 0;
  g_next  = DATA_HEAD_SIZE;
  g_hwm   = DATA_HEAD_SIZE;
  g_free  = g_total - DATA_HEAD_SIZE;
  g_usage = 0;
  St_SaveStats();
  return ST_OK;
}
