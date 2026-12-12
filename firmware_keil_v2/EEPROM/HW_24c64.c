#include "HW_24c64.h"
#include "BuildCfg.h"

/* 软件延时：1ms 一档 @22.1184MHz 1T。
 * 原来写 5000 轮，但数汇编每轮约 15 个机器周期（≈0.68us），5000 轮 ≈3.4ms ——
 * 也就是 DelayMs(5) 实际是 17ms。整片写 8KB 时 256 次页写 × 17ms ≈ 4.4 秒，
 * 白白把 AT+INIT 拖慢三倍。改成 1500 轮 ≈ 1ms。 */
void DelayMs(uint16_t ms)
{
    uint16_t i;
    volatile uint16_t j;
    for (i = 0; i < ms; i++) {
        for (j = 0; j < 1500; j++);
    }
}


/* 注意：这两个变量**故意不给初值**。
 * 它们落在 pdata 区，而 pdata 的初值是由 C51 启动代码 ?C_INIT 用 MOVX @Ri 写入的；
 * 如果哪天 STARTUP.A51 的 PPAGEENABLE 又被改回 0，这些初值会静默丢失
 * （EEPROM_ADDR 变成 0，整条 I2C 总线全 NACK）。所以改为在 I2C_Init() 里显式赋值，
 * 不依赖初始化表。 */
uint8_t EEPROM_ADDR;          /* 24C64 写地址: #0=0xA0, #1=0xA2，由 I2C_Init 赋值 */
uint8_t I2C_Err;              /* 0=OK, 1=DevAddrNACK 2=AddrHiNACK 3=AddrLoNACK 4=DataNACK 5=ReadAddrNACK */

/* STC8G 硬件I2C寄存器要点:
   - I2CCFG (FE80H):  BIT7=ENI2C  BIT6=MSSL  [5:0]=MSSPEED
   - I2CMSST(FE82H):  BIT6=MSIF   BIT1=MSACKI BIT0=MSACKO
   - I2CMSCR(FE83H):  CMD=1 START, 2 SEND, 3 RECVACK, 4 RECV, 5 ACK, 6 STOP
   - P_SW2 (0BAH):    BIT7=EAXFR  BIT5:4=I2C_S 引脚组选择

   两个老坑：
   1) 原来写 I2CCFG = 0xE0 | MSSPEED，而 bit5 本身就属于 MSSPEED[5]，
      于是 MSSPEED 从 25 变成了 57（速度只有预期的一半）。这里显式写 57，
      让寄存器值和注释一致：22.1184M/2/(57*2+4) ≈ 93.7kHz（24C64 上限 400kHz，保守取值）。
      想跑 205kHz 就把 I2C_MSSPEED 改成 25。
   2) 从来没设过 P_SW2 的 bit5:4（I2C_S 引脚组），一直吃复位默认值。
      8PIN 封装上 P1/P2/P7 根本没有引出，只有 P3.2/P3.3 能当 I2C，
      所以 I2C_Init() 会把 0~3 四组逐个探测一遍，谁的器件有应答就用谁，
      结果记在 I2C_Sel 里由上电自检打印出来。
*/

/* f_SCL = 22.1184MHz / 2 / (MSSPEED*2 + 4)
 *   57 -> 93.7 kHz（原来，太保守）
 *   25 -> 205  kHz
 *   20 -> 251  kHz   <- 现在用这档，24C64 在 2.7~5.5V 下都支持 400kHz
 *   12 -> 395  kHz（再快需确认板子电压与总线电容）
 * 参考工程 51_Capsa 用的就是 20/12 档，这也是它比我们快 2.7 倍的原因之一。 */
#define I2C_MSSPEED  20        /* ≈251kHz */

uint8_t I2C_Sel   = 0;         /* 实测可用的 P_SW2.I2C_S 取值(0~3)，I2C_Init 里扫描得出 */
uint8_t I2C_Found = 0;         /* 1 = 四组里有器件应答过；0 = 全都没应答（片子没焊/没供电） */

/* 等 MSIF 置位。必须带超时：
 * 如果 I2C 外设没使能、或 SCL/SDA 被从机拉死，MSIF 永远不会置位，
 * 原来的 while (!(I2CMSST & 0x40)); 会把整个单片机钉死在这里，
 * 现象就是「上电后完全没反应、发什么指令都不回」。*/
static void I2C_Wait(void)
{
    uint16_t t = 5000;                 /* ≈2ms @22.1184MHz，正常一次字节 <100us */
    while (!(I2CMSST & 0x40)) {
        if (--t == 0) { I2C_Err = 6; return; }   /* 6 = I2C 总线超时/外设无响应 */
    }
    I2CMSST &= ~0x40;                  /* MSIF 软件清零 */
}

/* 只探测 ACK、不读写数据：START + 器件写地址 + 收 ACK + STOP
 * 返回 1 = 有器件应答。用来判断当前 I2C_S 引脚组是否接对了。 */
static uint8_t I2C_AckProbe(void)
{
    uint8_t nack;
    I2C_Start();
    I2C_SendByte(0xA0);                /* 24C64 第一片写地址 */
    nack = (uint8_t)I2C_WaitAck();     /* 1 = NACK */
    I2C_Stop();
    return (uint8_t)(nack ? 0 : 1);
}

/* I2C主机初始化:
   - P3.2=SCL P3.3=SDA (准双向口)
   - P5.4/P5.5=WP#0/WP#1 (推挽输出, 拉低=允许写)
   - P_SW2.EAXFR=1 开放扩展SFR访问；I2C_S 四组自动探测
*/
void I2C_Init(void)
{
    uint8_t sel, found = 0;

    EEPROM_ADDR = 0xA0;                /* 默认第一片（0x50 元数据片） */
    I2C_Err     = 0;
    P3M1 &= ~0x0C;   P3M0 &= ~0x0C;   /* P3.2/P3.3: 准双向 */
    P5M1 &= ~0x30;   P5M0 |=  0x30;   /* P5.4/P5.5 (WP): 推挽输出 */
    IC0_WP = 0;                        /* WP 低 = 解除 24C64 写保护 */
    IC1_WP = 0;

    for (sel = 0; sel < 4; sel++) {
        P_SW2  = (uint8_t)((P_SW2 & 0xCF) | 0x80 | (uint8_t)(sel << 4));
        I2CCFG = 0xC0 | I2C_MSSPEED;   /* ENI2C=1 MSSL=1(主机) + MSSPEED */
        I2CMSST = 0x00;
        I2C_Stop();                    /* 先发一个 STOP，把从机从上次被打断的事务里放出来 */
        if (I2C_AckProbe() || I2C_AckProbe()) { found = 1; break; }
    }

    I2C_Found = found;
    I2C_Sel = found ? sel : 0;         /* 一个都没应答时回落到 0，便于自检输出定位 */
    P_SW2  = (uint8_t)((P_SW2 & 0xCF) | 0x80 | (uint8_t)(I2C_Sel << 4));
    I2CCFG = 0xC0 | I2C_MSSPEED;
    I2CMSST = 0x00;
    I2C_Err = 0;
}
void I2C_Start(void)  { I2CMSCR = 0x01; I2C_Wait(); }   // CMD1: START
void I2C_Stop(void)   { I2CMSCR = 0x06; I2C_Wait(); }   // CMD6: STOP
void I2C_SendByte(uint8_t byte) { I2CTXD = byte; I2CMSCR = 0x02; I2C_Wait(); }   // CMD2: SEND
uint8_t I2C_ReceiveByte(void)   { I2CMSCR = 0x04; I2C_Wait(); return I2CRXD; }        // CMD4: RECV

bit I2C_WaitAck(void)
{
    I2CMSCR = 0x03; I2C_Wait();                        // CMD3: 接收ACK
    return (I2CMSST & 0x02) ? 1 : 0;                   // MSACKI=BIT1
}

void I2C_SendAck(bit ack)
{
    I2CMSST = ack ? 0x01 : 0x00;                       // MSACKO=BIT0
    I2CMSCR = 0x05; I2C_Wait();                        // CMD5: 发送ACK
}

/* 前置声明：下列读写函数都要用它拼器件地址 */
static uint8_t ee_dev(uint32_t addr);

void EEPROM_WriteByte(uint32_t addr, uint8_t dat)
{
    uint8_t dev = ee_dev(addr);
    I2C_Err = 0;
    I2C_Start();
    I2C_SendByte(dev);                       if (I2C_WaitAck()) { I2C_Err = 1; I2C_Stop(); return; }
    I2C_SendByte((uint8_t)(addr >> 8));      if (I2C_WaitAck()) { I2C_Err = 2; I2C_Stop(); return; }
    I2C_SendByte((uint8_t)(addr & 0xFF));    if (I2C_WaitAck()) { I2C_Err = 3; I2C_Stop(); return; }
    I2C_SendByte(dat);                       if (I2C_WaitAck()) { I2C_Err = 4; I2C_Stop(); return; }
    I2C_Stop();
    DelayMs(6);  /* tWR 最大 5ms，留 1ms 余量 */
}

/* ------------------------------------------------------------
 * 顺序读：一次事务读完 len 个字节（24C64 地址自增）
 * ------------------------------------------------------------
 * ★ 这是整个系统最要紧的性能点。原来的 EEPROM_ReadByte() 每读 1 个字节都要
 *   重发 START + 器件地址 + 2 字节地址 + repeated START + STOP：
 *       单字节开销 = 5 字节 × 9 bit = 45 bit
 *   顺序读 n 字节摊销后只有
 *       (4 + n) × 9 bit / n ≈ 11~12 bit/字节
 *   → 读 13 字节的键索引项，从 585 bit 降到 153 bit（3.8 倍）。
 *   再叠加速率提升（MSSPEED 57→20，93.7k→251kHz，2.7 倍），
 *   合计约 10 倍 —— 这就是「同型号芯片、别人快我们慢」的全部原因。
 * 返回 1 成功；0 失败（I2C_Err 记录出错环节）。
 * ------------------------------------------------------------ */
uint8_t EEPROM_ReadBytes(uint32_t addr, uint8_t *buf, uint8_t len)
{
    uint8_t i, dev;

    if (len == 0) return 1;
    dev = ee_dev(addr);

    I2C_Err = 0;
    I2C_Start();
    I2C_SendByte(dev);                       if (I2C_WaitAck()) { I2C_Err = 1; I2C_Stop(); return 0; }
    I2C_SendByte((uint8_t)(addr >> 8));      if (I2C_WaitAck()) { I2C_Err = 2; I2C_Stop(); return 0; }
    I2C_SendByte((uint8_t)(addr & 0xFF));    if (I2C_WaitAck()) { I2C_Err = 3; I2C_Stop(); return 0; }

    I2C_Start();                             /* repeated START，转入读模式 */
    I2C_SendByte((uint8_t)(dev | 0x01));
    if (I2C_WaitAck()) { I2C_Err = 5; I2C_Stop(); return 0; }

    for (i = 0; i < len; i++) {
        buf[i] = I2C_ReceiveByte();
        I2C_SendAck((bit)(i == (uint8_t)(len - 1)));   /* 末字节 NACK，其余 ACK */
    }
    I2C_Stop();
    return 1;
}

uint8_t EEPROM_ReadByte(uint32_t addr)
{
    uint8_t dat = 0;
    EEPROM_ReadBytes(addr, &dat, 1);
    return dat;
}

/* ---------------- 型号相关的运行时状态 ---------------- */
uint16_t EEPROM_PageSize = EEPROM_PAGE_SIZE;
static uint8_t EEPROM_Big1 = 0;    /* 1 = 0x51 片是 24C1024（A16 走器件地址 bit1） */
static uint8_t EEPROM_A16  = 0;    /* 当前访问的片是否使用 A16 */

/* 拼出本次事务的器件地址：
 *   普通片  → EEPROM_ADDR（0xA0 / 0xA2）
 *   24C1024 → 基址 0xA4，A16 放 bit1（0xA4 / 0xA6）
 * 只有 EEPROM_A16 为 1 时才叠加，避免普通片上把 0xA0 误变成 0xA2（那是第二片）。 */
static uint8_t ee_dev(uint32_t addr)
{
    uint8_t d = EEPROM_ADDR;
    if (EEPROM_A16) d |= (uint8_t)(((addr >> 16) & 0x01) << 1);
    return d;
}

void EEPROM_Config(uint8_t chip1_code)
{
    EEPROM_Big1 = (uint8_t)(chip1_code == 6 ? 1 : 0);
    switch (chip1_code) {
        case 6:  EEPROM_PageSize = 256; break;   /* 24C1024 */
        case 5:  EEPROM_PageSize = 128; break;   /* 24C512  */
        case 4:
        case 3:  EEPROM_PageSize = 64;  break;   /* 24C256 / 24C128 */
        default: EEPROM_PageSize = 32;  break;   /* 24C32 / 24C64  */
    }
    EEPROM_SetAddress(0x50);
}

void EEPROM_SetAddress(uint16_t dev)
{
    if (dev == 0x51) {
        EEPROM_A16  = EEPROM_Big1;
        EEPROM_ADDR = EEPROM_Big1 ? 0xA4 : 0xA2;   /* 24C1024 的 A0/A1 被 P0 占用，基址必须 0xA4 */
    } else {
        EEPROM_A16  = 0;
        EEPROM_ADDR = 0xA0;
    }
}

/* 页写：一次事务写完 n 个相同字节（24C64 页大小 32B，不能跨页）
 * 写的是同一个字节，所以不需要 RAM 缓冲。返回 1 成功。 */
static uint8_t I2C_WritePage(uint32_t addr, uint8_t byte, uint16_t n)
{
    uint8_t dev = ee_dev(addr);
    I2C_Err = 0;
    I2C_Start();
    I2C_SendByte(dev);                       if (I2C_WaitAck()) { I2C_Err = 1; I2C_Stop(); return 0; }
    I2C_SendByte((uint8_t)(addr >> 8));      if (I2C_WaitAck()) { I2C_Err = 2; I2C_Stop(); return 0; }
    I2C_SendByte((uint8_t)(addr & 0xFF));    if (I2C_WaitAck()) { I2C_Err = 3; I2C_Stop(); return 0; }
    while (n--) {
        I2C_SendByte(byte);
        if (I2C_WaitAck()) { I2C_Err = 4; I2C_Stop(); return 0; }
    }
    I2C_Stop();
    return 1;
}

/* 从 addr 起连续写 size 个相同字节（按运行期页大小分块，不跨页）。
 * ★ 24C1024 是 128KB：按 32B 页写要 4096 次写周期 ≈ 24 秒，
 *   按 256B 页写只要 512 次 ≈ 3 秒。页大小必须跟着型号走。 */
void EEPROM_Fill(uint32_t addr, uint32_t size, uint8_t byte)
{
    uint32_t done = 0;
    uint16_t chunk, page = EEPROM_PageSize;

    while (done < size) {
        chunk = (uint16_t)(page - (uint16_t)(addr & (uint16_t)(page - 1)));
        if (chunk > 0 && (size - done) < (uint32_t)chunk)
            chunk = (uint16_t)(size - done);

        if (!I2C_WritePage(addr, byte, chunk)) return;   /* 器件 NACK 就不要再硬写 */
        addr += chunk;
        done += chunk;
        DelayMs(6);
    }
}

#if ARCHU_KEEP_UNUSED_API
/* 从addr起始向EEPROM连续地址写入字符串(含结尾'\0') */
void EEPROM_WriteString(uint32_t addr, uint8_t *str)
{
    while (*str)
    {
        EEPROM_WriteByte(addr++, *str++);
    }
    EEPROM_WriteByte(addr, 0x00);   // 写结束符，便于ReadString判断终止
}

/* 从addr起始读取字符串到buf，最多写入maxLen-1个字符，返回实际字符数(不含'\0') */
uint8_t EEPROM_ReadString(uint32_t addr, uint8_t *buf, uint8_t maxLen)
{
    uint8_t len = 0;
    uint8_t dat;

    if (maxLen == 0) return 0;

    while (len < (maxLen - 1))
    {
        dat = EEPROM_ReadByte(addr++);
        buf[len++] = dat;
        if (dat == 0x00) break;   // 遇到结束符停止
    }
        buf[len] = 0x00;              // 确保buf始终以'\0'结尾
    return len;
}
#endif /* ARCHU_KEEP_UNUSED_API */

/* V2 不再需要整片清零函数（INIT 会按芯片容量自行填充） */
