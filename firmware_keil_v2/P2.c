#include "P2.h"
#include "Serial/Serial.h"

uint8_t xdata p2_buf[P2_BUF_SIZE];
uint8_t p2_len = 0;
uint8_t p2_seq = 0;
uint8_t p2_cmd = 0;

static uint16_t p2_crc_step(uint16_t crc, uint8_t b) {
  uint8_t i;
  crc ^= b;
  for (i = 0; i < 8; i++) {
    if (crc & 1) crc = (uint16_t)((crc >> 1) ^ 0xA001);
    else         crc = (uint16_t)(crc >> 1);
  }
  return crc;
}


/* 非阻塞取一个字节，超时返回 0。timeout 单位约几十微秒的循环轮次。 */
static uint8_t p2_getc(uint8_t *out, uint16_t timeout) {
  uint16_t idle = 0;
  while (!Uart1_RxGet(out)) {
    if (timeout) {
      if (++idle >= timeout) return 0;
    }
  }
  return 1;
}

/* 返回 1 表示收到一帧完整、CRC 正确的请求；负载在 p2_buf[0..p2_len-1] */
uint8_t P2_ReadFrame(void) {
  uint8_t hdr[5];
  uint8_t b, len, payload, i;
  uint16_t crc, rx_crc;

  if (!p2_getc(&hdr[0], 30000)) return 0;
  if (hdr[0] != P2_H1) return 0;

  if (!p2_getc(&hdr[1], 30000)) return 0;
  if (hdr[1] != P2_H2) return 0;

  if (!p2_getc(&len, 30000)) return 0;
  if (len < 2 || len > P2_MAX_PAYLOAD) return 0;
  hdr[2] = len;

  if (!p2_getc(&hdr[3], 30000)) return 0;   /* SEQ */
  if (!p2_getc(&hdr[4], 30000)) return 0;   /* CMD */

  payload = (uint8_t)(len - 2);
  for (i = 0; i < payload; i++) {
    if (!p2_getc(&p2_buf[i], 30000)) return 0;
  }

  if (!p2_getc(&b, 30000)) return 0;
  rx_crc = b;
  if (!p2_getc(&b, 30000)) return 0;
  rx_crc |= (uint16_t)((uint16_t)b << 8);

  crc = 0xFFFF;
  for (i = 0; i < 5; i++) crc = p2_crc_step(crc, hdr[i]);
  for (i = 0; i < payload; i++) crc = p2_crc_step(crc, p2_buf[i]);
  if (crc != rx_crc) return 0;                       /* CRC 错：静默丢弃 */

  p2_len = payload;
  p2_seq = hdr[3];
  p2_cmd = hdr[4];
  return 1;
}

void P2_Send(uint8_t status, uint16_t payload_len) {
  uint8_t hdr[5];
  uint16_t crc = 0xFFFF;
  uint16_t i;

  hdr[0] = P2_H1;
  hdr[1] = P2_H2;
  hdr[2] = (uint8_t)(2 + payload_len);
  hdr[3] = p2_seq;
  hdr[4] = status;

  for (i = 0; i < 5; i++) crc = p2_crc_step(crc, hdr[i]);
  for (i = 0; i < payload_len; i++) crc = p2_crc_step(crc, p2_buf[i]);

  for (i = 0; i < 5; i++) Uart1_SendByte(hdr[i]);
  for (i = 0; i < payload_len; i++) Uart1_SendByte(p2_buf[i]);
  Uart1_SendByte((uint8_t)(crc & 0xFF));
  Uart1_SendByte((uint8_t)(crc >> 8));
}

void P2_SendStatus(uint8_t status) {
  P2_Send(status, 0);
}
