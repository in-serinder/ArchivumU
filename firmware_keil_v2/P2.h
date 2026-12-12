#ifndef __P2_H__
#define __P2_H__

#include "AI8G.h"

/* 帧头与缓冲区 */
#define P2_H1          0xA5
#define P2_H2          0x5A
#define P2_BUF_SIZE    264
#define P2_MAX_PAYLOAD 253

/* 状态码（低段沿用 V1） */
#define ST_OK             0
#define ST_FAIL           1
#define ST_NO_PASS        2
#define ST_NOT_AUTH       3
#define ST_PARAM          4
#define ST_UNKNOWN        5
#define ST_DATA_FULL      6
#define ST_DATA_NOT_INIT  7
#define ST_BITMAP_FULL    8
#define ST_BLOCK_NOT_FOUND 9
#define ST_KEY_NOT_FOUND  10
#define ST_BLOCK_EXIST    11
#define ST_KEY_EXIST      12
#define ST_SIZE_INVALID   13
#define ST_WRITE_PROTECT  14
#define ST_CRC_FAIL       15
#define ST_ENC_UNSUPPORTED 16
#define ST_TIMEOUT        17
#define ST_FRAME_CRC      0x80
#define ST_FRAME_LEN      0x81
#define ST_UNKNOWN_CMD    0x82
#define ST_BUSY           0x83
#define ST_NOT_SUPPORTED  0x84
#define ST_LAYOUT_INVALID 0x85

/* 命令字 */
#define CMD_PING          0x01
#define CMD_VERSION       0x02
#define CMD_INFO          0x03
#define CMD_CAPACITY      0x04
#define CMD_CONFIG_GET    0x05
#define CMD_CONFIG_ENC    0x06

#define CMD_AUTH_VERIFY   0x10
#define CMD_AUTH_SET      0x11
#define CMD_AUTH_ENABLE   0x12
#define CMD_AUTH_DISABLE  0x13
#define CMD_AUTH_LOGOUT   0x14

#define CMD_BLOCK_CREATE  0x20
#define CMD_BLOCK_RENAME  0x21
#define CMD_BLOCK_DELETE  0x22
#define CMD_BLOCK_LIST    0x23
#define CMD_BLOCK_OPEN    0x24
#define CMD_BLOCK_GET     0x25

#define CMD_KV_WRITE      0x30
#define CMD_KV_WRITE_ENC  0x31
#define CMD_KV_READ       0x32
#define CMD_KV_DELETE     0x33
#define CMD_KV_META       0x34
#define CMD_KV_LIST       0x41

#define CMD_INIT          0x50
#define CMD_FORMAT        0x51
#define CMD_DEFRAG        0x52

extern uint8_t xdata p2_buf[P2_BUF_SIZE];
extern uint8_t p2_len;       /* 负载长度 */
extern uint8_t p2_seq;
extern uint8_t p2_cmd;

uint8_t P2_ReadFrame(void);          /* 1 = 收到完整且校验通过的帧 */
void P2_Send(uint8_t status, uint16_t payload_len);
void P2_SendStatus(uint8_t status);

#endif
