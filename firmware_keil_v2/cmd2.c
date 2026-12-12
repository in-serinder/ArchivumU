#include "P2.h"
#include "st2.h"
#include "Serial/Serial.h"
#include "Security/FeatTag.h"
#include "EEPROM/HW_24c64.h"

#define FW_MAJ      2
#define FW_MIN      2
#define FW_PATCH    0
#define PROTO_VER   2      /* 仍是 P2 帧格式，上位机按 P2 判定 */
#define PROTO_MIN   2      /* P2.2：META 追加 nonce/tag、0x52 空间整理 */
#define STORAGE_VER 3      /* S3.0：4 字节容量/地址、15B 索引项、新配置区 */

/* 文本版本串必须由宏拼出。上一版手写死 "V2.0.0+P2.0"，
 * 结果固件已经是 2.1/P2.1 却对外自称 P2.0，上位机按旧字段宽度解析直接错位。 */
#define _STR(x)     #x
#define STR(x)      _STR(x)
#define VER_TEXT    "VERSION+V" STR(FW_MAJ) "." STR(FW_MIN) "." STR(FW_PATCH) \
                    "+P" STR(PROTO_VER) "." STR(PROTO_MIN) \
                    "+S" STR(STORAGE_VER) ".0\r\n"
#define INFO_TEXT   "INFO+V" STR(FW_MAJ) "." STR(FW_MIN) "." STR(FW_PATCH) \
                    "+P" STR(PROTO_VER) "." STR(PROTO_MIN) "\r\n"

/* ------------------------------------------------------------ 小工具 */
static uint8_t pb8(uint8_t off) { return p2_buf[off]; }

static uint16_t pb16(uint8_t off) {
  return (uint16_t)p2_buf[off] | ((uint16_t)p2_buf[off + 1] << 8);
}

static uint8_t allow_auth(void) {
  if (!(g_flags & F_INIT)) { P2_SendStatus(ST_DATA_NOT_INIT); return 0; }
  if ((g_flags & F_PWD_AUTH) && !g_authed) { P2_SendStatus(ST_NOT_AUTH); return 0; }
  return 1;
}

static uint8_t name_len_of(const char *s) {
  uint8_t n = 0;
  while (n < 18 && s[n] != 0) n++;
  return n;
}

static uint8_t pwd_is_set(void) {
  uint8_t i;
  for (i = 0; i < 16; i++) if (g_pwd[i] != 0) return 1;
  return 0;
}

static uint8_t pwd_matches(const uint8_t *pwd, uint8_t plen) {
  uint8_t hash[16];
  uint8_t i, allzero = 1;

  for (i = 0; i < 16; i++) if (g_pwd[i] != 0) { allzero = 0; break; }
  if (allzero) return 2;

  FeatTag_Checksum((const char *)pwd, plen, hash);
  for (i = 0; i < 16; i++) if (hash[i] != g_pwd[i]) return 0;
  return 1;
}

/* ------------------------------------------------------------ 系统类 */
static void cmd_ping(void) { P2_SendStatus(ST_OK); }

static void cmd_version(void) {
  p2_buf[0] = FW_MAJ;
  p2_buf[1] = FW_MIN;
  p2_buf[2] = FW_PATCH;
  p2_buf[3] = PROTO_VER;
  p2_buf[4] = STORAGE_VER;
  p2_buf[5] = PROTO_MIN;      /* 次版本号：上位机按它判字段宽度（P2.0 与 P2.2 不同） */
  p2_buf[6] = 0;
  P2_Send(ST_OK, 7);
}

static void cmd_info(void) {
  uint8_t n = 0, nl, i;

  if (!(g_flags & F_INIT)) {
    /* 未初始化：只回版本，供上位机识别 */
    p2_buf[0] = 0;
    p2_buf[1] = 0;
    p2_buf[2] = 0;
    p2_buf[3] = 0;
    p2_buf[4] = FW_MAJ; p2_buf[5] = FW_MIN; p2_buf[6] = FW_PATCH;
    P2_Send(ST_DATA_NOT_INIT, 7);
    return;
  }

  nl = name_len_of(g_name);
  p2_buf[n++] = g_flags;
  p2_buf[n++] = g_enc;
  p2_buf[n++] = (uint8_t)((g_flags & F_PWD_AUTH) ? 1 : 0);
  p2_buf[n++] = nl;
  for (i = 0; i < nl; i++) p2_buf[n++] = (uint8_t)g_name[i];

  p2_buf[n++] = FW_MAJ;
  p2_buf[n++] = FW_MIN;
  p2_buf[n++] = FW_PATCH;

  St_BufPut16(p2_buf, n, g_access); n = (uint8_t)(n + 2);
  p2_buf[n++] = g_chip0;
  p2_buf[n++] = g_chip1;
  St_BufPut32(p2_buf, n, g_total); n = (uint8_t)(n + 4);
  p2_buf[n++] = St_CountBlocks();
  St_BufPut16(p2_buf, n, St_CountKeys()); n = (uint8_t)(n + 2);

  P2_Send(ST_OK, n);
}

/* 容量应答（P2.1 / S3.0 起 4 字节容量，支持 128KB 片）：
 *   [0] chip0 code  [1] chip1 code
 *   [2..5] total    [6..9] used   [10..13] free
 *   [14] usage      [15..18] hwm  [19..22] next        共 23B */
static void cmd_capacity(void) {
  p2_buf[0] = g_chip0;
  p2_buf[1] = g_chip1;
  St_BufPut32(p2_buf, 2, g_total);
  St_BufPut32(p2_buf, 6, g_used);
  St_BufPut32(p2_buf, 10, g_free);
  p2_buf[14] = g_usage;
  St_BufPut32(p2_buf, 15, g_hwm);
  St_BufPut32(p2_buf, 19, g_next);
  P2_Send(ST_OK, 23);
}

static void cmd_config_get(void) {
  uint8_t n = 0, i;
  p2_buf[n++] = g_enc;
  p2_buf[n++] = g_kdf;
  for (i = 0; i < 16; i++) p2_buf[n++] = g_salt[i];
  p2_buf[n++] = g_blob_len;
  for (i = 0; i < g_blob_len; i++) p2_buf[n++] = g_blob[i];
  P2_Send(ST_OK, n);
}

/* ------------------------------------------------------------ 鉴权 */
static void cmd_auth_verify(void) {
  uint8_t plen, r;
  if (p2_len < 1) { P2_SendStatus(ST_PARAM); return; }
  plen = pb8(0);
  if ((uint8_t)(plen + 1) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  r = pwd_matches(p2_buf + 1, plen);
  if (r == 2) { g_authed = 1; P2_SendStatus(ST_NO_PASS); return; }
  if (r) { g_authed = 1; P2_SendStatus(ST_OK); return; }
  g_authed = 0;
  P2_SendStatus(ST_FAIL);
}

static void cmd_auth_set(void) {
  uint8_t olen, nlen, i, hash[16];
  uint16_t p;

  if (p2_len < 2) { P2_SendStatus(ST_PARAM); return; }
  olen = pb8(0);
  if ((uint16_t)(1 + olen + 1) > p2_len) { P2_SendStatus(ST_PARAM); return; }
  nlen = pb8((uint8_t)(1 + olen));
  if ((uint16_t)(1 + olen + 1 + nlen) > p2_len) { P2_SendStatus(ST_PARAM); return; }
  if (nlen > 32) { P2_SendStatus(ST_PARAM); return; }

  /* 未设置密码时允许直接创建 */
  if (!pwd_is_set()) {
    if (olen != 0) { P2_SendStatus(ST_FAIL); return; }
  } else {
    if (pwd_matches(p2_buf + 1, olen) != 1) { P2_SendStatus(ST_FAIL); return; }
  }

  p = (uint16_t)(1 + olen + 1);
  for (i = 0; i < 16; i++) g_pwd[i] = 0;
  if (nlen > 0) {
    FeatTag_Checksum((const char *)(p2_buf + p), nlen, hash);
    for (i = 0; i < 16; i++) g_pwd[i] = hash[i];
    g_flags |= F_PWD_AUTH;
  } else {
    g_flags &= (uint8_t)~F_PWD_AUTH;
  }

  St_CfgWriteBytes(C_PWD, g_pwd, 16);
  St_CfgWrite8(C_FLAGS, g_flags);
  St_TouchCfg();
  g_authed = 1;
  P2_SendStatus(ST_OK);
}

static void cmd_auth_enable(void) {
  if (!pwd_is_set()) {
    P2_SendStatus(ST_NO_PASS);
    return;
  }
  g_flags |= F_PWD_AUTH;
  St_CfgWrite8(C_FLAGS, g_flags);
  St_TouchCfg();
  P2_SendStatus(ST_OK);
}

static void cmd_auth_disable(void) {
  g_flags &= (uint8_t)~F_PWD_AUTH;
  g_authed = 1;
  St_CfgWrite8(C_FLAGS, g_flags);
  St_TouchCfg();
  P2_SendStatus(ST_OK);
}

static void cmd_auth_logout(void) {
  g_authed = 0;
  P2_SendStatus(ST_OK);
}

/* ------------------------------------------------------------ 块 */
static void cmd_block_create(void) {
  uint8_t nlen, i, slot;
  uint16_t id;

  if (!allow_auth()) return;
  if (p2_len < 6) { P2_SendStatus(ST_PARAM); return; }
  nlen = pb8(0);
  if (nlen == 0 || nlen > 20 || (uint8_t)(1 + nlen + 4) > p2_len) {
    P2_SendStatus(ST_PARAM);
    return;
  }

  if (St_FindSlotByName(p2_buf + 1, nlen) != 0xFF) { P2_SendStatus(ST_BLOCK_EXIST); return; }

  slot = 0xFF;
  for (i = 0; i < g_bmax; i++) {
    if (!St_ReadSlot(i)) { slot = i; break; }
  }
  if (slot == 0xFF) { P2_SendStatus(ST_BITMAP_FULL); return; }

  id = St_NextBlockId();
  for (i = 0; i < SLOT_SIZE; i++) g_slot[i] = 0;
  St_BufPut16(g_slot, S_ID, id);
  for (i = 0; i < 20; i++) g_slot[S_NAME + i] = (i < nlen) ? p2_buf[1 + i] : 0;
  g_slot[S_FLAGS] = 0;
  St_BufPut16(g_slot, S_KV, 0);
  St_BufPut16(g_slot, S_IDXOFF, g_ki_off);
  St_BufPut16(g_slot, S_IDXLEN, 0);
  for (i = 0; i < 4; i++) g_slot[S_CTIME + i] = p2_buf[1 + nlen + i];
  for (i = 0; i < 4; i++) g_slot[S_MTIME + i] = p2_buf[1 + nlen + i];
  St_WriteSlot(slot);

  St_BufPut16(p2_buf, 0, id);
  P2_Send(ST_OK, 2);
}

static void cmd_block_rename(void) {
  uint8_t slot, nlen, i;

  if (!allow_auth()) return;
  if (p2_len < 4) { P2_SendStatus(ST_PARAM); return; }
  nlen = pb8(2);
  if (nlen == 0 || nlen > 20 || (uint8_t)(3 + nlen) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  slot = St_FindSlotById(pb16(0));
  if (slot == 0xFF) { P2_SendStatus(ST_BLOCK_NOT_FOUND); return; }
  St_ReadSlot(slot);

  for (i = 0; i < 20; i++) g_slot[S_NAME + i] = (i < nlen) ? p2_buf[3 + i] : 0;
  St_WriteSlot(slot);
  P2_SendStatus(ST_OK);
}

static void cmd_block_delete(void) {
  uint8_t slot;
  uint16_t id, i;

  if (!allow_auth()) return;
  if (p2_len < 2) { P2_SendStatus(ST_PARAM); return; }
  id = pb16(0);

  slot = St_FindSlotById(id);
  if (slot == 0xFF) { P2_SendStatus(ST_BLOCK_NOT_FOUND); return; }

  /* 删除该块的所有键 */
  for (i = 0; i < g_kmax; i++) {
    St_ReadIdx(i);
    if (St_BufGet16(g_idx, I_BLOCK) != id) continue;
    if (!(g_idx[I_FLAGS] & RF_VALID)) continue;
    St_DelRec(St_BufGet32(g_idx, I_ADDR));
    g_idx[I_BLOCK] = 0xFF;
    g_idx[I_BLOCK + 1] = 0xFF;
    g_idx[I_FLAGS] = 0;
    St_WriteIdx(i);
  }

  St_ReadSlot(slot);
  g_slot[S_ID] = 0xFF;
  g_slot[S_ID + 1] = 0xFF;
  g_slot[S_FLAGS] = 0;
  St_BufPut16(g_slot, S_KV, 0);
  St_WriteSlot(slot);

  P2_SendStatus(ST_OK);
}

static void cmd_block_list(void) {
  uint8_t start, max, n = 0, count = 0, seen = 0, i, nl, same;

  if (!allow_auth()) return;
  if (p2_len < 2) { P2_SendStatus(ST_PARAM); return; }
  start = pb8(0);
  max = pb8(1);

  for (i = 0; i < g_bmax; i++) {
    if (!St_ReadSlot(i)) continue;
    if (seen++ < start) continue;
    if (count >= max) break;

    nl = 0;
    while (nl < 20 && g_slot[S_NAME + nl] != 0) nl++;

    if ((uint16_t)n + 13 + nl > 250) break;

    St_BufPut16(p2_buf, n, St_BufGet16(g_slot, S_ID)); n = (uint8_t)(n + 2);
    St_BufPut16(p2_buf, n, St_BufGet16(g_slot, S_KV)); n = (uint8_t)(n + 2);
    for (same = 0; same < 4; same++) p2_buf[n++] = g_slot[S_MTIME + same];
    for (same = 0; same < 4; same++) p2_buf[n++] = g_slot[S_ATIME + same];
    p2_buf[n++] = nl;
    for (same = 0; same < nl; same++) p2_buf[n++] = g_slot[S_NAME + same];
    count++;
  }

  /* 把 count 放在开头：先挪一位 */
  for (i = n; i > 0; i--) p2_buf[i] = p2_buf[i - 1];
  p2_buf[0] = count;
  n = (uint8_t)(n + 1);

  P2_Send(ST_OK, n);
}

static void cmd_block_open(void) {
  uint8_t slot, i, prev[4];

  if (!allow_auth()) return;
  if (p2_len < 6) { P2_SendStatus(ST_PARAM); return; }

  slot = St_FindSlotById(pb16(0));
  if (slot == 0xFF) { P2_SendStatus(ST_BLOCK_NOT_FOUND); return; }
  St_ReadSlot(slot);

  for (i = 0; i < 4; i++) prev[i] = g_slot[S_ATIME + i];
  for (i = 0; i < 4; i++) g_slot[S_ATIME + i] = p2_buf[2 + i];
  St_WriteSlot(slot);

  for (i = 0; i < 4; i++) p2_buf[i] = prev[i];
  P2_Send(ST_OK, 4);
}


/* ------------------------------------------------------------ 键值 */
static uint8_t kv_store(uint16_t block, const uint8_t *key, uint8_t klen,
                        const uint8_t *val, uint16_t vlen, const uint8_t *ts4,
                        uint8_t enc, const uint8_t *nonce, const uint8_t *tag) {
  uint8_t slot, i, is_new = 0;
  uint16_t idx, koff, kv;
  uint32_t addr;

  slot = St_FindSlotById(block);
  if (slot == 0xFF) return ST_BLOCK_NOT_FOUND;

  idx = St_FindKey(block, key, klen);
  if (idx != 0xFFFF) {
    St_DelRec(St_BufGet32(g_idx, I_ADDR));
    koff = St_BufGet16(g_idx, I_KOFF);
  } else {
    is_new = 1;
    idx = St_AllocIdx();
    if (idx == 0xFFFF) return ST_BITMAP_FULL;
    koff = St_KeyPoolAlloc(klen);
    if (koff == 0xFFFF) return ST_DATA_FULL;
    EEPROM_SetAddress(IC0);
    for (i = 0; i < klen; i++) EEPROM_WriteByte((uint16_t)(koff + i), key[i]);
  }

  addr = St_AppendRec(block, key, klen, val, vlen, ts4, enc, nonce, tag);
  if (addr == 0xFFFFFFFFUL) return ST_DATA_FULL;

  St_BufPut16(g_idx, I_BLOCK, block);
  g_idx[I_KLEN] = klen;
  g_idx[I_KLEN + 1] = 0;
  St_BufPut16(g_idx, I_KOFF, koff);
  g_idx[I_SLAVE] = 1;
  St_BufPut32(g_idx, I_ADDR, addr);
  g_idx[I_DLEN] = (uint8_t)(vlen & 0xFF);
  g_idx[I_DLEN + 1] = (uint8_t)(vlen >> 8);
  g_idx[I_ENC] = enc;
  g_idx[I_FLAGS] = RF_VALID;
  St_WriteIdx(idx);

  St_ReadSlot(slot);
  kv = St_BufGet16(g_slot, S_KV);
  if (is_new) kv++;
  St_BufPut16(g_slot, S_KV, kv);
  for (i = 0; i < 4; i++) g_slot[S_MTIME + i] = ts4[i];
  St_WriteSlot(slot);

  St_BufPut32(p2_buf, 0, addr);
  p2_buf[4] = (uint8_t)(enc ? RF_ENC : 0);
  return ST_OK;
}

static void cmd_kv_write(void) {
  uint8_t klen, r;
  uint16_t block, vlen;
  uint16_t v;

  if (!allow_auth()) return;
  if (p2_len < 9) { P2_SendStatus(ST_PARAM); return; }

  block = pb16(0);
  klen  = pb8(6);
  if (klen == 0 || klen > KLEN_MAX) { P2_SendStatus(ST_PARAM); return; }
  if ((uint16_t)(9 + klen) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  v = (uint16_t)(7 + klen);
  vlen = pb16((uint8_t)v);
  if (vlen > VLEN_MAX) { P2_SendStatus(ST_PARAM); return; }
  if ((uint16_t)(v + 2 + vlen) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  r = kv_store(block, p2_buf + 7, klen, p2_buf + v + 2, vlen, p2_buf + 2, 0, 0, 0);
  if (r != ST_OK) { P2_SendStatus(r); return; }
  P2_Send(ST_OK, 3);
}

static void cmd_kv_write_enc(void) {
  uint8_t klen, r;
  uint16_t block, vlen, p;

  if (!allow_auth()) return;
  if (p2_len < 9) { P2_SendStatus(ST_PARAM); return; }

  block = pb16(0);
  klen  = pb8(6);
  if (klen == 0 || klen > KLEN_MAX) { P2_SendStatus(ST_PARAM); return; }

  p = (uint16_t)(7 + klen);
  if ((uint16_t)(p + 2 + 12 + 16) > p2_len) { P2_SendStatus(ST_PARAM); return; }
  vlen = pb16((uint8_t)p);
  if (vlen > VLEN_MAX) { P2_SendStatus(ST_PARAM); return; }
  if ((uint16_t)(p + 2 + 12 + 16 + vlen) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  r = kv_store(block, p2_buf + 7, klen, p2_buf + p + 30, vlen, p2_buf + 2,
               1, p2_buf + p + 2, p2_buf + p + 14);
  if (r != ST_OK) { P2_SendStatus(r); return; }
  P2_Send(ST_OK, 3);
}

static void cmd_kv_read(void) {
  uint8_t klen, maxlen, clen, i, n;
  uint16_t block, off, idx, total16;
  uint32_t addr, koff;

  if (!allow_auth()) return;
  if (p2_len < 6) { P2_SendStatus(ST_PARAM); return; }

  block = pb16(0);
  klen  = pb8(2);
  if (klen == 0 || klen > KLEN_MAX || (uint16_t)(3 + klen + 3) > p2_len) {
    P2_SendStatus(ST_PARAM);
    return;
  }
  off = pb16((uint8_t)(3 + klen));
  maxlen = pb8((uint8_t)(5 + klen));

  idx = St_FindKey(block, p2_buf + 3, klen);
  if (idx == 0xFFFF) { P2_SendStatus(ST_KEY_NOT_FOUND); return; }
  St_ReadIdx(idx);

  addr = St_BufGet32(g_idx, I_ADDR);
  if (St_ReadRec(addr) == 0xFF) { P2_SendStatus(ST_KEY_NOT_FOUND); return; }

  total16 = (uint16_t)g_rec[R_VLEN];
  if (off > total16) { P2_SendStatus(ST_PARAM); return; }

  clen = (uint8_t)(total16 - off);
  if (clen > maxlen) clen = maxlen;
  if (clen > 200) clen = 200;

  koff = addr + (uint32_t)((g_rec[R_FLAGS] & RF_ENC) ? REC_HDR_ENC : REC_HDR_PLAIN)
              + (uint32_t)g_rec[R_KLEN] + (uint32_t)off;

  p2_buf[0] = g_rec[R_FLAGS];
  p2_buf[1] = g_enc;
  for (i = 0; i < 4; i++) p2_buf[2 + i] = g_rec[R_MTIME + i];
  p2_buf[6] = (uint8_t)(total16 & 0xFF);
  p2_buf[7] = (uint8_t)(total16 >> 8);
  p2_buf[8] = clen;

  EEPROM_SetAddress(IC1);
  if (clen > 0) EEPROM_ReadBytes(koff, p2_buf + 9, clen);

  /* P2.2：加密记录在首包（off=0）末尾附上 nonce12 + tag16，
   * 上位机才能做 AES-GCM 的完整性校验（0x32 只回密文）。
   * 每块 200B 的上限不受影响：9 + 200 + 28 = 237 < 264。 */
  n = (uint8_t)(9 + clen);
  if (off == 0 && (g_rec[R_FLAGS] & RF_ENC)) {
    for (i = 0; i < 12; i++) p2_buf[n++] = g_rec[R_NONCE + i];
    for (i = 0; i < 16; i++) p2_buf[n++] = g_rec[R_TAG + i];
  }

  P2_Send(ST_OK, n);
}

static void cmd_kv_delete(void) {
  uint8_t klen, slot;
  uint16_t block, idx;

  if (!allow_auth()) return;
  if (p2_len < 3) { P2_SendStatus(ST_PARAM); return; }

  block = pb16(0);
  klen  = pb8(2);
  if (klen == 0 || klen > KLEN_MAX || (uint16_t)(3 + klen) > p2_len) {
    P2_SendStatus(ST_PARAM);
    return;
  }

  idx = St_FindKey(block, p2_buf + 3, klen);
  if (idx == 0xFFFF) { P2_SendStatus(ST_KEY_NOT_FOUND); return; }

  St_DelRec(St_BufGet32(g_idx, I_ADDR));
  g_idx[I_BLOCK] = 0xFF;
  g_idx[I_BLOCK + 1] = 0xFF;
  g_idx[I_FLAGS] = 0;
  St_WriteIdx(idx);

  slot = St_FindSlotById(block);
  if (slot != 0xFF) {
    St_ReadSlot(slot);
    if (St_BufGet16(g_slot, S_KV) > 0)
      St_BufPut16(g_slot, S_KV, (uint16_t)(St_BufGet16(g_slot, S_KV) - 1));
    St_WriteSlot(slot);
  }

  St_SaveStats();
  P2_SendStatus(ST_OK);
}


static void cmd_kv_list(void) {
  uint8_t start, max, count = 0, seen = 0, n = 0, i, j, klen2, nl;
  uint16_t block;

  if (!allow_auth()) return;
  if (p2_len < 4) { P2_SendStatus(ST_PARAM); return; }

  block = pb16(0);
  start = pb8(2);
  max   = pb8(3);

  for (i = 0; i < g_kmax; i++) {
    St_ReadIdx(i);
    if (St_BufGet16(g_idx, I_BLOCK) != block) continue;
    if (!(g_idx[I_FLAGS] & RF_VALID)) continue;
    if (seen++ < start) continue;
    if (count >= max) break;

    if (St_ReadRec(St_BufGet32(g_idx, I_ADDR)) == 0xFF) continue;
    klen2 = g_idx[I_KLEN];

    if ((uint16_t)n + 9 + klen2 > 250) break;

    p2_buf[n++] = klen2;
    for (j = 0; j < klen2; j++) {
      /* key 在 key 池里（chip0） */
      EEPROM_SetAddress(IC0);
      p2_buf[n++] = EEPROM_ReadByte((uint16_t)(St_BufGet16(g_idx, I_KOFF) + j));
    }
    p2_buf[n++] = g_rec[R_FLAGS];
    p2_buf[n++] = g_enc;
    for (j = 0; j < 4; j++) p2_buf[n++] = g_rec[R_MTIME + j];
    p2_buf[n++] = g_rec[R_VLEN];
    p2_buf[n++] = 0;
    count++;
  }

  for (nl = n; nl > 0; nl--) p2_buf[nl] = p2_buf[nl - 1];
  p2_buf[0] = count;
  P2_Send(ST_OK, (uint16_t)(n + 1));
}

/* ------------------------------------------------------------ 维护 */
static void cmd_init(void) {
  uint8_t chip0, chip1, enc, kdf, plen, nlen;
  uint8_t r;

  if (p2_len < 22) { P2_SendStatus(ST_PARAM); return; }

  chip0 = pb8(0);
  chip1 = pb8(1);
  enc   = pb8(2);
  kdf   = pb8(3);
  plen  = pb8(20);
  if ((uint16_t)(21 + plen + 1) > p2_len) { P2_SendStatus(ST_PARAM); return; }
  nlen = pb8((uint8_t)(21 + plen));
  if ((uint16_t)(22 + plen + nlen) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  /* 已初始化且设了密码：必须先验证，避免任意人清库 */
  if ((g_flags & F_INIT) && (g_flags & F_PWD_AUTH) && !g_authed) {
    P2_SendStatus(ST_NOT_AUTH);
    return;
  }

  r = St_InitDevice(p2_buf + 22 + plen, nlen, p2_buf + 21, plen, enc, kdf,
                    p2_buf + 4, chip0, chip1);
  if (r != ST_OK) { P2_SendStatus(r); return; }

  St_BufPut32(p2_buf, 0, St_ChipBytes(chip0));
  St_BufPut32(p2_buf, 4, St_ChipBytes(chip1));
  p2_buf[8] = g_bmax;
  p2_buf[9] = g_kmax;
  P2_Send(ST_OK, 10);
}

static void cmd_format(void) {
  if (!allow_auth()) return;
  St_Format();
  P2_SendStatus(ST_OK);
}

/* 0x52 空间整理：回收被删除记录的占用（不动活数据），回 12 字节
 * [回收字节 u32][used u32][free u32]。真正的碎片整理不是必需的：
 * 分配器本就按位图复用空洞，这里只把"无效记录"整段还给空闲池。 */
static void cmd_defrag(void) {
  uint32_t r;
  if (!allow_auth()) return;
  r = St_Gc();
  St_BufPut32(p2_buf, 0, r);
  St_BufPut32(p2_buf, 4, g_used);
  St_BufPut32(p2_buf, 8, g_free);
  P2_Send(ST_OK, 12);
}

static void cmd_config_enc(void) {
  uint8_t enc, kdf, blen, i;
  if (!allow_auth()) return;
  if (p2_len < 18) { P2_SendStatus(ST_PARAM); return; }
  if (St_CountKeys() != 0) { P2_SendStatus(ST_FAIL); return; }  /* 有数据必须 INIT */

  enc = pb8(0);
  kdf = pb8(1);
  blen = pb8(18);
  if (blen > 44 || (uint16_t)(19 + blen) > p2_len) { P2_SendStatus(ST_PARAM); return; }

  g_enc = enc;
  g_kdf = kdf;
  for (i = 0; i < 16; i++) g_salt[i] = p2_buf[2 + i];
  g_blob_len = blen;
  for (i = 0; i < 44; i++) g_blob[i] = (i < blen) ? p2_buf[19 + i] : 0;

  if (enc != 0) g_flags |= F_ENC; else g_flags &= (uint8_t)~F_ENC;
  St_Save();
  P2_SendStatus(ST_OK);
}

/* ------------------------------------------------------------ 分发 */
void Cmd2_Dispatch(void) {
  switch (p2_cmd) {
    case CMD_PING:         cmd_ping(); break;
    case CMD_VERSION:      cmd_version(); break;
    case CMD_INFO:         cmd_info(); break;
    case CMD_CAPACITY:     cmd_capacity(); break;
    case CMD_CONFIG_GET:   cmd_config_get(); break;
    case CMD_CONFIG_ENC:   cmd_config_enc(); break;

    case CMD_AUTH_VERIFY:  cmd_auth_verify(); break;
    case CMD_AUTH_SET:     cmd_auth_set(); break;
    case CMD_AUTH_ENABLE:  cmd_auth_enable(); break;
    case CMD_AUTH_DISABLE: cmd_auth_disable(); break;
    case CMD_AUTH_LOGOUT:  cmd_auth_logout(); break;

    case CMD_BLOCK_CREATE: cmd_block_create(); break;
    case CMD_BLOCK_RENAME: cmd_block_rename(); break;
    case CMD_BLOCK_DELETE: cmd_block_delete(); break;
    case CMD_BLOCK_LIST:   cmd_block_list(); break;
    case CMD_BLOCK_OPEN:   cmd_block_open(); break;

    case CMD_KV_WRITE:     cmd_kv_write(); break;
    case CMD_KV_WRITE_ENC: cmd_kv_write_enc(); break;
    case CMD_KV_READ:      cmd_kv_read(); break;
    case CMD_KV_DELETE:    cmd_kv_delete(); break;
    case CMD_KV_LIST:      cmd_kv_list(); break;

    case CMD_INIT:         cmd_init(); break;
    case CMD_FORMAT:       cmd_format(); break;
    case CMD_DEFRAG:       cmd_defrag(); break;

    default:               P2_SendStatus(ST_UNKNOWN_CMD); break;
  }
}

/* ------------------------------------------------------------ 文本兼容（只留版本探测）
 * 上位机握手靠 AT+VERSION 判定 P2.x，所以这一条必须留着；
 * ECHO/PING/INFO 那几条纯文本命令已经没有调用者，删掉省 ~150B Flash。 */
void Cmd2_TextCommand(char *line) {
  uint8_t i = 0;
  if (line[0] == 'A' && line[1] == 'T' && line[2] == '+') i = 3;
  if (line[i] == 'V' || line[i] == 'v') Uart1_SendString(VER_TEXT);
  else                                  Uart1_SendString("ERR+4\r\n");
}
