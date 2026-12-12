import re, os

BS = chr(92)
files = ["CommandParser.c", "StorageMgr.c", "ConfigMgr.c", "main.c", "Serial/Serial.c"]
total = 0
cnt = 0
big = []

for p in files:
    if not os.path.exists(p):
        continue
    s = open(p, encoding="utf-8", errors="ignore").read()
    # 手工扫描 Uart1_SendString("...")，避免正则转义问题
    i = 0
    while True:
        j = s.find('Uart1_SendString', i)
        if j < 0:
            break
        k = s.find('("', j)
        if k < 0 or k - j > 24:
            i = j + 1
            continue
        m = k + 2
        buf = []
        while m < len(s) and s[m] != '"':
            if s[m] == BS and m + 1 < len(s):
                c = s[m + 1]
                buf.append({"r": "\r", "n": "\n", "t": "\t"}.get(c, c))
                m += 2
            else:
                buf.append(s[m])
                m += 1
        lit = "".join(buf)
        total += len(lit) + 1
        cnt += 1
        big.append((len(lit) + 1, p, lit))
        i = m + 1

big.sort(reverse=True)
print(f"Uart1_SendString 字面量：{cnt} 处，合计约 {total} 字节（含结束符）")
print("最大的 10 个：")
for n, p, l in big[:10]:
    print(f"  {n:3d}B  {p:16s} {repr(l)[:48]}")

s = open("CommandParser.c", encoding="utf-8", errors="ignore").read()
print("CMD_Reply 调用：", len(re.findall(r"CMD_Reply\(", s)))
print("CMD_Compare 调用：", len(re.findall(r"CMD_Compare\(", s)))
print("CMD_AtoU16/CMD_Atoi 调用：", len(re.findall(r"CMD_Ato(U16|i)\(", s)))
print("CMD_StripQuote 调用：", len(re.findall(r"CMD_StripQuote\(", s)))
