#include "Serial.h"
#include "BuildCfg.h"

/* ============================================================
 * UART1 驱动 @22.1184MHz —— 中断收 + 查询发
 * ------------------------------------------------------------
 * 为什么必须中断收：
 *   8051 的 SBUF 只有一级缓冲，RI 置位后下一个字节会直接覆盖它。
 *   纯轮询时只要主循环里有任何一处阻塞超过 87us（115200 下一个字节的时间），
 *   就会丢字节 —— 实测过两次：一段 0.3ms 的空转延时能把 AT+ECHO 吃成 AECHO，
 *   同步回显也一样。改用中断后字节由硬件送进环形缓冲，主循环再慢也不会丢。
 *
 * TI 归谁清：
 *   ES=1 会同时打开 RI 和 TI 中断。中断里不清 TI 会一直重入；
 *   中断里清了 TI，发送函数里的 while(!TI) 又永远等不到。
 *   所以约定：**TI 由中断清零，发送函数等标志位 s_tx_done**，两边不抢。
 * ============================================================ */

#define UART1_RX_SIZE   64          /* 必须是 2 的幂：环形缓冲靠 &(size-1) 取模 */

static uint8_t xdata s_rx_buf[UART1_RX_SIZE];
static volatile uint8_t s_rx_rd = 0;
static volatile uint8_t s_rx_wr = 0;
static volatile bit     s_tx_done = 1;

/* 115200bps @ 22.1184MHz（Timer1 12T 模式，16 位自动重装）
 *
 * 原来的坑：AUXR |= 0x40 置的是 bit6 = T0x12（Timer0 的选择），
 *   而 UART1 用的是 Timer1，看的是 bit7 = T1x12。
 *   于是 Timer1 停在复位默认的 12T，却配着按 1T 算的 0xFFD0：
 *      实际波特率 = 22.1184MHz/12/4/48 = 9600（差 12 倍）
 *   现在用 STC-ISP 的 12T 参数 0xFFFC -> 115200，误差 0。
 */
void Uart1_Init(void) {
  SCON = 0x50;  /* 8 位数据，可变波特率，REN=1 允许接收 */
  AUXR &= 0x3F; /* T0x12=0 / T1x12=0 -> 两个定时器都 12T（UART1 只关心 bit7） */
  AUXR &= 0xFE; /* S1ST2=0：串口1 选定时器1 为波特率发生器 */
  TMOD &= 0x0F; /* 定时器1 -> 模式0（STC8：16 位自动重装） */
  TL1 = 0xFC;   /* 0xFFFC -> 115200bps @22.1184MHz */
  TH1 = 0xFF;
  ET1 = 0;      /* 禁止定时器1中断 */
  TR1 = 1;      /* 启动定时器1 */
  TI  = 0;
  RI  = 0;
  ES  = 1;      /* 串口1中断允许 */
  EA  = 1;      /* 总中断必须在这里就开：发送靠中断置 s_tx_done，
                 * 而且后面 I2C 扫描要几十毫秒，早开才不会漏掉主机的握手帧 */
}

/* 串口1 中断：向量 4（0x0023）。只做搬运，不做业务逻辑，保证足够快。 */
void Uart1_Isr(void) interrupt 4 {
  uint8_t dat, nxt;

  if (RI) {
    RI  = 0;
    dat = SBUF;
    nxt = (uint8_t)((s_rx_wr + 1) & (UART1_RX_SIZE - 1));
    if (nxt != s_rx_rd) {        /* 满了丢最新，保住已有的半条指令 */
      s_rx_buf[s_rx_wr] = dat;
      s_rx_wr = nxt;
    }
  }
  if (TI) {                      /* TI 归中断清，发送函数只等标志 */
    TI = 0;
    s_tx_done = 1;
  }
}

void Uart1_SendByte(uint8_t byte) {
  uint16_t t = 30000;            /* 防死等：约 10ms，一个字节只要 87us */
  s_tx_done = 0;
  SBUF = byte;
  while (!s_tx_done) {
    if (--t == 0) return;
  }
}

void Uart1_SendString(const char *str) {
  while (*str != '\0') {
    Uart1_SendByte((uint8_t)(*str));
    str++;
  }
}

/* 从环形缓冲取一个字节：1 = 取到，0 = 空 */
static uint8_t Uart1_RxPop(uint8_t *out) {
  if (s_rx_rd == s_rx_wr) return 0;
  *out = s_rx_buf[s_rx_rd];
  s_rx_rd = (uint8_t)((s_rx_rd + 1) & (UART1_RX_SIZE - 1));
  return 1;
}

void Uart1_SendNumber(uint16_t num) {
  uint8_t buf[5];
  uint8_t i = 0;

  if (num == 0) {
    Uart1_SendByte((uint8_t)48);
    return;
  }
  while (num > 0) {
    buf[i++] = (uint8_t)((num % 10u) + 48u);
    num = (uint16_t)(num / 10u);
  }
  while (i > 0) {
    Uart1_SendByte(buf[--i]);
  }
}

/* 收一行：遇到 CR/LF 结束；timeout 个约-1ms 单位没有新字节也结束。
 * 有环形缓冲兜底，等待期间来多少字节都不会丢。 */
uint8_t Uart1_ReceiveString(uint8_t *buf, uint8_t max_len, uint16_t timeout) {
  uint8_t len = 0;
  uint8_t ch;
  uint16_t idle = 0;
  volatile uint16_t i;

  while (len < (uint8_t)(max_len - 1)) {
    if (Uart1_RxPop(&ch)) {
      if (ch == '\r' || ch == '\n') break;
      /* 有些串口助手把结束符当文本发：发的是 4 个字符 反斜杠 + r + 反斜杠 + n。
       * 收到最后一个 n 时，前 3 个已经在缓冲里了（11 0x5C 114 0x5C 110），
       * 把这三个退掉、自己也不存，就等价于一个真正的行结束符，免得必须改主机设置。
       * 用十进制字面量是刻意的：反斜杠字面量在这里容易写错。 */
      if (len >= 3 && ch == 110 &&                  /* 'n' */
          buf[len - 1] == 92 && buf[len - 2] == 114 && buf[len - 3] == 92) {
        len = (uint8_t)(len - 3);                   /* 退掉 反斜杠 r 反斜杠 */
        break;
      }
      buf[len++] = ch;
      idle = 0;
    } else if (timeout > 0) {
      if (++idle >= timeout) break;
      /* 计时单位 ≈1ms。数过汇编：这个 volatile 16 位循环每轮约 15 个机器周期
       * （CLR C / MOV / SUBB ×2 / JC / INC / MOV / JNZ / INC / JMP），
       * 22.1184MHz 1T 下每轮 ≈0.68us，1500 轮 ≈1ms。
       * 之前写 3000 时每单位实际 2ms、5000 时 3.4ms，timeout 就被放大成几百毫秒 ——
       * 现象就是「明明通了，但回包慢半拍」。 */
      for (i = 0; i < 1500; i++) {
        ;
      }
    }
  }

  buf[len] = '\0';

#if ARCHU_RX_ECHO_PROBE
  /* 整行回显探针：整行收完再整段打回，格式 RX<长度>:<内容>。
   * 出货前把 BuildCfg.h 里的 ARCHU_RX_ECHO_PROBE 改回 0。 */
  if (len > 0) {
    uint8_t k;
    Uart1_SendString("RX");
    Uart1_SendNumber((uint16_t)len);
    Uart1_SendString(":");
    for (k = 0; k < len; k++) Uart1_SendByte(buf[k]);
    Uart1_SendString("\r\n");
  }
#endif

  return len;
}

#if ARCHU_KEEP_UNUSED_API
/* 发送单字节的十六进制表示 */
void Uart1_SendHex(uint8_t byte) {
  const char code HEX[17] = "0123456789ABCDEF";
  Uart1_SendByte((uint8_t)HEX[(byte >> 4) & 0x0F]);
  Uart1_SendByte((uint8_t)HEX[byte & 0x0F]);
}

/* 发送缓冲区的十六进制表示 */
void Uart1_SendHexBuffer(uint8_t *buf, uint16_t len) {
  uint16_t i;
  for (i = 0; i < len; i++) {
    Uart1_SendHex(buf[i]);
    Uart1_SendByte((uint8_t)32);
  }
}

/* 阻塞接收单字节 */
uint8_t Uart1_ReceiveByte(void) {
  uint8_t ch;
  while (!Uart1_RxPop(&ch)) {
    ;
  }
  return ch;
}
#endif /* ARCHU_KEEP_UNUSED_API */
