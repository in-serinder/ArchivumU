#ifndef __SERIAL_H__
#define __SERIAL_H_

#include "AI8G.h"

void Uart1_Init(void);
void Uart1_SendByte(unsigned char byte);
void Uart1_SendString(const char *str);
void Uart1_SendHexBuffer(uint8_t *buf, uint16_t len);
void Uart1_SendHex(uint8_t byte);
uint8_t Uart1_ReceiveByte(void);

uint8_t Uart1_ReceiveString(uint8_t *buf, uint8_t max_len, uint16_t timeout);

/* V2 二进制协议：非阻塞取字节 / 预看一个字节（1 = 有数据） */
uint8_t Uart1_RxGet(uint8_t *out);
uint8_t Uart1_RxPeek(uint8_t *out);

#endif // __SERIAL_H__
