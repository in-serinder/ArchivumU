# -*- coding: utf-8 -*-
"""诊断：测量 AT+INIT 的真实耗时，并观察阻塞期间串口缓冲的行为。"""
import time
import serial

PORT, BAUD = "COM5", 115200

def drain(ser, wait):
    buf = bytearray()
    end = time.time() + wait
    while time.time() < end:
        n = ser.in_waiting
        if n:
            buf += ser.read(n)
            end = time.time() + 0.15
        else:
            time.sleep(0.01)
    return bytes(buf)


def main():
    ser = serial.Serial(PORT, BAUD, timeout=0.05)
    time.sleep(0.3)
    ser.reset_input_buffer()

    print("[1] 先确认设备还活着：AT+ECHO")
    ser.write(b"AT+ECHO\r\n"); ser.flush()
    r = drain(ser, 1.5)
    print("    ->", r)

    print("\n[2] AT+INFO（当前状态）")
    ser.write(b"AT+INFO\r\n"); ser.flush()
    r = drain(ser, 1.5)
    print("    ->", r)

    print("\n[3] 发 AT+INIT 并计时（最多等 90 秒，看第一字节什么时候到）")
    ser.reset_input_buffer()
    t0 = time.perf_counter()
    ser.write(b"AT+INIT+TestDP+UPASS+0+2\r\n"); ser.flush()

    first = None
    buf = bytearray()
    deadline = t0 + 90
    while time.perf_counter() < deadline:
        n = ser.in_waiting
        if n:
            chunk = ser.read(n)
            if first is None:
                first = time.perf_counter() - t0
                print("    首字节到达：%.2f 秒  内容=%r" % (first, chunk))
            buf += chunk
        else:
            time.sleep(0.01)
        if buf and len(buf) >= 8:
            # 已经拿到明显完整的回包（RESULT+0\r\n）
            if b"RESULT+" in buf or b"ERR+" in buf:
                break
    total = time.perf_counter() - t0
    print("    总耗时：%.2f 秒" % total)
    print("    累计收到：%r" % bytes(buf))

    print("\n[4] 之后是否还能正常响应（缓冲有无残留）")
    for cmd in ("AT+INFO", "AT+GET+SIZE", "AT+USAGE"):
        ser.write((cmd + "\r\n").encode()); ser.flush()
        r = drain(ser, 2.0)
        print("    %-14s -> %r" % (cmd, r))

    ser.close()


if __name__ == "__main__":
    main()
