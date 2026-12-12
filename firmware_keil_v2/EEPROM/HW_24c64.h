#ifndef __HW_24C64_H__
#define __HW_24C64_H__
#include "AI8G.h"


// sbit SDA = P3 ^ 3;
// sbit SCL = P3 ^ 2;

#define SDA P33
#define SCL P32

#define IC0_WP  P54
#define IC1_WP  P55

/* 页大小按芯片型号在运行时设定（见 EEPROM_Config）：
 *   24C32/64 = 32，24C128/256 = 64，24C512 = 128，24C1024 = 256。
 * 页写不能跨页边界，所以这里必须跟着片子走，否则 128KB 片会写回卷。 */
#define EEPROM_PAGE_SIZE   32          /* 默认值（24C32/64） */
extern uint16_t EEPROM_PageSize;       /* 运行期实际页大小 */

extern uint8_t EEPROM_ADDR;   // 8位I2C写地址：#0=0xA0, #1=0xA2（由 I2C_Init 赋值）
extern uint8_t I2C_Err;       // 0=OK 1=DevAddrNACK 2=AddrHiNACK 3=AddrLoNACK 4=DataNACK 5=ReadAddrNACK 6=总线超时
extern uint8_t I2C_Sel;       // 实测可用的 P_SW2.I2C_S 引脚组(0~3)
extern uint8_t I2C_Found;     // 1 = 有器件应答；0 = 四组全无应答

void I2C_Init(void);
void I2C_Start(void);
void I2C_Stop(void);
void I2C_SendByte(uint8_t byte);
uint8_t I2C_ReceiveByte(void);
bit I2C_WaitAck(void);
void I2C_SendAck(bit ack);

/* 地址是 32 位：24C64 只需要 16 位，24C1024 是 128KB（17 位）。
 * 17 位中的最高位 A16 放在器件地址的 bit1（24C1024 特有），
 * 由驱动内部根据 EEPROM_A16 自动拼接，调用方只管传线性地址。 */
void EEPROM_WriteByte(uint32_t addr, uint8_t dat);
uint8_t EEPROM_ReadByte(uint32_t addr);
/* 顺序读：一次 I2C 事务读完 len 个字节（地址自增）。
 * 读连续字段（键索引 13B、块目录 37B、配置区）必须用它，
 * 逐字节读会把事务开销放大 3~4 倍。返回 1 成功。 */
uint8_t EEPROM_ReadBytes(uint32_t addr, uint8_t *buf, uint8_t len);
void EEPROM_SetAddress(uint16_t addr);  // 入参:7位设备地址(0x50/#0, 0x51/#1)

/* 按 0x51 片的容量代码配置驱动：
 *   6 = 24C1024 → A16 走器件地址 bit1，基址 0xA4，页 256B
 *   其它        → 基址 0xA2，页按型号（32/64/128）
 * ★ 24C1024 的 A0/A1 引脚被 P0 占用，同一总线只能挂一片，
 *   所以只允许「数据片」是 24C1024，配置片最大 24C512。 */
void EEPROM_Config(uint8_t chip1_code);
void EEPROM_Fill(uint32_t addr, uint32_t size, uint8_t byte);  // 从addr起连续写size字节

void EEPROM_WriteString(uint16_t addr, uint8_t *str);  // 从addr起始连续写入字符串(含结尾'\0')
uint8_t EEPROM_ReadString(uint16_t addr, uint8_t *buf, uint8_t maxLen);  // 从addr起始读字符串，返回字符数(不含'\0')

  // 整片24C64清零(格式化EEPROM)

/* main.c 兼容宏 */
#define HW_I2C_Init          I2C_Init
#define HW_EEPROM_WriteByte  EEPROM_WriteByte
#define HW_EEPROM_ReadByte   EEPROM_ReadByte
#define HW_EEPROM_SetAddress EEPROM_SetAddress
#define HW_EEPROM_WriteString EEPROM_WriteString
#define HW_EEPROM_ReadString  EEPROM_ReadString

#endif /* __HW_24C64_H__ */