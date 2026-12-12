# -*- coding: utf-8 -*-
"""快速探测：COM5 上设备是否在线、是否已初始化。"""
import sys, time, serial

PORT = "COM5"
BAUD = 115200

def rx_lines(ser, wait=0.6):
    """收一段时间，返回非空行（自动过滤 RXn: 回显探针行）。"""
    end = time.time() + wait
    buf = bytearray()
    while time.time() < end:
        n = ser.in_waiting
        if n:
            buf += ser.read(n)
            end = time.time() + 0.12   # 收到数据后再等一小段
        else:
            time.sleep(0.01)
    txt = buf.decode("utf-8", "replace")
    out = []
    for ln in txt.replace("\r", "\n").split("\n"):
        ln = ln.strip()
        if not ln:
            continue
        if ln.startswith("RX") and ":" in ln[:6]:
            out.append(("[probe] " + ln, ln))
        else:
            out.append(("", ln))
    return out

def main():
    ser = serial.Serial(PORT, BAUD, timeout=0.05)
    time.sleep(0.35)
    ser.reset_input_buffer()
    print(f"已打开 {PORT} @ {BAUD}")
    for cmd in ("AT+ECHO", "AT+INFO", "AT+VERSION", "AT+GET+SIZE", "AT+USAGE"):
        ser.reset_input_buffer()
        ser.write((cmd + "\r\n").encode())
        ser.flush()
        got = rx_lines(ser, 1.2)
        print(f"\n>>> {cmd}")
        if not got:
            print("    (无回包)")
        for tag, ln in got:
            print(f"    {tag}{ln}")
    ser.close()

if __name__ == "__main__":
    main()
