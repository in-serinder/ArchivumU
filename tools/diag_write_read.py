# -*- coding: utf-8 -*-
"""诊断：写操作之后立刻读，统计成功/失败与间隔的关系。"""
import time
import serial

s = serial.Serial("COM5", 115200, timeout=0.05)
time.sleep(0.3)


def cmd(c, wait=1.2):
    while s.in_waiting:
        s.read(s.in_waiting)
    s.write((c + "\r\n").encode())
    s.flush()
    b = bytearray()
    t = time.time() + wait
    while time.time() < t:
        n = s.in_waiting
        if n:
            b += s.read(n)
            t = time.time() + wait
        else:
            time.sleep(0.005)
    txt = b.decode("utf-8", "replace")
    for ln in txt.replace("\r", "\n").split("\n"):
        ln = ln.strip()
        if ln and not ln.startswith("RX"):
            return ln
    return ""


print("前置：确保有一个块")
print("  CREATE ->", cmd("AT+CREATE+BLOCK+Diag+USIZE"))
print("  INFO   ->", cmd("AT+INFO"))

print("\n[A] WRITE 之后不同间隔读 GET+SIZE")
for gap in (0.0, 0.02, 0.05, 0.08, 0.15, 0.3):
    cmd("AT+WRITE+1+k%d+v%d" % (int(gap * 1000), int(gap * 1000)))
    time.sleep(gap)
    r = cmd("AT+GET+SIZE")
    print("  gap=%-5s -> %s" % (gap, r))

print("\n[B] 无写入情况下连读 6 次（间隔 10ms）")
for i in range(6):
    time.sleep(0.01)
    print("  #%d -> %s" % (i + 1, cmd("AT+GET+SIZE")))

print("\n[C] 收尾：DELETE 掉诊断块")
print("  DELETE ->", cmd("AT+DELETE+BLOCK+1"))
s.close()
