using ArchivumU_v2.Models;
using ArchivumU_v2.Services;

// 说明：这是一个控制台自检工具，直接引用 V2 的协议源码，
// 既能做纯解析单测，也能对真机跑一遍完整业务流程。

var proto = new ProtocolV1();
int pass = 0, fail = 0;

void Check(string name, bool ok, string detail = "")
{
    if (ok) { pass++; Console.WriteLine($"  [PASS] {name}"); }
    else { fail++; Console.WriteLine($"  [FAIL] {name}  {detail}"); }
}

Console.WriteLine("=== 1. 纯解析自检 ===");

// 1) 带噪声行的 INFO
var info = proto.ParseInfo("RX7:AT+INFO\r\nINFO+TestDP+V1.0.12+DISABLED+0+3+3+AES+16384\r\n");
Check("INFO 解析（含 RX 噪声行）",
    info is { Name: "TestDP", BlockCount: 3, KeyCount: 3, Encryption: "AES", TotalSize: 16384 });
Check("INFO 密码状态", info!.PasswordEnabled == false);

// 2) 空片
var empty = proto.ParseInfo("INIT=0+V1.0.12");
Check("空片 INIT=0", empty is { Initialized: false, Firmware: "V1.0.12" });

// 3) 容量
var cap = proto.ParseCapacity("DATA+8192+8192+493+7699");
Check("容量解析", cap is { ChipSize: 8192, Total: 8192, Used: 493, Free: 7699 });
Check("容量百分比", Math.Abs(cap!.UsedPercent - 6.0) < 0.1, cap.UsedPercent.ToString("F2"));

// 4) 块列表（逗号分隔 + 空块）
var blocks = proto.ParseBlocks("DATA+[set;1](user=a,password=320724fuck,help=nothing)|[test;2]()|[test3;3]()");
Check("块数量", blocks.Count == 3, blocks.Count.ToString());
Check("块 1 键值对拆分为 3 条", blocks[0].Items.Count == 3);
Check("块 1 值与键匹配", blocks[0].Items[1].Key == "password" && blocks[0].Items[1].Value == "320724fuck");
Check("空块解析为 0 条", blocks[1].Count == 0 && blocks[1].Name == "test");

// 5) 值与结果
Check("READ KEY 值", proto.ParseValue("DATA+hello") == "hello");
Check("RESULT+0", proto.ParseResult("RESULT+0").Ok);
Check("ERR+10", proto.ParseResult("ERR+10") is { Ok: false, ErrorCode: 10 });
Check("AUTH+0", proto.ParseAuth("AUTH+0").Ok);
Check("AUTH+1 不算通过", !proto.ParseAuth("AUTH+1").Ok);
Check("创建块返回 ID", proto.ParseCreatedBlockId("DATA+7") == 7);

// 6) 指令构造
Check("WRITE 指令", proto.BuildWrite(1, "gmail", "p@ss") == "AT+WRITE+1+gmail+p@ss");
Check("值中的 + 被替换", proto.BuildWrite(1, "k", "a+b").EndsWith("a＋b"));
Check("INIT 指令", proto.BuildInit("Vault", null, 1, 2) == "AT+INIT+Vault+UPASS+1+2");

Console.WriteLine($"  纯解析：{pass} 通过 / {fail} 失败");

// ---------------------------------------------------------------- 真机
if (args.Length == 0)
{
    Console.WriteLine("\n（未指定串口，跳过真机测试。用法：pt COM5 [设备密码]）");
    return fail == 0 ? 0 : 1;
}

if (args[0] == "--setup-cred" && args.Length > 1)
{
    var guard = new AccessGuard();
    var ok = guard.Setup(args[1], out var err);
    if (ok) guard.Remember();
    Console.WriteLine(ok ? "本机访问口令已设置并记住 30 天" : "设置失败：" + err);
    return ok ? 0 : 1;
}

if (args[0] == "--p2-reinit" && args.Length > 2)
{
    using var rs = await DeviceSession.HandshakeAsync(args[1]);
    Console.WriteLine($"当前: {rs.Info?.Name} / 算法={rs.Info?.Encryption} / 初始化={rs.Info?.Initialized}");

    if (rs.Info?.PasswordEnabled == true && !rs.IsAuthorized)
    {
        var vr = await DeviceApi.VerifyPasswordAsync(rs, args[2]);
        if (!vr.Ok) { Console.WriteLine("解锁失败：" + vr.Message); return 1; }
        Console.WriteLine("解锁: 通过");
    }

    var algo = args.Length > 3 ? LowCrypto.FromCode(byte.Parse(args[3])) : LowCipher.Caesar;
    Console.WriteLine($"重新初始化 → 算法 {algo}");

    var ir = await DeviceApi.InitDeviceAsync(rs, "ArchivumU", args[2], algo, 2, 2);
    if (!ir.Ok) { Console.WriteLine("INIT 失败：" + ir.Message); return 1; }

    var rinfo = await DeviceApi.ReadInfoAsync(rs);
    Console.WriteLine($"INIT 后: {rinfo?.Name} / 算法={rinfo?.Encryption} / 密码={rinfo?.PasswordEnabled} / 块={rinfo?.BlockCount}");

    var (cr, bid) = await DeviceApi.CreateBlockAsync(rs, "reinit");
    if (!cr.Ok || bid == null) { Console.WriteLine("建组失败：" + cr.Message); return 1; }

    var wr = await DeviceApi.WriteAsync(rs, bid.Value, "k", "重新初始化验证-中文");
    var back = await DeviceApi.ReadTextAsync(rs, bid.Value, "k");
    var raw = await DeviceApi.ReadRawAsync(rs, bid.Value, "k");

    Console.WriteLine($"写: {(wr.Ok ? "OK" : wr.Message)}  读回: {back}");
    Console.WriteLine($"原始字节: {raw?.Length ?? 0}B 首字节 0x{(raw != null && raw.Length > 0 ? raw[0] : 0):X2}");

    // AES-GCM 不用信封：密文就是 value 本身，nonce/tag 在记录头里（P2.2 由 KV_READ 带回）
    var textBytes = System.Text.Encoding.UTF8.GetByteCount("重新初始化验证-中文");
    var rawOk = raw != null && (algo == LowCipher.Aes
        ? raw.Length == textBytes && !LowCrypto.IsSealed(raw)
        : LowCrypto.IsSealed(raw));

    var ok = rinfo?.Encryption == LowCrypto.Name(algo) && back == "重新初始化验证-中文" && rawOk;
    Console.WriteLine(ok ? "重新初始化切换算法：通过" : "重新初始化切换算法：失败");
    return ok ? 0 : 1;
}

if (args[0] == "--backup-test" && args.Length > 2)
{
    // 端到端：源设备采集 → 加密落盘 → 错密码必须拒开 → 对密码读回 → 恢复到目标设备 → 逐条比对
    var srcPort = args[1];
    var dstPort = args[2];
    var spwd = args.Length > 3 ? args[3] : "508324";
    var filePwd = "bk-测试-508324";
    var path = Path.Combine(Path.GetTempPath(), $"pt_backup_{DateTime.Now:HHmmss}.archups");

    Console.WriteLine($"[1] 采集源设备 {srcPort}");
    using var src = await DeviceSession.HandshakeAsync(srcPort);
    if (src.Info?.PasswordEnabled == true && !src.IsAuthorized)
        await DeviceApi.VerifyPasswordAsync(src, spwd);
    var file = await BackupService.CollectAsync(src)
        ?? throw new InvalidOperationException("采集失败");
    Console.WriteLine($"    {file.BlockCount} 个分组 / {file.KeyCount} 条凭据");

    Console.WriteLine("[2] 加密写入 " + path);
    BackupService.WriteEncrypted(path, file, filePwd);
    Console.WriteLine($"    {new FileInfo(path).Length} 字节");

    Console.WriteLine("[3] 错误密码必须打不开");
    var bad = BackupService.ReadEncrypted(path, "wrong-password", out var err);
    Console.WriteLine($"    {(bad == null ? "✓ 拒绝（" + err + "）" : "✗ 竟然打开了")}");

    Console.WriteLine("[4] 正确密码读回");
    var back = BackupService.ReadEncrypted(path, filePwd, out var err2);
    Console.WriteLine($"    {(back != null && back.KeyCount == file.KeyCount ? "✓ 一致" : "✗ 不一致 " + err2)}");

    Console.WriteLine($"[5] 明文备份对照");
    var plainPath = Path.ChangeExtension(path, ".plain.archups");
    BackupService.WritePlain(plainPath, file);
    var plain = BackupService.ReadPlain(plainPath);
    Console.WriteLine($"    {(plain != null && plain.KeyCount == file.KeyCount ? "✓ 明文文件可读" : "✗ 明文文件异常")}");

    Console.WriteLine($"[6] 恢复到 {dstPort}");
    using var dst = await DeviceSession.HandshakeAsync(dstPort);
    if (dst.Info?.PasswordEnabled == true && !dst.IsAuthorized)
        await DeviceApi.VerifyPasswordAsync(dst, spwd);
    var rr = await BackupService.RestoreAsync(dst, back!);
    Console.WriteLine($"    {rr.Message}");

    Console.WriteLine("[7] 在目标设备上逐条比对");
    int good = 0, total = 0; string mismatch = "";
    foreach (var b in back!.Blocks)
    {
        var dstBlocks = await DeviceApi.ReadBlocksAsync(dst);
        var found = dstBlocks.FirstOrDefault(x => x.Name == b.Name);
        if (found == null) { mismatch += $" 分组「{b.Name}」丢失;"; continue; }
        foreach (var k in b.Keys)
        {
            total++;
            var text = await DeviceApi.ReadTextAsync(dst, found.Id, k.Key);
            var expect = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(k.ValueB64));
            if (text == expect) good++; else mismatch += $" {b.Name}/{k.Key}";
        }
    }
    Console.WriteLine($"    {good}/{total} 条一致 {(mismatch.Length == 0 ? "" : "差异:" + mismatch)}");

    File.Delete(path); File.Delete(plainPath);
    var ok = bad == null && back != null && rr.Ok && good == total && total > 0;
    Console.WriteLine(ok ? "备份/恢复端到端：通过" : "备份/恢复端到端：失败");
    return ok ? 0 : 1;
}

if (args[0] == "--gcm-check" && args.Length > 1)
{
    // 只读：验证 P2.2 的 KV_READ 是否真的把 nonce/tag 带回来，且能验签解密
    using var gs = await DeviceSession.HandshakeAsync(args[1]);
    var gpwd = args.Length > 2 ? args[2] : "508324";
    Console.WriteLine($"设备: {gs.Info?.Name} / {gs.Info?.Firmware} / {gs.ProtocolVersion} / 算法={gs.Info?.Encryption}");

    if (gs.Info?.PasswordEnabled == true && !gs.IsAuthorized)
    {
        var vr = await DeviceApi.VerifyPasswordAsync(gs, gpwd);
        Console.WriteLine("解锁: " + (vr.Ok ? "通过" : vr.Message));
    }

    var blx = await DeviceApi.ReadBlocksAsync(gs);
    var total = 0; var okCount = 0;
    foreach (var b in blx)
    {
        var keys = await DeviceApi.ReadKeysAsync(gs, b.Id);
        foreach (var kv in keys)
        {
            total++;
            var rec = await DeviceApi.ReadRecordAsync(gs, b.Id, kv.Key);
            if (rec == null) { Console.WriteLine($"  ✗ {b.Name}/{kv.Key} 读取失败"); continue; }

            var hasTail = rec.Nonce != null && rec.Tag != null;
            var text = await DeviceApi.ReadTextAsync(gs, b.Id, kv.Key);

            if (gs.EncAlgo == LowCipher.Aes)
            {
                bool ok = rec.Encrypted && hasTail && text != null;
                if (ok) okCount++;
                Console.WriteLine($"  {(ok ? "✓" : "✗")} {b.Name}/{kv.Key} 密文{rec.Data.Length}B " +
                                  $"enc={rec.Encrypted} nonce/tag={(hasTail ? "有" : "无")} 明文=\"{text}\"");
            }
            else
            {
                if (text != null) okCount++;
                Console.WriteLine($"  {(text != null ? "✓" : "✗")} {b.Name}/{kv.Key} 明文=\"{text}\"");
            }
        }
    }

    // 错误密码必须解不开（AES 走验签，应该返回 null）
    if (gs.EncAlgo == LowCipher.Aes && total > 0)
    {
        var first = blx[0];
        var keys = await DeviceApi.ReadKeysAsync(gs, first.Id);
        var rec = await DeviceApi.ReadRecordAsync(gs, first.Id, keys[0].Key);
        var bad = LowCrypto.OpenGcm(rec!.Data, rec.Nonce, rec.Tag, gpwd + "x", gs.Salt);
        Console.WriteLine(bad == null ? "  ✓ 错误密码验签失败（符合预期）" : "  ✗ 错误密码竟然解开了");
        if (bad != null) okCount--;
    }

    Console.WriteLine(total == 0 ? "（设备里没有凭据，只验证了空表）" : $"GCM 读取：{okCount}/{total} 通过");
    return okCount == total ? 0 : 1;
}

if (args[0] == "--defrag" && args.Length > 1)
{
    using var ds = await DeviceSession.HandshakeAsync(args[1]);
    var dpwd = args.Length > 2 ? args[2] : "508324";
    if (ds.Info?.PasswordEnabled == true && !ds.IsAuthorized)
        await DeviceApi.VerifyPasswordAsync(ds, dpwd);
    if (!ds.IsBinary) { Console.WriteLine("设备不是二进制协议固件"); return 1; }

    var c0 = await DeviceApi.ReadCapacityAsync(ds);
    var d0 = await BinaryApi.DefragAsync(ds);
    Console.WriteLine($"整理前: used={c0?.Used} free={c0?.Free} 可复用碎片={d0?.Reclaimable}");

    // 建组 → 写 3 条 → 删 2 条 → 再写 3 条：验证"删除的空间被复用而不是一直追加"
    var (cr, bid) = await DeviceApi.CreateBlockAsync(ds, "defragprobe");
    if (!cr.Ok || bid == null) { Console.WriteLine("建组失败：" + cr.Message); return 1; }

    var filler = new string('x', 60);
    for (var i = 0; i < 3; i++)
        await DeviceApi.WriteAsync(ds, bid.Value, $"keep{i}", filler);

    var cA = await DeviceApi.ReadCapacityAsync(ds);      // 写完 3 条
    Console.WriteLine($"写完 3 条: used={cA?.Used}");

    for (var i = 0; i < 2; i++)
        await DeviceApi.DeleteKeyAsync(ds, bid.Value, $"keep{i}");

    var cB = await DeviceApi.ReadCapacityAsync(ds);      // 删掉 2 条 —— used 必须回落
    Console.WriteLine($"删掉 2 条: used={cB?.Used}（必须小于 {cA?.Used}）");

    for (var i = 3; i < 6; i++)
        await DeviceApi.WriteAsync(ds, bid.Value, $"keep{i}", filler);

    var cC = await DeviceApi.ReadCapacityAsync(ds);      // 再写 3 条 —— 应复用空洞而非一直追加
    var d1 = await BinaryApi.DefragAsync(ds);
    Console.WriteLine($"再写 3 条: used={cC?.Used} free={cC?.Free} 碎片={d1?.Reclaimable}");
    Console.WriteLine($"参照: 4 条记录约需 {(cA!.Used - c0!.Used) / 3 * 4} B，"
                    + $"实际 used 增量 {cC!.Used - c0.Used} B");

    var keys = await DeviceApi.ReadKeysAsync(ds, bid.Value);
    Console.WriteLine($"分组内应有 4 条，实际 {keys.Count} 条: {string.Join(",", keys.Select(k => k.Key))}");

    foreach (var k in keys) await DeviceApi.DeleteKeyAsync(ds, bid.Value, k.Key);
    await DeviceApi.DeleteBlockAsync(ds, bid.Value);

    var cD = await DeviceApi.ReadCapacityAsync(ds);
    Console.WriteLine($"清空探针后: used={cD?.Used}（应回到 {c0.Used} 附近）");

    // 判定：删除让 used 回落 + 6 条写法下 used 只涨约 4 条的量 + 条数正确 + 收尾归位
    var deleteFreed = cB != null && cA != null && cB.Used < cA.Used;
    var reused = cC != null && c0 != null && (cC.Used - c0.Used) <= (cA.Used - c0.Used) * 2;
    var restored = cD != null && Math.Abs(cD.Used - c0.Used) <= 32;
    var ok = deleteFreed && reused && restored && keys.Count == 4;

    Console.WriteLine($"  删除释放={deleteFreed} 空洞复用={reused} 收尾归位={restored} 条数={keys.Count}");
    Console.WriteLine(ok ? "空间回收：通过" : "空间回收：失败");
    return ok ? 0 : 1;
}

if (args[0] == "--p2-fmt" && args.Length > 1)
{
    using var ms = await DeviceSession.HandshakeAsync(args[1]);
    if (ms.Info?.PasswordEnabled == true && !ms.IsAuthorized)
        await DeviceApi.VerifyPasswordAsync(ms, args.Length > 2 ? args[2] : "508324");

    var b0 = await DeviceApi.ReadBlocksAsync(ms);
    var i0 = await DeviceApi.ReadInfoAsync(ms);
    var c0 = await DeviceApi.ReadCapacityAsync(ms);
    Console.WriteLine($"格式化前: 分组={b0.Count} INFO(块={i0?.BlockCount},键={i0?.KeyCount}) used={c0?.Used}");

    var fr = await DeviceApi.FormatAsync(ms);
    Console.WriteLine($"格式化: {(fr.Ok ? "OK" : fr.Message)}");

    var b1 = await DeviceApi.ReadBlocksAsync(ms);
    var i1 = await DeviceApi.ReadInfoAsync(ms);
    var c1 = await DeviceApi.ReadCapacityAsync(ms);
    Console.WriteLine($"格式化后: 分组={b1.Count} INFO(块={i1?.BlockCount},键={i1?.KeyCount}) used={c1?.Used} 名={i1?.Name} 密码={i1?.PasswordEnabled} 算法={i1?.Encryption}");

    var ok = b1.Count == 0 && i1?.BlockCount == 0 && i1?.KeyCount == 0
             && c1?.Used == 0 && i1?.Name == "ArchivumU" && i1?.PasswordEnabled == true;
    Console.WriteLine(ok ? "格式化一致性：通过" : "格式化一致性：失败");
    return ok ? 0 : 1;
}

if (args[0] == "--crypto-self")
{
    int cpass = 0, cfail = 0;
    void Ck(string name, bool ok)
    {
        if (ok) { cpass++; Console.WriteLine($"  [PASS] {name}"); }
        else { cfail++; Console.WriteLine($"  [FAIL] {name}"); }
    }

    var salt = new byte[16];
    for (var i = 0; i < 16; i++) salt[i] = (byte)(i * 7 + 3);
    var plain = System.Text.Encoding.UTF8.GetBytes("password=320724fuck 中文也行");

    foreach (var algo in new[] { LowCipher.Caesar, LowCipher.Xor, LowCipher.Rc4 })
    {
        var sealedBytes = LowCrypto.Seal(algo, plain, "508324", salt);
        Ck($"{algo} 信封识别", LowCrypto.IsSealed(sealedBytes));
        var opened = LowCrypto.Open(sealedBytes, "508324", salt);
        Ck($"{algo} 往返一致", opened != null && opened.AsSpan().SequenceEqual(plain));
        var wrong = LowCrypto.Open(sealedBytes, "wrong-pwd", salt);
        Ck($"{algo} 错误密码解不开", wrong == null || !wrong.AsSpan().SequenceEqual(plain));

        var sealed2 = LowCrypto.Seal(algo, plain, "508324", salt);
        Ck($"{algo} 相同明文两次密文不同（nonce/随机）",
              algo == LowCipher.Caesar || !sealedBytes.AsSpan().SequenceEqual(sealed2));
    }

    var many = new byte[700];
    for (var i = 0; i < many.Length; i++) many[i] = (byte)(i * 31 + 5);
    foreach (var algo in new[] { LowCipher.Xor, LowCipher.Rc4 })
    {
        var e = LowCrypto.Seal(algo, many, "508324", salt);
        var d = LowCrypto.Open(e, "508324", salt);
        Ck($"{algo} 700 字节往返", d != null && d.AsSpan().SequenceEqual(many));
    }

    // ---- AES-256-GCM：nonce/tag 单独存在记录头里，密文就是 value 本身 ----
    {
        var (n1, t1, c1) = LowCrypto.SealGcm(plain, "508324", salt);
        Ck("GCM nonce 12B / tag 16B", n1.Length == 12 && t1.Length == 16);
        Ck("GCM 密文长度等于明文", c1.Length == plain.Length);
        var back = LowCrypto.OpenGcm(c1, n1, t1, "508324", salt);
        Ck("GCM 往返一致", back != null && back.AsSpan().SequenceEqual(plain));
        Ck("GCM 错误密码验签失败", LowCrypto.OpenGcm(c1, n1, t1, "wrong-pwd", salt) == null);

        var tampered = (byte[])c1.Clone();
        tampered[0] ^= 0x01;
        Ck("GCM 篡改一个字节就报错", LowCrypto.OpenGcm(tampered, n1, t1, "508324", salt) == null);

        var (n2, t2, c2) = LowCrypto.SealGcm(plain, "508324", salt);
        Ck("GCM 每次 nonce 不同", !n1.AsSpan().SequenceEqual(n2) && !t1.AsSpan().SequenceEqual(t2));

        var big = new byte[184];               // 单帧上限附近：253-7-klen-2-28
        for (var i = 0; i < big.Length; i++) big[i] = (byte)(i * 13 + 1);
        var (n3, t3, c3) = LowCrypto.SealGcm(big, "508324", salt);
        var bigBack = LowCrypto.OpenGcm(c3, n3, t3, "508324", salt);
        Ck("GCM 184 字节往返", bigBack != null && bigBack.AsSpan().SequenceEqual(big));
    }

    Check("明文不被误判为信封", !LowCrypto.IsSealed(System.Text.Encoding.UTF8.GetBytes("hello")));
    Console.WriteLine($"加密自检：{cpass} 通过 / {cfail} 失败");
    return cfail == 0 ? 0 : 1;
}

if (args[0] == "--p2-full" && args.Length > 1)
{
    using var fs = await DeviceSession.HandshakeAsync(args[1]);
    Console.WriteLine($"协议 {(fs.IsBinary ? "P2.0" : "V1")} · 初始化={fs.Info?.Initialized}");

    if (fs.Info?.Initialized != true)
    {
        Console.WriteLine("执行 INIT（会清空两片）…");
        var ir = await DeviceApi.InitDeviceAsync(fs, "ArchivumU", "508324",
                                                 LowCipher.Rc4, 2, 2);
        Console.WriteLine($"INIT: {(ir.Ok ? "OK" : ir.Message)}");
        if (!ir.Ok) return 1;

        var pinfo = await DeviceApi.ReadInfoAsync(fs);
        Console.WriteLine($"INFO: {pinfo?.Name} / {pinfo?.Firmware} / 密码={pinfo?.PasswordEnabled} / 算法={pinfo?.Encryption}");
    }

    if (fs.Info?.PasswordEnabled == true && !fs.IsAuthorized)
    {
        var vr = await DeviceApi.VerifyPasswordAsync(fs, args.Length > 2 ? args[2] : "508324");
        Console.WriteLine($"解锁: {(vr.Ok ? "通过" : vr.Message)}");
        if (!vr.Ok) return 1;
    }

    var (cr, bid) = await DeviceApi.CreateBlockAsync(fs, "v2test");
    Console.WriteLine($"建组: {(cr.Ok ? "id=" + bid : cr.Message)}");
    if (!cr.Ok || bid == null) return 1;

    var wr = await DeviceApi.WriteAsync(fs, bid.Value, "user", "alice");
    Console.WriteLine($"写值: {(wr.Ok ? "OK" : wr.Message)}");

    var back = await DeviceApi.ReadTextAsync(fs, bid.Value, "user");
    Console.WriteLine($"读回(解密): {back}");

    var rawBytes = await DeviceApi.ReadRawAsync(fs, bid.Value, "user");
    Console.WriteLine($"原始字节: {rawBytes?.Length ?? 0} 字节, 首字节=0x{(rawBytes != null && rawBytes.Length > 0 ? rawBytes[0] : 0):X2}, 信封={LowCrypto.IsSealed(rawBytes ?? Array.Empty<byte>())}");

    var keys = await DeviceApi.ReadKeysAsync(fs, bid.Value);
    Console.WriteLine($"列表: {keys.Count} 条");
    foreach (var k in keys)
        Console.WriteLine($"  - {k.Key} len={k.Length} enc={k.Encrypted} mtime={BinaryApi.TimeText(k.MTime)}");

    var up = await DeviceApi.UpdateAsync(fs, bid.Value, "user", "bob-中文");
    var back2 = await DeviceApi.ReadTextAsync(fs, bid.Value, "user");
    Console.WriteLine($"更新: {(up.Ok ? "OK" : up.Message)} → 读回 {back2}");

    var fcap = await DeviceApi.ReadCapacityAsync(fs);
    Console.WriteLine($"容量: total={fcap?.Total} used={fcap?.Used} free={fcap?.Free}");

    var okAll = back == "alice" && back2 == "bob-中文" && keys.Count == 1 && keys[0].Encrypted;
    Console.WriteLine(okAll ? "加密切片：通过" : "加密切片：失败");
    return okAll ? 0 : 1;
}

if (args[0] == "--p2" && args.Length > 1)
{
    using var p2s = await DeviceSession.HandshakeAsync(args[1]);
    Console.WriteLine($"协议: {(p2s.IsBinary ? "P2.0 二进制" : "V1 文本")}  版本: {p2s.ProtocolVersion}");
    Console.WriteLine($"INFO: {p2s.Info?.Name} / {p2s.Info?.Firmware} / 初始化={p2s.Info?.Initialized} / 密码={p2s.Info?.PasswordEnabled} / 算法={p2s.Info?.Encryption}");
    if (p2s.Info?.Initialized != true)
    {
        Console.WriteLine("设备未初始化，只读检查到此为止");
        return 0;
    }
    if (p2s.Info?.PasswordEnabled == true && args.Length > 2)
    {
        var r = await DeviceApi.VerifyPasswordAsync(p2s, args[2]);
        Console.WriteLine($"密码验证: {(r.Ok ? "通过" : r.Message)}");
    }
    var p2cap = await DeviceApi.ReadCapacityAsync(p2s);
    Console.WriteLine($"容量: total={p2cap?.Total} used={p2cap?.Used} free={p2cap?.Free}");
    var p2blocks = await DeviceApi.ReadBlocksAsync(p2s);
    Console.WriteLine($"分组: {p2blocks.Count}");
    foreach (var b in p2blocks)
    {
        Console.WriteLine($"  #{b.Id} {b.Name}  keys={b.Count}  mtime={BinaryApi.TimeText(b.MTime)}  atime={BinaryApi.TimeText(b.ATime)}");
        var items = await DeviceApi.ReadKeysAsync(p2s, b.Id);
        foreach (var kv in items)
            Console.WriteLine($"     - {kv.Key}  len={kv.Length}  enc={kv.Encrypted}  mtime={BinaryApi.TimeText(kv.MTime)}");
    }
    return 0;
}

if (args[0] == "--clone-dry" && args.Length > 1)
{
    using var s3 = await DeviceSession.HandshakeAsync(args[1]);
    if (s3.Info?.PasswordEnabled == true && args.Length > 2)
        await DeviceApi.VerifyPasswordAsync(s3, args[2]);

    var srcBlocksX = await DeviceApi.ReadBlocksAsync(s3);
    int total = 0, ok = 0;
    Console.WriteLine($"源：{s3.Info?.Name} / {srcBlocksX.Count} 个分组");
    foreach (var b in srcBlocksX)
    {
        Console.WriteLine();
        Console.WriteLine($"[分组] {b.Name} (#{b.Id})  {b.Count} 条");
        // BLOCK_LIST 只给计数不给键名，必须再拉一次键列表（V1 时代 Items 是带出来的，二进制协议不是）
        var items = await DeviceApi.ReadKeysAsync(s3, b.Id);
        foreach (var kv in items)
        {
            total++;
            var v = await DeviceApi.ReadValueAsync(s3, b.Id, kv.Key);
            if (v == null) { Console.WriteLine($"  ✗ {kv.Key} 读取失败"); continue; }
            var bytes = System.Text.Encoding.UTF8.GetBytes(v);
            var hex = Convert.ToHexString(bytes);
            Console.WriteLine($"  {kv.Key,-10} {bytes.Length,3}B  -> AT+WRITE+RAW+<id>+{kv.Key}+{hex}");
            ok++;
        }
    }
    Console.WriteLine();
    Console.WriteLine($"预演完成：{ok}/{total} 条可克隆");
    return ok == total ? 0 : 1;
}

if (args[0] == "--gcm-big" && args.Length > 1)
{
    // 长值边界：GCM 单帧上限 = 253 - (2+4+1+klen+2+28) → klen=4 时最多 216B 密文
    using var bs = await DeviceSession.HandshakeAsync(args[1]);
    var bpwd = args.Length > 2 ? args[2] : "508324";
    if (bs.Info?.PasswordEnabled == true && !bs.IsAuthorized)
        await DeviceApi.VerifyPasswordAsync(bs, bpwd);

    var bn = "big" + DateTime.Now.ToString("HHmmss");
    var (cr, bid) = await DeviceApi.CreateBlockAsync(bs, bn);
    if (!cr.Ok || bid == null) { Console.WriteLine("建组失败：" + cr.Message); return 1; }

    var ok = true;
    foreach (var len in new[] { 120, 200, 208 })
    {
        var val = new string('Z', len);
        var wr = await DeviceApi.WriteAsync(bs, bid.Value, "long", val);
        var rd = await DeviceApi.ReadTextAsync(bs, bid.Value, "long");
        var good = wr.Ok && rd == val;
        ok &= good;
        Console.WriteLine($"  {(good ? "✓" : "✗")} {len}B 明文 -> {(wr.Ok ? "写入OK" : wr.Message)}，回读{(rd == val ? "一致" : "不一致：" + rd?.Length + "B")}");
    }

    // 超上限必须明确报错，不能静默截断
    var tooBig = new string('Q', 240);
    var wr2 = await DeviceApi.WriteAsync(bs, bid.Value, "toobig", tooBig);
    Console.WriteLine($"  {(wr2.Ok ? "✗ 竟然写成功了" : "✓ 超限被拒：" + wr2.Message)}");
    ok &= !wr2.Ok;

    // 中文（UTF-8 多字节）
    var cn = "中文密码·测试 abcdefg";
    var wr3 = await DeviceApi.WriteAsync(bs, bid.Value, "cn", cn);
    var rd3 = await DeviceApi.ReadTextAsync(bs, bid.Value, "cn");
    Console.WriteLine($"  {(wr3.Ok && rd3 == cn ? "✓" : "✗")} 中文往返：{rd3}");
    ok &= wr3.Ok && rd3 == cn;

    foreach (var k in await DeviceApi.ReadKeysAsync(bs, bid.Value))
        await DeviceApi.DeleteKeyAsync(bs, bid.Value, k.Key);
    await DeviceApi.DeleteBlockAsync(bs, bid.Value);

    Console.WriteLine(ok ? "GCM 长值/中文/超限：通过" : "GCM 长值/中文/超限：失败");
    return ok ? 0 : 1;
}

if (args[0] == "--crud-test" && args.Length > 1)
{
    using var s2 = await DeviceSession.HandshakeAsync(args[1]);
    if (s2.Info?.PasswordEnabled == true && args.Length > 2)
        await DeviceApi.VerifyPasswordAsync(s2, args[2]);

    var name = "v2test" + DateTime.Now.ToString("HHmmss");
    var (createRes, id) = await DeviceApi.CreateBlockAsync(s2, name, 16);
    Console.WriteLine($"创建分组 {name} -> {(createRes.Ok ? "OK id=" + id : createRes.Message)}");
    if (!createRes.Ok || id == null) return 1;

    var w1 = await DeviceApi.WriteAsync(s2, id.Value, "username", "demo");
    var r1 = await DeviceApi.ReadValueAsync(s2, id.Value, "username");
    var u1 = await DeviceApi.UpdateAsync(s2, id.Value, "username", "demo2");
    var r2 = await DeviceApi.ReadValueAsync(s2, id.Value, "username");
    var d1 = await DeviceApi.DeleteKeyAsync(s2, id.Value, "username");
    var d2 = await DeviceApi.DeleteBlockAsync(s2, id.Value);

    Console.WriteLine($"写入 username=demo   -> {(w1.Ok ? "OK" : w1.Message)}");
    Console.WriteLine($"回读 username        -> {r1}");
    Console.WriteLine($"更新为 demo2         -> {(u1.Ok ? "OK" : u1.Message)}");
    Console.WriteLine($"回读 username        -> {r2}");
    Console.WriteLine($"删除凭据             -> {(d1.Ok ? "OK" : d1.Message)}");
    Console.WriteLine($"删除分组             -> {(d2.Ok ? "OK" : d2.Message)}");

    var okAll = w1.Ok && r1 == "demo" && u1.Ok && r2 == "demo2" && d1.Ok && d2.Ok;
    Console.WriteLine(okAll ? "CRUD 全链路：通过" : "CRUD 全链路：失败");
    return okAll ? 0 : 1;
}

if (args[0] == "--remember-pwd" && args.Length > 2)
{
    var store = new ConfigStore();
    store.Load();
    var rec = store.Find(args[1]) ?? new DeviceRecord { Port = args[1], Name = "ArchivumU" };
    rec.PasswordEnabled = true;
    rec.ObfuscatedPassword = ConfigStore.Obfuscate(args[2]);
    store.Upsert(rec);
    Console.WriteLine($"已记住 {args[1]} 的密码（{rec.ObfuscatedPassword}）");
    return 0;
}

if (args[0] == "--clear-cred")
{
    var dir = ConfigStore.Dir;
    foreach (var f in new[] { "credentials.json", "remember.json" })
    {
        var path = Path.Combine(dir, f);
        if (File.Exists(path)) File.Delete(path);
    }
    Console.WriteLine("已清除本机凭据");
    return 0;
}

var port = args[0];
var pwd = args.Length > 1 ? args[1] : null;

Console.WriteLine($"\n=== 2. 真机自检 @ {port} ===");

try
{
    using var s = await DeviceSession.HandshakeAsync(port);
    Console.WriteLine($"  握手成功：{s.Info?.Name} / {s.Info?.Firmware} / 协议 {s.ProtocolVersion}");

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var i2 = await DeviceApi.ReadInfoAsync(s);
    sw.Stop();
    Console.WriteLine($"  AT+INFO 耗时 {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"  INFO 原文：{i2?.Name} {i2?.Firmware} pwd={(i2?.PasswordEnabled)} blocks={i2?.BlockCount} keys={i2?.KeyCount} enc={i2?.Encryption} total={i2?.TotalSize}");

    if (i2 is { PasswordEnabled: true } && !s.IsAuthorized)
    {
        if (string.IsNullOrEmpty(pwd))
        {
            Console.WriteLine("  [!] 设备已启用密码，未提供密码，后续读写会返回 ERR+3");
        }
        else
        {
            var r = await DeviceApi.VerifyPasswordAsync(s, pwd);
            Console.WriteLine($"  密码验证：{(r.Ok ? "通过" : "失败 " + r.Message)}");
        }
    }

    sw.Restart();
    var c = await DeviceApi.ReadCapacityAsync(s);
    sw.Stop();
    Console.WriteLine($"  AT+GET+SIZE {sw.ElapsedMilliseconds} ms -> total={c?.Total} used={c?.Used} free={c?.Free}");

    sw.Restart();
    var bl = await DeviceApi.ReadBlocksAsync(s);
    sw.Stop();
    Console.WriteLine($"  AT+GET+ALL+BLOCK {sw.ElapsedMilliseconds} ms -> {bl.Count} 个分组");
    foreach (var b in bl)
        Console.WriteLine($"    #{b.Id} {b.Name}  ({b.Count} 条)");

    foreach (var b in bl)
    {
        foreach (var kv in b.Items)
        {
            var v = await DeviceApi.ReadValueAsync(s, b.Id, kv.Key);
            Console.WriteLine($"    READ {b.Name}/{kv.Key} -> {(v == null ? "(失败)" : v)}");
            break;
        }
        break;
    }
}
catch (Exception ex)
{
    Console.WriteLine($"  [FAIL] 真机测试异常：{ex.GetType().Name}: {ex.Message}");
    fail++;
}

Console.WriteLine($"\n结果：{pass} 通过 / {fail} 失败");
return fail == 0 ? 0 : 1;
