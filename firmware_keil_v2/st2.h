#ifndef __ST2_H__
#define __ST2_H__

#include "AI8G.h"

/* 片选（7 位地址） */
#define IC0 0x50
#define IC1 0x51

/* 配置区偏移（S3.0：容量/统计字段扩到 4 字节，支持 128KB 片）
 * 从 0x12 起整体后移 2 字节（ACCESS 变 2B 不变，但 NAME 前移？不：见下） */
#define C_CHK        0x00
#define C_FLAGS      0x01
#define C_PWD        0x02   /* 16B -> 0x12 */
#define C_ACCESS     0x12   /* u16  -> 0x14 */
#define C_NAME       0x14   /* 18B  -> 0x26 */
#define C_ENC        0x26
#define C_KDF        0x27
#define C_CHIP0      0x28
#define C_CHIP1      0x29
#define C_SLAVE      0x2A
#define C_SVER       0x2B
#define C_SALT       0x2C   /* 16B -> 0x3C */
#define C_BT_OFF     0x3C
#define C_BT_LEN     0x3E
#define C_KI_OFF     0x40
#define C_KI_LEN     0x42
#define C_KP_OFF     0x44
#define C_KP_LEN     0x46
#define C_BM_OFF     0x48
#define C_BM_LEN     0x4A
#define C_BMAX       0x4C
#define C_KMAX       0x4D
#define C_USAGE      0x4E
#define C_TOTAL      0x50   /* u32 */
#define C_USED       0x54   /* u32 */
#define C_FREE       0x58   /* u32 */
#define C_HWM        0x5C   /* u32 */
#define C_NEXT       0x60   /* u32 */
#define C_BLOB_LEN   0x64
#define C_BLOB       0x65   /* 44B -> 0x91 */
#define C_EXT        0x91   /* kp_next(u16) 等 */

#define CFG_SIZE     256
#define SVER_V2      3   /* S3.0：4 字节容量/地址 */

/* 标志位 */
#define F_INIT       0x01
#define F_PWD_AUTH   0x02
#define F_ENC        0x04
#define F_READONLY   0x08

/* 块目录（41B） */
#define SLOT_SIZE    41
#define S_ID         0
#define S_NAME       2
#define S_FLAGS      22
#define S_KV         23
#define S_IDXOFF     25
#define S_IDXLEN     27
#define S_CTIME      29
#define S_MTIME      33
#define S_ATIME      37

/* 键索引（15B）：I_ADDR 扩到 4 字节，支持 128KB 数据片 */
#define IDX_SIZE     15
#define I_BLOCK      0
#define I_KLEN       2
#define I_KOFF       4
#define I_SLAVE      6
#define I_ADDR       7   /* u32 -> 0x0B */
#define I_DLEN       11
#define I_ENC        13
#define I_FLAGS      14

/* 记录头 */
#define R_MAGIC      0
#define R_FLAGS      1
#define R_KLEN       2
#define R_VLEN       3
#define R_BLOCK      4
#define R_MTIME      6
#define R_NONCE      10
#define R_TAG        22
#define REC_HDR_PLAIN 10
#define REC_HDR_ENC   38
#define REC_TAIL      2

#define RF_VALID     0x01
#define RF_ENC       0x02

#define DATA_HEAD_SIZE 16
#define DH_MAGIC     0x5A
#define DH_VER       3   /* S3.0 */

#define KLEN_MAX     32
#define VLEN_MAX     240

extern uint8_t xdata g_slot[SLOT_SIZE];
extern uint8_t xdata g_idx[IDX_SIZE];
extern uint8_t xdata g_rec[REC_HDR_ENC];
extern uint8_t xdata g_key[KLEN_MAX];

/* 运行期配置 */
extern uint8_t  g_flags, g_enc, g_kdf, g_chip0, g_chip1, g_authed;
extern uint8_t  g_bmax, g_kmax, g_blob_len;
extern uint32_t g_total, g_used, g_free, g_hwm, g_next;  /* 可达 128KB，必须 32 位 */
extern uint8_t  g_usage;
extern uint16_t g_access;
extern uint16_t g_bt_off, g_ki_off, g_kp_off, g_bm_off;
extern uint16_t g_kp_len, g_bm_len, g_kp_next;
extern uint8_t  g_pwd[16];
extern uint8_t  g_salt[16];
extern uint8_t  xdata g_blob[44];
extern char     g_name[18];

uint16_t St_BufGet16(uint8_t *b, uint8_t off);
void     St_BufPut16(uint8_t *b, uint8_t off, uint16_t v);
uint32_t St_BufGet32(uint8_t *b, uint8_t off);
void     St_BufPut32(uint8_t *b, uint8_t off, uint32_t v);
void     St_CfgWrite8(uint16_t off, uint8_t v);
void     St_CfgWriteBytes(uint16_t off, const uint8_t *src, uint8_t n);
void     St_TouchCfg(void);

uint32_t St_ChipBytes(uint8_t sz);
uint8_t  St_Load(void);
void     St_Save(void);
void     St_SaveStats(void);
uint8_t  St_CountBlocks(void);
uint16_t St_CountKeys(void);
uint8_t  St_InitDevice(const uint8_t *name, uint8_t nlen, const uint8_t *pwd, uint8_t plen,
                       uint8_t enc, uint8_t kdf, const uint8_t *salt,
                       uint8_t chip0, uint8_t chip1);
uint8_t  St_Format(void);

uint8_t  St_ReadSlot(uint8_t idx);
void     St_WriteSlot(uint8_t idx);
uint8_t  St_FindSlotById(uint16_t id);
uint8_t  St_FindSlotByName(const uint8_t *name, uint8_t nlen);
uint16_t St_NextBlockId(void);

void     St_ReadIdx(uint16_t i);
void     St_WriteIdx(uint16_t i);
uint16_t St_AllocIdx(void);
uint16_t St_FindKey(uint16_t block, const uint8_t *key, uint8_t klen);
uint16_t St_KeyPoolAlloc(uint8_t klen);

uint32_t St_AppendRec(uint16_t block, const uint8_t *key, uint8_t klen,
                      const uint8_t *val, uint16_t vlen, const uint8_t *ts4,
                      uint8_t enc, const uint8_t *nonce, const uint8_t *tag);
uint8_t  St_ReadRec(uint32_t addr);
void     St_DelRec(uint32_t addr);
uint32_t St_AllocRec(uint16_t len);
uint32_t St_Gc(void);

#endif
