# ArchivumU v2 · 密钥保险库（上位机）

V1 原样保留（`../ArchivumU/`），本目录是**全新重写**的 V2，可与 V1 同时存在、互不影响。

V1 的核心毛病（列表不刷新、回包错位、波特率写死、串口片选、块列表解析失败……）在 V2 里是**从设计上规避**的，不是打补丁。

---

## 1. V2 做了什么

### 1.1 设备接入
- **后台常驻 + 托盘常驻**：`ShutdownMode = OnExplicitShutdown`，关窗口只是隐藏，托盘图标一直活着。
- **自动发现**：每 1.5 秒扫一次串口，新端口自动握手（`AT+VERSION` + `AT+INFO`），确认是 ArchivumU 才加入列表；探测失败 12 秒后重试（设备可能正在重启或被 STC-ISP 短暂占用）。
- **通知**：接入 / 断开 / 操作失败都会弹右下角通知（仿 Win11 样式，自绘，**不依赖任何额外包**——Avalonia 11 的 `TrayIcon` 已移除气泡通知 API）。
- **托盘右键菜单**直接列出「已连接设备」，点一条就唤出主窗口并选中该设备。
- **手动连接**与**历史设备**都保留：自动识别失败时仍可指定端口。

### 1.2 主界面
- 左侧设备列表（状态点 + 连接状态 + 端口），右侧三段式：
  1. 设备头（名称 / 加密标记 / 固件版本 / 刷新 / 解锁 / 初始化 / 断开）
  2. **容量占用卡片**：使用率百分比、已用 / 空闲 / 总容量 / 分组数 + 进度条 + 设备概况 chips
  3. 分组列表 + 凭据表格（搜索、显示/隐藏、复制、编辑、删除）
- 未初始化设备会显示「初始化设备」按钮，引导完成 `AT+INIT`。
- 空状态、锁定状态、加载状态都有明确提示，不再出现「提示成功但列表空白」。

### 1.3 本机访问凭证（「简易用户密钥凭证」）
- 首次启动设置一个**本机访问口令**（≥6 位），PBKDF2-SHA256（12 万轮）派生后存 `%AppData%/ArchivumU_v2/credentials.json`，**不存明文**。
- 默认「本机记住 30 天」，用 HMAC 令牌免密进入；忘记口令删除该文件即可重设（设备数据不受影响）。
- **与设备密码相互独立**：设备密码由设备端 FeatTag 校验，用于解锁设备；本机口令只保护上位机。
- 设备密码可选「记住」（本机弱混淆，仅防肩窥，换机器需重新输入）。

### 1.4 响应速度
- 串口会话**常驻复用**（不再每条命令开关端口），所有命令经 `SemaphoreSlim` 串行化。
- 收包规则：**必须收到完整协议终止行**（`DATA+/ERR+/INFO+/RESULT+/AUTH+/USAGE+/VERSION+`）才结束；无正文时最多等待超时，不会拿半行就返回。
- 实测（V1.0.12 固件，COM5）：`AT+INFO` 202 ms、`AT+GET+SIZE` 106 ms、`AT+GET+ALL+BLOCK` 310 ms。
- 凭据的值默认只读列表里的占位，**点「显示 / 复制」时才读权威值**（`AT+READ+KEY`），避免一次性拉全量。

---

## 2. 目录结构

```
ArchivumU_v2/
├─ App.axaml(.cs)            应用入口：解锁窗口 → 主窗口 + 托盘
├─ AppServices.cs            单例服务容器（配置 / 监听 / 托盘 / 通知 / VM）
├─ Program.cs                Avalonia 启动
├─ Assets/app.ico(.png)      图标（脚本生成）
├─ Models/
│  └─ ProtocolModels.cs      DeviceInfo / BlockInfo / KeyValueItem / OpResult
├─ Services/
│  ├─ Protocol.cs            ★ 协议抽象 IDeviceProtocol + ProtocolV1 + ProtocolV2(预留)
│  ├─ DeviceSession.cs       串口会话（115200 8N1，收包/超时/清洗）
│  ├─ DeviceApi.cs           业务动作（读信息/容量/块、读写删凭据、鉴权、初始化）
│  ├─ DeviceMonitor.cs       热插拔轮询 + 握手 + 断开检测
│  ├─ ConfigStore.cs         config.json（设备历史、设置、弱混淆口令）
│  ├─ AccessGuard.cs         本机访问凭证（PBKDF2 + 记住令牌）
│  ├─ ToastService.cs        右下角通知（INotifier 实现）
│  ├─ TrayService.cs         托盘图标 + 原生菜单
│  └─ INotifier.cs           通知抽象
├─ ViewModels/
│  ├─ MainViewModel.cs       设备/分组/凭据/状态/业务编排
│  ├─ DeviceViewModel.cs     单个设备（容量、状态、计数）
│  ├─ BlockViewModel.cs      分组
│  └─ KeyEntryViewModel.cs   凭据（遮罩/显示/长度）
├─ Views/
│  ├─ MainWindow.axaml(.cs)  主界面
│  ├─ UnlockWindow           本机口令（设置/解锁）
│  ├─ InitDeviceWindow       初始化设备
│  ├─ BlockEditWindow        新建/重命名分组
│  ├─ KeyEditWindow          新建/编辑凭据
│  ├─ PasswordPromptWindow   设备密码
│  ├─ PortPickerWindow       手动连接
│  ├─ HistoryWindow          历史设备
│  ├─ ConfirmWindow          通用确认
│  └─ ToastWindow            通知弹窗
└─ Styles/Theme.axaml        深色主题（颜色 + 控件样式）
```

---

## 3. 构建（**本机必读**）

本机 `dotnet restore` 有一个 NuGet 环境问题，任何新工程都会报：

```
error : Value cannot be null. (Parameter 'path1')
```

V1 也一样（所以 V1 的构建命令一直是 `dotnet build --no-restore`）。V2 的处理方式是**复用 V1 已还原好的 `obj` 产物**：

```bat
build.cmd
```

等价的命令：

```powershell
cd ArchivumU_v2
copy ..\ArchivumU\obj\project.assets.json        obj\
copy ..\ArchivumU\obj\project.nuget.cache        obj\
copy ..\ArchivumU\obj\ArchivumU.csproj.nuget.g.props    obj\ArchivumU_v2.csproj.nuget.g.props
copy ..\ArchivumU\obj\ArchivumU.csproj.nuget.g.targets  obj\ArchivumU_v2.csproj.nuget.g.targets
dotnet build ArchivumU_v2.csproj --no-restore
```

> 如果以后修好了 NuGet（例如重装 SDK / 换机器），直接 `dotnet restore` 即可，V2 的 `PackageReference` 与 V1 完全一致。
> **在 VS/Rider 里直接 F5 会先触发 restore 并失败**——请先跑一次 `build.cmd`，或用 `dotnet run --no-restore`。

产物：`bin/Debug/net8.0/ArchivumU_v2.exe`

---

## 4. 协议自检工具

`../ArchivumU_v2.ProtocolTest/` 是控制台工程，**直接编译 V2 的 `Protocol.cs` / `DeviceSession.cs` / `DeviceApi.cs`**，所以测的就是实际代码。

```powershell
cd ..\ArchivumU_v2.ProtocolTest
dotnet build pt.csproj --no-restore
dotnet run --project pt.csproj --no-build                 # 纯解析单测（18 条）
dotnet run --project pt.csproj --no-build -- COM5 508324  # 真机全流程
dotnet run --project pt.csproj --no-build -- --setup-cred 123456   # 预置本机口令
dotnet run --project pt.csproj --no-build -- --clear-cred          # 清除本机口令
```

2026-12-12 实测（V1.0.12 固件）：

```
握手成功：ArchivumU / V1.0.12 / 协议 P1.0
AT+INFO 202 ms  -> pwd=True blocks=1 keys=2 enc=AES total=16384
密码验证：通过（508324）
AT+GET+SIZE 106 ms -> total=8192 used=131 free=8061
AT+GET+ALL+BLOCK 310 ms -> 1 个分组  #1 Bilibili (2 条)
READ Bilibili/password -> 320724fuck
18 通过 / 0 失败
```

> `508324` 只是**当前这台调试设备**的密码，没有硬编码在代码里，仅用于测试。

---

## 5. 为下位机重构预留的接口

`Services/Protocol.cs`：

```csharp
public interface IDeviceProtocol     // 指令构造 + 回包解析，纯函数
{
    string Id { get; }
    string BuildInfo();
    string BuildAllBlocks();
    ...
    DeviceInfo? ParseInfo(string raw);
    IReadOnlyList<BlockInfo> ParseBlocks(string raw);
}

public sealed class ProtocolV1 : IDeviceProtocol { ... }   // 当前 AT 文本协议
public sealed class ProtocolV2 : IDeviceProtocol { ... }   // 占位：二进制帧协议
public static class ProtocolRegistry { ... }               // 按 AT+VERSION 的 P1.0/P2.0 解析
```

固件重构后要做的事只有三件：

1. 在 `ProtocolV2` 里实现各 `Build*/Parse*`（目前全部 `throw NotSupportedException`，类注释里写了计划中的能力：二进制帧 + 长度/CRC、`AT+READ+CHUNK` 分块流、真正 `DEFRAG`、加密元数据随记录返回、批量写入流式确认）；
2. `DeviceSession` 增加一个二进制收发方法（`IDeviceLink` 已把「发命令」抽象出来）；
3. `ProtocolRegistry.Resolve()` 允许返回 V2。

**ViewModel 与 UI 不需要改任何一行。**

---

## 6. 已知限制（沿袭固件现状）

| 限制 | 原因 | 处理 |
| --- | --- | --- |
| 值里不能有 `+` | `+` 是协议分隔符 | V2 写入时自动替换成全角 `＋` 并提示 |
| 值里逗号会导致「列表显示条数」偏多 | `GET+ALL+BLOCK` 用逗号分隔 | 列表只作展示；显示/复制/编辑走 `AT+READ+KEY` 取权威值 |
| 删除分组/凭据不回收空间 | 固件未实现 `DEFRAG` | 只能 `AT+INIT` 重置，已在删除确认框里说明 |
| 加密只是标签 | 固件不做加解密 | 与既定架构一致：上位机负责加解密（尚未接线，见待办） |
| 单条记录 ≤ 64 字节 | 固件 `CMD_AppendKvRecord` 限制 | 超长内容需拆分 |

## 7. P2.0 二进制协议 + 低级加密（2026-12-12 本轮）

固件已升级到 `V2.0.0 / P2.0 / S2.0`（全二进制帧），上位机同步落地：

| 文件 | 作用 |
| --- | --- |
| `Services/P2Frame.cs` | 帧格式 `A5 5A | LEN | SEQ | CMD | payload | CRC16`、状态码、CRC-16/MODBUS |
| `Services/BinaryApi.cs` | 20 条命令的业务封装（Info/Capacity/Blocks/KV/Init/Format…） |
| `Services/LowCrypto.cs` | 凯撒 / XOR / RC4 的「自描述信封」加解密 |
| `Services/DeviceApi.cs` | 按 `IsBinary` 自动分派 V1 文本 / V2 二进制 |

### 7.1 已连通并真机验证

```
协议 P2.0 · 初始化=True
解锁: 通过
建组: id=1
写值: OK
读回(解密): alice
原始字节: 17 字节, 首字节=0x9A, 信封=True
列表: 1 条  - user len=17 enc=True mtime=2026-12-12 17:31
更新: OK → 读回 bob-中文
容量: total=8192 used=61 free=8131
加密切片：通过

格式化前: 分组=1 INFO(块=1,键=1) used=61
格式化: OK
格式化后: 分组=0 INFO(块=0,键=0) used=0 名=ArchivumU 密码=True 算法=RC4
格式化一致性：通过
```

加密算法自检 **14/14 通过**（三种算法往返、错误密码拒绝、700 字节分块、明文不误判）。

### 7.2 界面新增

* 初始化窗口：0x50 / 0x51 **分别选择芯片容量**（24C32…24C512），并注明
  24C1024 需要 17 位地址、当前驱动只支持 16 位，故不提供；
* 加密算法下拉只列**真正可用**的三项（凯撒 / XOR / RC4），选加密时强制要求填密码；
* 分组列表显示「上次打开」时间；凭据行显示「字节数 · 加密 · 最后修改时间」；
* 格式化 / 初始化后先 `ClearDataView()` 再重建，彻底消除旧分组、旧容量、旧时间残留；
* 单实例互斥（`Global\ArchivumU_v2_SingleInstance`），防止多开抢串口导致「一直未连接」。

### 7.3 加密的边界（请如实告知使用者）

凯撒 / XOR / RC4 **不是安全加密**：口令熵低、无完整性校验，仅防随手窥探。
真安全需要 AES-GCM + PBKDF2 + 强口令，且固件需要把 nonce/tag 随 `0x32` 返回（V2.1）。

### 7.4 格式化 vs 重新初始化（**两者不是一回事**）

| 操作 | 命令 | 清数据 | 改名称 | 改密码 | 改加密算法 | 芯片容量 |
| --- | --- | --- | --- | --- | --- | --- |
| 格式化数据 | `0x51 FORMAT` | ✅ | ❌ | ❌ | ❌ | 不动 |
| 重新初始化 | `0x50 INIT` | ✅ | ✅ | ✅ | ✅ | 锁定为当前值 |

固件的 FORMAT 只清数据区，设备名称、密码摘要（`C_PWD`）和 `enc` 都留在配置区。
所以「格式化」之后**既改不了密码，也换不了加密方式**——这就是为什么「更多」菜单里
必须同时有「重新初始化」：

* **想改密码 / 换加密 / 解除加密** → 用「重新初始化（可改密码/加密）…」；
* **只想清空数据、保留身份** → 用「格式化数据（保留密码与加密）」。

重新初始化要求设备**已解锁**（固件 `cmd_init` 在 `F_INIT && F_PWD_AUTH && !g_authed`
时返回 `ST_NOT_AUTH`），并且会锁死两个芯片容量下拉——芯片是焊死的，改这个只会让
分区算错、把数据写到越界地址。

### 7.5 已知取舍

* V2 的 `KV_LIST` 只回结构不回值 → 列表先显示「长度 + 遮罩」，点「显示」才读明文；
* 克隆时**读源解密、按目标算法重新加密**（密文不跟着盐跨设备走）；
* 设备端加密算法只能在 INIT / `0x06 CONFIG_ENC`（要求无数据）时改，界面暂未开放改算法入口。

### 待办（下一步建议）
1. **加密接线**：按既定架构（上位机加解密 + 下位机只存密文），推荐方案 B——`IV(16B)+TAG(16B)+密文` 拼成 HEX 存进现有 `AT+WRITE+RAW`，固件零改动（方案 A「记录头存 IV/TAG」实测 +1275 字节，16.9KB Flash 装不下）。
2. 固件 `AT+DEFRAG`（空间回收）。
3. `AT+READ+BLOCK` 与 `GET+ALL+BLOCK` 回包格式统一。
4. 开机自启（`HKCU\...\Run`）与「启动时最小化」联动。
