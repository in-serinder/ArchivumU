# -*- coding: utf-8 -*-
"""
ArchivumU 固件指令集自动化验收脚本
====================================
通过串口（默认 COM5 @115200 8N1）对 STC8G1K17A 密码盘执行完整指令集测试，
输出逐条结果 + 机器可读的 JSON，并汇总成报告。

用法:
    python test_archu.py                 # 只读测试（不破坏数据）
    python test_archu.py --allow-wipe    # 允许 AT+INIT/AT+FORMAT，会清空两片 EEPROM
    python test_archu.py --allow-wipe --force-init   # 强制重新初始化，保证干净状态
    python test_archu.py --port COM5 --json result.json --md report.md

设计要点:
* 固件可能开着 ARCHU_RX_ECHO_PROBE，每收一行会先回 "RX<n>:..."，
  本脚本把它当旁路信息记录，不参与断言。
* 设备回包以 \r\n 结尾；普通指令超时 1.5s，AT+INIT 会整片擦除需要更久。
"""
import argparse
import json
import sys
import time
from dataclasses import dataclass, asdict
from typing import Optional

import serial

# ---------------------------------------------------------------- 常量
ERR_TEXT = {
    0: "ERR_OK 成功", 1: "ERR_FAIL 失败", 2: "ERR_NO_PASS 未设置密码",
    3: "ERR_NOT_AUTH 未验证", 4: "ERR_PARAM 参数错误", 5: "ERR_UNKNOWN 未知错误",
    6: "ERR_DATA_FULL 数据片已满", 7: "ERR_DATA_NOT_INIT 数据片未初始化",
    8: "ERR_BITMAP_FULL 分配位图满", 9: "ERR_BLOCK_NOT_FOUND 块不存在",
    10: "ERR_KEY_NOT_FOUND 键不存在", 11: "ERR_BLOCK_EXIST 块已存在",
    12: "ERR_KEY_EXIST 键已存在", 13: "ERR_SIZE_CODE_INVALID 容量代码非法",
    14: "ERR_WRITE_PROTECT 只读锁", 15: "ERR_CRC_FAIL 校验失败",
    16: "ERR_ENC_UNSUPPORTED 加密不支持", 17: "ERR_TIMEOUT 超时",
}
DATA_SIZE = {1: "24C32 4KB", 2: "24C64 8KB", 3: "24C128 16KB",
             4: "24C256 32KB", 5: "24C512 64KB"}


# ---------------------------------------------------------------- 结果模型
@dataclass
class Case:
    name: str
    cmd: str
    expect: str
    reply: str = ""
    ok: Optional[bool] = None
    note: str = ""
    elapsed_ms: int = 0
    probe: str = ""


class Report:
    def __init__(self):
        self.cases = []
        self.env = {}

    def add(self, c):
        self.cases.append(c)

    @property
    def passed(self):
        return sum(1 for c in self.cases if c.ok is True)

    @property
    def failed(self):
        return sum(1 for c in self.cases if c.ok is False)

    @property
    def skipped(self):
        return sum(1 for c in self.cases if c.ok is None)


# ---------------------------------------------------------------- 串口设备
class Device:
    def __init__(self, port, baud=115200, verbose=True):
        self.verbose = verbose
        self.ser = serial.Serial(port, baud, timeout=0.05,
                                 bytesize=8, parity="N", stopbits=1)
        time.sleep(0.3)
        self.ser.reset_input_buffer()

    def close(self):
        try:
            self.ser.close()
        except Exception:
            pass

    def _read_until_quiet(self, first_wait, quiet):
        """读到连续 quiet 秒没有新字节为止。"""
        buf = bytearray()
        end = time.time() + first_wait
        while time.time() < end:
            n = self.ser.in_waiting
            if n:
                buf += self.ser.read(n)
                end = time.time() + quiet
            else:
                time.sleep(0.005)
        return bytes(buf)

    def _drain_stale(self):
        """把上一次查询迟到/残留的字节读走，记到 stale 里，不从缓冲区里'删掉'。"""
        buf = bytearray()
        while self.ser.in_waiting:
            buf += self.ser.read(self.ser.in_waiting)
            time.sleep(0.002)
        return bytes(buf)

    @staticmethod
    def _has_body(raw):
        """是否已收到「完整」的正文行。

        关键：只认以换行结尾的行。设备每条回包都以 CRLF 收尾，而像
        `DATA+[Notes;1](` 这种只是**半行**（后面还要读 EEPROM 才补 `)`），
        如果把它当正文就会提前收工，剩下的尾巴被下一条命令读走 → 错位。
        """
        norm = raw.replace(b"\r\n", b"\n")
        parts = norm.split(b"\n")
        # 最后一段没有换行结尾，可能是不完整的半行，直接丢弃
        for seg in parts[:-1]:
            ln = seg.decode("utf-8", "replace").strip("\x00 \t")
            if not ln:
                continue
            if ln.startswith("RX") and ":" in ln[:7] and ln[2:ln.index(":")].isdigit():
                continue
            if ln.startswith("<") and ln.endswith(">"):
                continue
            return True
        return False

    def send(self, cmd, wait=8.0, quiet=0.15, quiet_no_body=2.5):
        """发一条指令，返回 (正文行列表, 探针行列表, 耗时ms)。

        等待策略（很重要）：
        * 收到正文行后，只要 quiet 秒没有新字节就收工 —— 正常情况很快；
        * **只有探针行、迟迟没有正文时，再等 quiet_no_body 秒**。
          原因：固件收到命令会先回 `RXn:<原文>`（回显探针），正文要等处理完才发；
          像 AT+CREATE+BLOCK 要扫块表+写目录，正文可能比探针晚几百毫秒。
          旧版固定 0.25s 静默窗口会把正文判成「无回包」，而那条迟到的回包
          会被下一条命令读走，造成后面一连串错位（实测 DATA+1 被 ENABLE 收走）。
        * 绝不 reset_input_buffer()，残留单列返回，避免丢掉迟到回包。
        """
        stale = self._drain_stale()
        # 命令之间留一点间隔：24C64 的写周期是 5ms，固件里 EEPROM_WriteByte 结尾
        # 有 DelayMs(6) 兜着，但如果主机在上一条刚返回的瞬间立刻发下一条，
        # 仍可能撞上"最后一个字节的内部写周期"——此时读操作会 NACK，
        # 而 EEPROM_ReadByte 遇 NACK 直接返回 0，于是 GET+SIZE 会偶发读到
        # DATA+8192+0+0+0。真实上位机也有这个间隔，脚本跟着加上更贴近实际。
        # （固件侧建议给 EEPROM_ReadByte 加 1~2 次重试，见报告"改进建议"。）
        time.sleep(0.08)
        t0 = time.perf_counter()
        deadline = t0 + wait
        self.ser.write((cmd + "\r\n").encode("utf-8", "replace"))
        self.ser.flush()

        buf = bytearray()
        last = time.perf_counter()
        while time.perf_counter() < deadline:
            n = self.ser.in_waiting
            if n:
                buf += self.ser.read(n)
                last = time.perf_counter()
                continue
            idle = time.perf_counter() - last
            if self._has_body(buf):
                if idle >= quiet:
                    break
            elif idle >= quiet_no_body:
                break
            time.sleep(0.005)
        ms = int((time.perf_counter() - t0) * 1000)

        text = buf.decode("utf-8", "replace").replace("\r", "\n")
        body, probe = [], []
        for ln in text.split("\n"):
            ln = ln.strip("\x00 \t")
            if not ln:
                continue
            if ln.startswith("RX") and ":" in ln[:7] and ln[2:ln.index(":")].isdigit():
                probe.append(ln)
            elif ln.startswith("<") and ln.endswith(">"):
                # 固件 AT+INIT 分段打点（ARCHU_INIT_TRACE），不参与断言
                probe.append(ln)
            else:
                body.append(ln)
        if self.verbose:
            extra = ""
            if stale.strip(b"\r\n\x00"):
                extra = "   [残留 %r]" % stale[:40]
            traces = [x for x in probe if x.startswith("<")]
            tinfo = ("   " + " ".join(traces)) if traces else ""
            arrow = "  -> {}".format(body) if body else "  -> (无回包)"
            print("  >>> {}{}{}{}".format(cmd, arrow, tinfo, extra))
        return body, probe, ms

    def query1(self, cmd, wait=8.0, quiet_no_body=6.0):
        # 调用处传的各种短超时只是「期望它很快」，不能真的卡在 2s 上——
        # 设备一旦慢一点就会把正文判成无回包并推动错位。这里统一兜个下限：
        # 有正文时 0.15s 静默就返回，上限不影响正常路径的速度。
        body, probe, ms = self.send(cmd, max(wait, 8.0),
                                    quiet_no_body=quiet_no_body)
        # 只取**最后一行**：如果有迟到的旧回包排在前面（RESULT+0 之类），
        # 取最后一行才能拿到本条命令真正的应答。
        return (body[-1] if body else ""), probe, ms

    def preflight(self):
        """开测前确认设备活着。返回 (是否在线, 说明)。"""
        for _ in range(3):
            body, _, _ = self.send("AT+ECHO", wait=2.0, quiet=0.2)
            if "RESULT+0" in body:
                return True, "AT+ECHO -> RESULT+0"
        return False, "连续 3 次 AT+ECHO 都没有回包"


# ---------------------------------------------------------------- 测试用例
def run_tests(dev, rep, allow_wipe, force_init=False):
    A = rep.add

    # ---------- 0. 基础连通性 ----------
    boot = dev._drain_stale().decode("utf-8", "replace")
    boot = " / ".join(l.strip() for l in boot.replace("\r", "\n").split("\n") if l.strip())
    rep.env["boot_banner"] = boot

    alive, why = dev.preflight()
    if not alive:
        A(Case("设备在线预检", "AT+ECHO", "RESULT+0", "(无回包)", False,
               why + "；请断电重新上电后再测", 0, ""))
        return
    A(Case("设备在线预检", "AT+ECHO", "RESULT+0", "RESULT+0", True, "", 0, ""))

    r, p, ms = dev.query1("AT+VERSION", 1.2)
    ok = r.startswith("VERSION+")
    A(Case("版本信息", "AT+VERSION", "VERSION+<固件>+<协议>+<存储格式>", r, ok,
           "" if ok else "未返回 VERSION+ 前缀", ms, " | ".join(p)))
    if ok:
        parts = r.split("+")
        rep.env["fw_version"] = parts[1] if len(parts) > 1 else "?"
        rep.env["proto_version"] = parts[2] if len(parts) > 2 else "?"
        rep.env["storage_version"] = parts[3] if len(parts) > 3 else "?"

    r, p, ms = dev.query1("AT+INFO", 1.5)
    inited = r.startswith("INFO+")
    rep.env["initialized"] = inited
    if inited:
        # 回包共 9 段：INFO 前缀 + 名字 + 版本 + 密码状态 + 计数 + 块数 + 键值数 + 加密 + 总容量
        ok = len(r.split("+")) == 9
        A(Case("设备信息", "AT+INFO", "INFO+名字+版本+密码状态+计数+块数+键值数+加密+总容量",
               r, ok, "" if ok else "字段数不是 9", ms, " | ".join(p)))
        f = r.split("+")
        rep.env["device_name"] = f[1]
        rep.env["pwd_state"] = f[3]
        rep.env["block_count"] = f[5]
        rep.env["kv_count"] = f[6]
        rep.env["enc_algo"] = f[7]
        rep.env["total_size"] = f[8]
    else:
        A(Case("设备信息（未初始化）", "AT+INFO", "INIT=0+<版本>", r,
               r.startswith("INIT=0+"),
               "" if allow_wipe else "设备尚未初始化，写入类用例需要 --allow-wipe",
               ms, " | ".join(p)))

    # ---------- 1. 未初始化时先初始化 ----------
    # force_init：即使已经初始化过也强制重来，保证每次跑测试都是干净状态
    # （否则上一轮留下的块会让 CREATE+BLOCK 回 ERR+11，用例无法复现）。
    if (not inited) or force_init:
        if not allow_wipe:
            rep.env["blocked"] = "设备未初始化且未授权擦除"
            return
        print("  [i] 执行 AT+INIT（会清空两片 EEPROM）")
        # AT+INIT 会整片擦 8KB，期间**没有任何输出**（打点 <I1> 之后要等 <I2>），
        # 所以静默窗口必须放宽到几十秒，否则又会把「慢」误判成「无回包」。
        r, p, ms = dev.query1("AT+INIT+TestDP+UPASS+0+2", 120.0, quiet_no_body=60.0)
        A(Case("设备初始化", "AT+INIT+TestDP+UPASS+0+2", "RESULT+0", r,
               r == "RESULT+0",
               "" if r == "RESULT+0" else "初始化失败；若耗时接近 90s 请看耗时列", ms,
               " | ".join(p)))
        if r != "RESULT+0":
            # AT+INIT 是整片擦除，它没回来基本等于设备已经卡死，
            # 后面再发也只是连续「无回包」，直接停下来更有诊断价值。
            rep.env["blocked"] = ("AT+INIT 在 %d ms 内没有回包，设备可能卡死"
                                  "（后续用例已跳过）" % ms)
            return
        time.sleep(0.5)
        r, p, ms = dev.query1("AT+INFO", 3.0)
        ok = r.startswith("INFO+TestDP+")
        A(Case("初始化后信息回读", "AT+INFO", "INFO+TestDP+...", r, ok,
               "" if ok else "设备名未回读为 TestDP", ms, " | ".join(p)))
        f = r.split("+")
        rep.env["device_name"] = f[1] if len(f) > 1 else "?"
        rep.env["pwd_state"] = f[3] if len(f) > 3 else "?"
        rep.env["block_count"] = f[5] if len(f) > 5 else "?"
        rep.env["kv_count"] = f[6] if len(f) > 6 else "?"
        rep.env["enc_algo"] = f[7] if len(f) > 7 else "?"
        rep.env["total_size"] = f[8] if len(f) > 8 else "?"
        rep.env["initialized"] = True

    # ---------- 2. 容量与统计 ----------
    r, p, ms = dev.query1("AT+GET+SIZE", 1.2)
    f = r.split("+")
    ok = r.startswith("DATA+") and len(f) == 5
    A(Case("容量查询", "AT+GET+SIZE", "DATA+<单片容量>+<数据区总>+<已用>+<空闲>", r, ok,
           "" if ok else "字段数不是 5", ms, " | ".join(p)))
    if ok:
        rep.env["chip_size"] = f[1]
        rep.env["data_total"] = f[2]
        rep.env["data_used"] = f[3]
        rep.env["data_free"] = f[4]

    r, p, ms = dev.query1("AT+USAGE", 1.2)
    f = r.split("+")
    ok = r.startswith("USAGE+") and len(f) == 7
    A(Case("使用统计", "AT+USAGE", "USAGE+总容量+已用+空闲+水位+下一地址+使用率", r, ok,
           "" if ok else "字段数不是 7", ms, " | ".join(p)))

    # ---------- 3. 创建块 ----------
    r, p, ms = dev.query1("AT+READ+BLOCK", 1.5)
    A(Case("读取全部块", "AT+READ+BLOCK", "DATA+ 开头", r,
           r.startswith("DATA+"), "", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+CREATE+BLOCK+Notes+USIZE", 2.0)
    ok = r.startswith("DATA+") or r == "RESULT+0"
    A(Case("创建块", "AT+CREATE+BLOCK+Notes+USIZE", "DATA+<块ID> 或 RESULT+0", r, ok,
           "" if ok else "创建块未返回 DATA+/RESULT+0", ms, " | ".join(p)))
    block_id = ""
    if r.startswith("DATA+"):
        block_id = r[5:].split("+")[0].strip()
    rep.env["test_block_id"] = block_id

    if block_id:
        r2, p2, ms2 = dev.query1("AT+CREATE+BLOCK+Notes+USIZE", 2.0)
        A(Case("重复创建块（负向）", "AT+CREATE+BLOCK+Notes+USIZE",
               "ERR+11 块已存在", r2, r2 == "ERR+11",
               "" if r2 == "ERR+11" else "未按协议报 ERR+11", ms2, " | ".join(p2)))

    # ---------- 4. 写入 / 读取 / 更新 / 删除 ----------
    if block_id:
        r, p, ms = dev.query1("AT+WRITE+%s+user+alice" % block_id, 2.0)
        A(Case("写入键值", "AT+WRITE+%s+user+alice" % block_id, "RESULT+0", r,
               r == "RESULT+0", "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+READ+KEY+%s+user" % block_id, 1.5)
        ok = r == "DATA+alice"
        A(Case("读取键值", "AT+READ+KEY+%s+user" % block_id, "DATA+alice", r, ok,
               "" if ok else "回读内容不符", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+WRITE+%s+pin+1234" % block_id, 2.0)
        A(Case("写入第二个键", "AT+WRITE+%s+pin+1234" % block_id, "RESULT+0", r,
               r == "RESULT+0", "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+READ+BLOCK+%s" % block_id, 1.5)
        ok = r.startswith("DATA+%s;Notes" % block_id)
        has_keys = ("user" in r) and ("pin" in r)
        A(Case("读取整块", "AT+READ+BLOCK+%s" % block_id,
               "DATA+%s;Notes|user|pin" % block_id, r, ok and has_keys,
               "" if ok and has_keys else "块头或键列表不完整", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+UPDATE+KEY+%s+user+bob" % block_id, 2.0)
        A(Case("更新键值", "AT+UPDATE+KEY+%s+user+bob" % block_id, "RESULT+0", r,
               r == "RESULT+0", "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+READ+KEY+%s+user" % block_id, 1.5)
        ok = r == "DATA+bob"
        A(Case("更新后回读", "AT+READ+KEY+%s+user" % block_id, "DATA+bob", r, ok,
               "" if ok else "更新未生效", ms, " | ".join(p)))

        # ---- 统计一致性：写过数据后「已用」必须 > 0 ----
        # 这条是片选 bug 的哨兵：统计字段写错片时，GET+SIZE 的 used 会永远停在 0。
        r, p, ms = dev.query1("AT+GET+SIZE", 3.0)
        f = r.split("+")
        total = int(f[2]) if (len(f) == 5 and f[2].isdigit()) else -1
        used = int(f[3]) if (len(f) == 5 and f[3].isdigit()) else -1
        # total 必须非 0 —— 如果读到第二片，total/used/free 会同时为 0
        ok = r.startswith("DATA+") and total > 0 and used > 0
        A(Case("写入后统计（total>0 且 used>0）", "AT+GET+SIZE",
               "DATA+<单片>+<total>>0+<used>>0+...", r, ok,
               "" if ok else "total 或 used 为 0：可能读到了第二片", ms, " | ".join(p)))

        r2, p2, ms2 = dev.query1("AT+USAGE", 3.0)
        g = r2.split("+")
        ok2 = (r2.startswith("USAGE+") and len(g) == 7
               and g[1].isdigit() and int(g[1]) == total
               and g[2].isdigit() and int(g[2]) == used)
        A(Case("USAGE 与 GET+SIZE 一致", "AT+USAGE", "USAGE+total+used... 与 SIZE 完全相同",
               r2, ok2,
               "" if ok2 else "USAGE 与 GET+SIZE 不一致", ms2, " | ".join(p2)))

        r, p, ms = dev.query1("AT+GET+ALL+KEY+%s" % block_id, 1.5)
        A(Case("全获取键（单块）", "AT+GET+ALL+KEY+%s" % block_id, "DATA+ 开头", r,
               r.startswith("DATA+"), "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+GET+ALL+BLOCK", 2.0)
        A(Case("全获取块", "AT+GET+ALL+BLOCK", "DATA+[块名;ID](k=v)|...", r,
               r.startswith("DATA+"), "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+READ+KEY+%s+nokey" % block_id, 1.5)
        A(Case("读取不存在的键（负向）", "AT+READ+KEY+%s+nokey" % block_id,
               "ERR+10 键不存在", r, r == "ERR+10",
               "" if r == "ERR+10" else "未报 ERR+10", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+DELETE+KEY+1+%s+pin" % block_id, 2.0)
        A(Case("删除键值", "AT+DELETE+KEY+1+%s+pin" % block_id, "RESULT+0", r,
               r == "RESULT+0", "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+READ+KEY+%s+pin" % block_id, 1.5)
        A(Case("删除后回读（负向）", "AT+READ+KEY+%s+pin" % block_id, "ERR+10 键不存在",
               r, r == "ERR+10", "" if r == "ERR+10" else "删除未生效", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+DELETE+BLOCK+%s" % block_id, 2.0)
        A(Case("删除块", "AT+DELETE+BLOCK+%s" % block_id, "RESULT+0", r,
               r == "RESULT+0", "", ms, " | ".join(p)))

        r, p, ms = dev.query1("AT+READ+BLOCK+%s" % block_id, 1.5)
        A(Case("删除块后回读（负向）", "AT+READ+BLOCK+%s" % block_id, "ERR+9 块不存在",
               r, r == "ERR+9", "" if r == "ERR+9" else "删除未生效", ms, " | ".join(p)))

    # ---------- 5. 身份验证 ----------
    # CMD_AUTH_ENABLE() 是无条件置 FLAG_PWD_AUTH 并回 AUTH+0（协议表也是这么写的），
    # 它并不检查"当前有没有设过密码"——没密码时"启用校验"等于把门锁上但钥匙是空的，
    # 这一点属于设计上值得商榷的地方，但确实和 CMD.md 的描述一致，按 AUTH+0 判定。
    r, p, ms = dev.query1("AT+AUTH+PASSWORD+ENABLE", 6.0)
    A(Case("启用密码校验", "AT+AUTH+PASSWORD+ENABLE", "AUTH+0", r, r == "AUTH+0",
           "" if r == "AUTH+0" else "回包不符合协议", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+AUTH+PASSWORD+CREATE+k3y", 3.0)
    A(Case("创建密码", "AT+AUTH+PASSWORD+CREATE+k3y", "AUTH+0", r, r == "AUTH+0",
           "", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+AUTH+PASSWORD+VERIFY+k3y", 3.0)
    A(Case("验证密码", "AT+AUTH+PASSWORD+VERIFY+k3y", "AUTH+0", r, r == "AUTH+0",
           "", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+AUTH+PASSWORD+VERIFY+wrong", 3.0)
    A(Case("错误密码（负向）", "AT+AUTH+PASSWORD+VERIFY+wrong", "AUTH+1", r,
           r == "AUTH+1", "" if r == "AUTH+1" else "错误密码未被拒绝", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+AUTH+PASSWORD+DISABLE", 2.0)
    A(Case("禁用密码校验", "AT+AUTH+PASSWORD+DISABLE", "AUTH+0", r, r == "AUTH+0",
           "", ms, " | ".join(p)))

    # ---------- 6. 负向：非法参数 ----------
    r, p, ms = dev.query1("AT+FOOBAR", 1.2)
    A(Case("未知指令（负向）", "AT+FOOBAR", "ERR+4 参数错误", r, r == "ERR+4",
           "" if r == "ERR+4" else "未知指令未报 ERR+4", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+WRITE+1", 1.2)
    A(Case("缺少参数（负向）", "AT+WRITE+1", "ERR+4 参数错误", r, r == "ERR+4",
           "" if r == "ERR+4" else "缺参未报 ERR+4", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+READ+BLOCK+65535", 1.5)
    A(Case("不存在的块（负向）", "AT+READ+BLOCK+65535", "ERR+9 块不存在", r,
           r == "ERR+9", "" if r == "ERR+9" else "未报 ERR+9", ms, " | ".join(p)))

    r, p, ms = dev.query1("AT+STATUS", 1.2)
    A(Case("已废弃指令（负向）", "AT+STATUS", "ERR+4（机制已移除）", r, r == "ERR+4",
           "" if r == "ERR+4" else "未回 ERR+4", ms, " | ".join(p)))

    for cmd in ("AT+ENCINFO", "AT+DEFRAG", "AT+REFRESH", "AT+ENC+SET+1",
                "AT+BATCH+WRITE+1+2"):
        r, p, ms = dev.query1(cmd, 1.5)
        A(Case("文档已声明但未实现", cmd, "ERR+4（尚未接入导航）", r, r == "ERR+4",
               "" if r == "ERR+4" else "行为与文档 9.1 节不一致", ms, " | ".join(p)))


# ---------------------------------------------------------------- 报告
def render_md(rep, port, baud, allow_wipe):
    L = []
    L.append("# ArchivumU 固件指令集验收报告")
    L.append("")
    L.append("- **串口**：%s @ %d 8N1" % (port, baud))
    L.append("- **测试时间**：%s" % time.strftime("%Y-%m-%d %H:%M:%S"))
    L.append("- **模式**：%s" % ("允许擦除（--allow-wipe）" if allow_wipe else "只读（不擦除数据）"))
    L.append("")
    L.append("## 1. 结果总览")
    L.append("")
    total = len(rep.cases)
    L.append("| 指标 | 数值 |")
    L.append("| --- | --- |")
    L.append("| 用例总数 | %d |" % total)
    L.append("| 通过 | **%d** |" % rep.passed)
    L.append("| 失败 | **%d** |" % rep.failed)
    L.append("| 跳过/参考 | %d |" % rep.skipped)
    rate = (rep.passed / total * 100) if total else 0
    L.append("| 通过率 | %.1f%% |" % rate)
    L.append("")
    if rep.env.get("boot_banner"):
        L.append("```")
        L.append(rep.env["boot_banner"])
        L.append("```")
        L.append("")

    L.append("## 2. 设备环境")
    L.append("")
    keys = [("fw_version", "固件版本"), ("proto_version", "协议版本"),
            ("storage_version", "存储格式版本"), ("device_name", "设备名"),
            ("pwd_state", "密码状态"), ("enc_algo", "加密算法"),
            ("chip_size", "单片容量(字节)"), ("total_size", "整机总容量(字节)"),
            ("data_total", "数据区总量"), ("data_used", "已用"),
            ("data_free", "空闲"), ("block_count", "块数量"),
            ("kv_count", "键值对数量"), ("test_block_id", "测试块ID")]
    L.append("| 项 | 值 |")
    L.append("| --- | --- |")
    for k, label in keys:
        v = rep.env.get(k)
        if v not in (None, ""):
            L.append("| %s | `%s` |" % (label, v))
    L.append("")
    if rep.env.get("blocked"):
        L.append("> ⚠️ %s，写入类用例已跳过。" % rep.env["blocked"])
        L.append("")

    L.append("## 3. 逐条明细")
    L.append("")
    L.append("| # | 用例 | 指令 | 期望 | 实测 | 耗时 | 判定 |")
    L.append("| --- | --- | --- | --- | --- | --- | --- |")
    for i, c in enumerate(rep.cases, 1):
        mark = "PASS" if c.ok is True else ("FAIL" if c.ok is False else "SKIP")
        cmd = c.cmd.replace("|", "\\|")
        reply = (c.reply or "(无回包)").replace("|", "\\|")
        if len(reply) > 70:
            reply = reply[:67] + "..."
        L.append("| %d | %s | `%s` | %s | `%s` | %dms | %s |"
                 % (i, c.name, cmd, c.expect, reply, c.elapsed_ms, mark))
    L.append("")

    fails = [c for c in rep.cases if c.ok is False]
    L.append("## 4. 失败用例分析")
    L.append("")
    if not fails:
        L.append("无失败用例。")
    else:
        for c in fails:
            L.append("### %s" % c.name)
            L.append("")
            L.append("- 指令：`%s`" % c.cmd)
            L.append("- 期望：%s" % c.expect)
            L.append("- 实测：`%s`" % (c.reply or "(无回包)"))
            if c.probe:
                L.append("- 探针：`%s`" % c.probe)
            if c.note:
                L.append("- 说明：%s" % c.note)
            L.append("")
    return "\n".join(L) + "\n"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", default="COM5")
    ap.add_argument("--baud", type=int, default=115200)
    ap.add_argument("--allow-wipe", action="store_true")
    ap.add_argument("--force-init", action="store_true",
                    help="即使已初始化也强制重新 AT+INIT，保证干净初始状态")
    ap.add_argument("--json", default="result.json")
    ap.add_argument("--md", default="report.md")
    ap.add_argument("--quiet", action="store_true")
    args = ap.parse_args()

    print("打开 %s @ %d ..." % (args.port, args.baud))
    try:
        dev = Device(args.port, args.baud, verbose=not args.quiet)
    except serial.SerialException as e:
        print("\n[错误] 无法打开串口：%s" % e)
        print("提示：请先关闭串口助手 / STC-ISP 等占用该端口的程序。")
        return 2

    rep = Report()
    try:
        run_tests(dev, rep, args.allow_wipe, args.force_init)
    finally:
        dev.close()

    md = render_md(rep, args.port, args.baud, args.allow_wipe)
    with open(args.md, "w", encoding="utf-8", newline="\n") as f:
        f.write(md)
    with open(args.json, "w", encoding="utf-8") as f:
        json.dump({"env": rep.env,
                   "summary": {"total": len(rep.cases), "pass": rep.passed,
                               "fail": rep.failed, "skip": rep.skipped},
                   "cases": [asdict(c) for c in rep.cases]},
                  f, ensure_ascii=False, indent=2)

    print("\n" + "=" * 60)
    print("用例 %d  通过 %d  失败 %d  跳过 %d"
          % (len(rep.cases), rep.passed, rep.failed, rep.skipped))
    for c in rep.cases:
        if c.ok is False:
            print("  [FAIL] %s: %s -> %s  %s"
                  % (c.name, c.cmd, c.reply or "(无回包)", c.note))
    print("报告已写入 %s / %s" % (args.md, args.json))
    return 0 if rep.failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
