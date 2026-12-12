"""在主机上复刻固件的数据区分配逻辑，验证"删除→复用"不会覆盖活记录。

对应 firmware_keil_v2/st2.c 里的 rec_len_at / rec_pad / rec_fill / alloc_scan / St_AllocRec / St_DelRec。
"""
import random

DATA_HEAD = 16
REC_HDR_PLAIN = 10
REC_HDR_ENC = 38
REC_TAIL = 2
PAD_MIN = REC_HDR_PLAIN + REC_TAIL
PAD_MAX = 252
RF_VALID = 0x01
RF_ENC = 0x02
MAGIC = 0xA5

U32 = 0xFFFFFFFF


class Chip:
    def __init__(self, total=8192):
        self.total = total
        self.mem = bytearray(total)
        self.hwm = DATA_HEAD
        self.next = DATA_HEAD

    # --- 记录头 ---
    def put(self, a, b):
        self.mem[a] = b

    def rec_len_at(self, a):
        if a + REC_HDR_PLAIN > self.total:
            return 0
        if self.mem[a] != MAGIC:
            return 0
        flags = self.mem[a + 1]
        klen = self.mem[a + 2]
        vlen = self.mem[a + 3]
        hdr = REC_HDR_ENC if flags & RF_ENC else REC_HDR_PLAIN
        return hdr + klen + vlen + REC_TAIL

    def rec_len_of(self, addr):
        """活记录的长度（模拟从索引取 klen/vlen），用于删除前的定位。"""
        return self.rec_len_at(addr)

    def rec_pad(self, a, sz):
        for i in range(REC_HDR_PLAIN):
            self.mem[a + i] = 0
        self.mem[a] = MAGIC
        self.mem[a + 3] = sz - PAD_MIN

    def rec_fill(self, a, rest):
        while rest >= PAD_MIN:
            if rest <= PAD_MAX:
                self.rec_pad(a, rest)
                return
            sz = PAD_MAX
            if (rest - sz) < PAD_MIN:
                sz = rest >> 1
            self.rec_pad(a, sz)
            a += sz
            rest -= sz

    def alloc_scan(self, lo, hi, ln):
        lo = max(lo, DATA_HEAD)
        hi = min(hi, self.hwm)
        p = lo
        run = 0
        start = 0
        while p + REC_HDR_PLAIN <= hi:
            rl = self.rec_len_at(p)
            if rl == 0:
                break
            if self.mem[p + 1] & RF_VALID:
                run = 0
            else:
                if run == 0:
                    start = p
                run += rl
                if run >= ln:
                    rest = run - ln
                    if (rest == 0 or rest >= PAD_MIN) and ((start & 0xFFFF) + run) <= 0x10000:
                        self.rec_fill(start + ln, rest)
                        return start
            p += rl
        return 0

    def alloc(self, ln):
        a = self.alloc_scan(self.next, self.hwm, ln)
        if a == 0:
            a = self.alloc_scan(DATA_HEAD, self.next, ln)
        if a:
            return a
        a = max(self.hwm, DATA_HEAD)
        if (a & 0xFFFF) + ln > 0x10000:
            a = (a & 0xFFFF0000) + 0x10000
        if a > self.total or ln > self.total - a:
            return U32
        self.hwm = a + ln
        self.next = self.hwm
        return a

    # --- 业务 ---
    def live_ranges(self):
        out = []
        p = DATA_HEAD
        while p + REC_HDR_PLAIN <= self.hwm:
            rl = self.rec_len_at(p)
            if rl == 0:
                break
            if self.mem[p + 1] & RF_VALID:
                out.append((p, rl))
            p += rl
        return out

    def write(self, klen, vlen, enc=False):
        ln = (REC_HDR_ENC if enc else REC_HDR_PLAIN) + klen + vlen + REC_TAIL
        a = self.alloc(ln)
        if a == U32:
            return None
        for i in range(ln):
            self.mem[a + i] = 0x11  # 随便填点内容
        self.mem[a] = MAGIC
        self.mem[a + 1] = RF_VALID | (RF_ENC if enc else 0)
        self.mem[a + 2] = klen
        self.mem[a + 3] = vlen
        self.used += ln
        return a

    def delete(self, a):
        ln = self.rec_len_of(a)
        self.mem[a + 1] &= ~RF_VALID & 0xFF
        self.used -= ln


def check(c):
    ranges = sorted(c.live_ranges())
    for i in range(len(ranges) - 1):
        a0, l0 = ranges[i]
        a1, _ = ranges[i + 1]
        assert a0 + l0 <= a1, f"记录重叠: {ranges[i]} vs {ranges[i+1]}"
    # 扫完全程（不该在中途遇到无法解析的头）
    p = DATA_HEAD
    while p + REC_HDR_PLAIN <= c.hwm:
        rl = c.rec_len_at(p)
        assert rl > 0, f"扫描在 {p} 断掉（hwm={c.hwm}）"
        p += rl
    return len(ranges)


def run(total, rounds=400, seed=1):
    rnd = random.Random(seed)
    c = Chip(total)
    c.used = 0
    slots = []
    fails = 0
    for r in range(rounds):
        op = rnd.random()
        if op < 0.55 or not slots:
            klen = rnd.randint(3, 20)
            vlen = rnd.randint(1, 60)
            a = c.write(klen, vlen, enc=rnd.random() < 0.4)
            if a is None:
                fails += 1
                # 满了：删两条再来
                if slots:
                    c.delete(slots.pop(0))
            else:
                slots.append(a)
        else:
            a = slots.pop(rnd.randrange(len(slots)))
            c.delete(a)
        check(c)
    u = sum(l for _, l in c.live_ranges())
    return dict(total=total, hwm=c.hwm, used_ok=(u == c.used), live=len(c.live_ranges()), fails=fails)


if __name__ == "__main__":
    for total in (8192, 16384, 65536, 131072):
        print(run(total))
