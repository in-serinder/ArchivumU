#include "AI8G.h"
#include "Serial/Serial.h"
#include "EEPROM/HW_24c64.h"
#include "P2.h"
#include "st2.h"
#include "cmd2.h"

/* 文本兼容模式的行缓冲（仅 VERSION/ECHO/INFO，供串口助手确认设备活着） */
static uint8_t xdata text_buf[32];

void main(void) {
  uint8_t b;

  /* COMPACT 模式下 pdata 高 8 位来自 P2，启动先清零（见 STARTUP.A51 的 PPAGEENABLE） */
  P2 = 0x00;

  Uart1_Init();
  I2C_Init();                 /* 内部扫描 P_SW2.I2C_S 四组引脚 */
  St_Load();                  /* 校验配置；失败则 g_flags=0，等待 INIT */

  while (1) {
    if (Uart1_RxPeek(&b)) {
      if (b == P2_H1) {
        /* 二进制帧：整帧收完并校验通过才分发 */
        if (P2_ReadFrame()) Cmd2_Dispatch();
      } else {
        /* 文本兼容：只处理 VERSION / ECHO / INFO，其它回 ERR+4 */
        if (Uart1_ReceiveString(text_buf, sizeof(text_buf), 20) > 0) {
          Cmd2_TextCommand((char *)text_buf);
        }
      }
    }
  }
}
