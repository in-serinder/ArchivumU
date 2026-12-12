"""极简 P2 二进制帧探针：打印 INFO / CAPACITY 原始负载，用于确认固件版本与字段宽度。"""
import sys, time, serial

PORT = sys.argv[1] if len(sys.argv) > 1 else "COM5"
CMD_INFO, CMD_CAPACITY = 0x01, 0x02


def crc16(data: bytes) -> int:
    crc = 0xFFFF
    for b in data:
        crc ^= b
        for _ in range(8):
            crc = (crc >> 1) ^ 0xA001 if crc & 1 else crc >> 1
    return crc


seq = [0]


def frame(cmd: int, payload: bytes = b"") -> bytes:
    seq[0] = (seq[0] + 1) & 0xFF
    body = bytes([cmd]) + payload
    ln = len(body) + 1
    head = bytes([0xA5, 0x5A, ln, seq[0]]) + body
    c = crc16(head)
    return head + bytes([c & 0xFF, c >> 8])


def read_frame(sp, timeout=2.0):
    end = time.time() + timeout
    buf = b""
    while time.time() < end:
        chunk = sp.read(sp.in_waiting or 1)
        if chunk:
            buf += chunk
            i = buf.find(b"\xa5\x5a")
            if i >= 0 and len(buf) >= i + 3:
                ln = buf[i + 2]
                if len(buf) >= i + 3 + ln + 2:
                    f = buf[i:i + 3 + ln + 2]
                    return f[4:3 + ln], f[3]
    return None, None


with serial.Serial(PORT, 115200, timeout=0.05) as sp:
    for name, cmd in (("INFO", CMD_INFO), ("CAPACITY", CMD_CAPACITY)):
        sp.reset_input_buffer()
        sp.write(frame(cmd))
        pl, sq = read_frame(sp)
        if pl is None:
            print(f"{name}: 无应答")
            continue
        print(f"{name}: len={len(pl)} hex={pl.hex(' ')}")
        print(f"        status=0x{pl[0]:02X}")
