#include "CommandParser.h"
#include "ConfigMgr.h"
#include "StorageMgr.h"
#include "FeatTag.h"
#include "Serial.h"
#include "BuildCfg.h"

#define FIRMWARE_NAME "ArchivumU"
#define FIRMWARE_VERSION "1.0.12"
#define FIRMWARE_DATE "2026-08-01"

/* 串口行缓冲: 存放一条以 \r 或 \n 结束的 AT 指令
 * 必须显式放 xdata：本工程用 COMPACT 内存模式，普通静态变量会落到 pdata 区，
 * 而 pdata 只能寻址一个 256B 页。64B 的缓冲留在 pdata 会把整页挤爆，
 * 触发 BL51 的 L18 (SEGMENT DOES NOT FIT IN PDATA PAGE)，导致部分 pdata 变量
 * 被定位到第二页、运行时互相踩踏。STC8G1K17A 有 1280B xdata，放这里最合适。 */
static uint8_t xdata cmd_buf[64];

void main(void) {
  /* 见下方长注释：COMPACT 模式下 pdata 的高 8 位地址来自 P2，必须先清 0。
   * 真正的修复在 STARTUP.A51（PPAGEENABLE=1），这句是二次保险。 */
  P2 = 0x00;

  Uart1_Init();

#if ARCHU_BOOT_BANNER
  /* 上电自检第一步：证明 UART / 波特率 / 发送链路是通的 */
  Uart1_SendString("\r\nBOOT ");
  Uart1_SendString(FIRMWARE_VERSION);
  Uart1_SendString(" P2=");
  Uart1_SendNumber((uint16_t)P2);
#endif

  StorageMgr_Init();          /* 内部 I2C_Init()：会扫描 P_SW2.I2C_S 四组引脚 */

#if ARCHU_BOOT_BANNER
  /* 上电自检第二步：I2C 引脚组 / 配置区标志 / 最后一次总线错误码。
   * 这一行打得出来，就说明初始化没有卡住；打不出来就是卡在上面的 I2C 里。 */
  Uart1_SendString(" ACK=");
  Uart1_SendNumber((uint16_t)I2C_Found);   /* 0 = 四组 I2C 引脚都没器件应答 */
  Uart1_SendString(" I2C=");
  Uart1_SendNumber((uint16_t)I2C_Sel);
  Uart1_SendString(" CFG=");
  Uart1_SendNumber((uint16_t)ConfigMgr_GetFlags());
  Uart1_SendString(" ERR=");
  Uart1_SendNumber((uint16_t)I2C_Err);
  Uart1_SendString(" RX=");
  Uart1_SendNumber((uint16_t)ARCHU_RX_ECHO_PROBE);   /* 1 = 回显探针已打开 */
  Uart1_SendString("\r\n");
#endif

  while (1) {
    /* 阻塞接收一行指令(超时返回0), 收到后交给解析器分发 */
    /* 超时不再传 0（无限等）：传 20 表示"约 20ms 没新字节就把已有的内容交上去"，
     * 这样主机即使没发回车换行，指令也能被解析，不会一直攒在缓冲里。 */
    if (Uart1_ReceiveString(cmd_buf, sizeof(cmd_buf), 20) > 0) {
      CMD_Parser((char *)cmd_buf);
    }
  }
}
