# -*- coding: utf-8 -*-
"""把九个弹窗的静态文案接入 i18n。运行一次后即可删除。"""
import os, re

VIEWS = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                     "..", "upper_computer_software", "ArchivumU_v2", "Views")
os.chdir(VIEWS)

def B(k):
    return '{Binding [' + k + '], Source={x:Static loc:I18nSource.Instance}}'

def ensure_loc(s):
    if 'xmlns:loc="using:ArchivumU_v2.Services"' not in s:
        s = s.replace('xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"',
                      'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"\n        xmlns:loc="using:ArchivumU_v2.Services"', 1)
    return s

def patch_xaml(fname, pairs):
    path = fname + ".axaml"
    s = open(path, encoding="utf-8").read()
    s = ensure_loc(s)
    miss = []
    for a, b in pairs:
        if a not in s:
            miss.append(a[:50])
            continue
        s = s.replace(a, b)
    open(path, "w", encoding="utf-8").write(s)
    print(f"{fname}.axaml  missing={len(miss)}")
    for m in miss: print("   MISS:", m)

def patch_cs(fname, pairs):
    path = fname + ".axaml.cs"
    s = open(path, encoding="utf-8").read()
    if "using ArchivumU_v2.Services;" not in s:
        s = s.replace("using Avalonia.Controls;",
                      "using Avalonia.Controls;\nusing ArchivumU_v2.Services;", 1)
    miss = []
    for a, b in pairs:
        if a not in s:
            miss.append(a[:50])
            continue
        s = s.replace(a, b)
    open(path, "w", encoding="utf-8").write(s)
    print(f"{fname}.cs  missing={len(miss)}")
    for m in miss: print("   MISS:", m)

# ================= InitDeviceWindow =================
patch_xaml("InitDeviceWindow", [
 ('Text="初始化设备"', 'Text="' + B("Init.Title") + '"'),
 ('Text="这台设备还没有初始化。初始化会清空两片存储芯片（约 4 秒），之后才能创建分组与凭据。"',
  'Text="' + B("Init.LeadNew") + '"'),
 ('Text="⚠ 初始化会抹掉设备上所有已有数据，且不可恢复。"', 'Text="' + B("Init.Warn") + '"'),
 ('Text="设备名称"', 'Text="' + B("Init.DeviceName") + '"'),
 ('Watermark="例如：我的保险库（最多 17 字节）"', 'Watermark="' + B("Init.NameWatermark") + '"'),
 ('Text="设备密码（可留空）"', 'Text="' + B("Init.Password") + '"'),
 ('Text="确认密码"', 'Text="' + B("Init.ConfirmPassword") + '"'),
 ('Watermark="不填 = 不启用密码"', 'Watermark="' + B("Init.PwdWatermark") + '"'),
 ('Watermark="再输入一次"', 'Watermark="' + B("Init.PwdWatermark2") + '"'),
 ('Text="加密算法（加密在上位机执行，设备只存密文）"', 'Text="' + B("Init.AlgoLabel") + '"'),
 ('Text="0x50 配置/索引片容量"', 'Text="' + B("Init.Cap0Label") + '"'),
 ('Text="0x51 数据片容量"', 'Text="' + B("Init.Cap1Label") + '"'),
 ('Content="取消"', 'Content="' + B("Common.Cancel") + '"'),
 ('Content="开始初始化"', 'Content="' + B("Init.Btn") + '"'),
])

# CapHint 在 InitDeviceWindow.axaml 里是多行 Text 属性 —— 单独处理
s = open("InitDeviceWindow.axaml", encoding="utf-8").read()
m = re.search(r'Text="0x50（配置片）[^"]*"', s)
if m:
    s = s.replace(m.group(0), 'Text="' + B("Init.CapHint") + '"', 1)
    open("InitDeviceWindow.axaml", "w", encoding="utf-8").write(s)
    print("CapHint replaced")
else:
    print("CapHint not found in axaml (may already be replaced)")

patch_cs("InitDeviceWindow", [
 ('Title = "重新初始化设备";', 'Title = I18n.T("Init.ReinitTitle");'),
 ('HeaderText.Text = "重新初始化设备";', 'HeaderText.Text = I18n.T("Init.ReinitTitle");'),
 ('HeaderText.Text = "初始化设备";', 'HeaderText.Text = I18n.T("Init.Title");'),
 ('OkButton.Content = "开始重新初始化";', 'OkButton.Content = I18n.T("Init.ReinitButton");'),
 ('"24C64 · 8KB（默认）",', '"24C64 · 8KB" + I18n.T("Init.Default"),'),
 ('ShowError("请输入设备名称");', 'ShowError(I18n.T("Init.ErrNameEmpty"));'),
 ('ShowError("设备名称不能包含 + 号");', 'ShowError(I18n.T("Init.ErrNamePlus"));'),
 ('ShowError("设备名称最多 17 字节");', 'ShowError(I18n.T("Init.ErrNameLen"));'),
 ('ShowError("两次输入的密码不一致");', 'ShowError(I18n.T("Init.ErrPwdMismatch"));'),
 ('ShowError("设备密码至少 4 位（建议 6 位以上）");', 'ShowError(I18n.T("Init.ErrPwdMin"));'),
 ('ShowError("设备密码最多 32 字节");', 'ShowError(I18n.T("Init.ErrPwdMax"));'),
 ('ShowError("请选择两片存储芯片的容量");', 'ShowError(I18n.T("Init.ErrCap"));'),
 ('ShowError("请选择加密算法");', 'ShowError(I18n.T("Init.ErrAlgo"));'),
 ('ShowError("选择加密算法时必须设置设备密码（密码同时作为加密密钥的种子）");',
  'ShowError(I18n.T("Init.ErrAlgoNeedPwd"));'),
 ('ShowError("当前固件不支持 AES-GCM（需要 2.2.0 / P2.2 及以上），请先升级固件或改选其它算法");',
  'ShowError(I18n.T("Init.ErrGcmFw"));'),
])

# LeadText 的两行拼接（reinit 分支）单独处理
s = open("InitDeviceWindow.axaml.cs", encoding="utf-8").read()
if 'I18n.T("Init.LeadReinit")' not in s:
    import re as _re
    m = _re.search(r'LeadText\.Text = "会清空设备上的全部分组与凭据[^;]*;', s, _re.S)
    if m:
        s = s.replace(m.group(0), 'LeadText.Text = I18n.T("Init.LeadReinit");', 1)
        open("InitDeviceWindow.axaml.cs", "w", encoding="utf-8").write(s)
        print("LeadReinit replaced")
    else:
        print("LeadReinit pattern not found")

# LeadNew 在 axaml 里已由绑定处理；确认 LeadText 默认值在 cs 里也换掉
s = open("InitDeviceWindow.axaml.cs", encoding="utf-8").read()
if 'LeadText.Text = "这台设备还没有初始化' in s:
    import re as _re
    m = _re.search(r'LeadText\.Text = "这台设备还没有初始化[^;]*;', s, _re.S)
    if m:
        s = s.replace(m.group(0), 'LeadText.Text = I18n.T("Init.LeadNew");', 1)
        open("InitDeviceWindow.axaml.cs", "w", encoding="utf-8").write(s)
        print("LeadNew replaced")

# ================= CloneWindow =================
patch_xaml("CloneWindow", [
 ('Text="克隆设备"', 'Text="' + B("Clone.Title") + '"'),
 ('Text="把源设备的分组与凭据逐条复制到目标设备。值通过 RAW（十六进制字节）写入，\'+\'、\',\' 等字符不会被协议改写；目标已有同名分组时复用并增量写入。"',
  'Text="' + B("Clone.Desc") + '"'),
 ('Text="源设备（当前选中）"', 'Text="' + B("Clone.SourceLabel") + '"'),
 ('Text="源设备必须已解锁"', 'Text="' + B("Clone.SourceMustUnlock") + '"'),
 ('Text="目标端口"', 'Text="' + B("Clone.TargetPort") + '"'),
 ('Watermark="目标设备密码（若已启用）"', 'Watermark="' + B("Clone.TargetPwdWatermark") + '"'),
 ('Text="选择目标端口后点击「开始克隆」"', 'Text="' + B("Clone.Hint") + '"'),
 ('Content="关闭"', 'Content="' + B("Clone.BtnClose") + '"'),
 ('Content="开始克隆"', 'Content="' + B("Clone.BtnStart") + '"'),
])
patch_cs("CloneWindow", [
 ('"（未选择设备）"', 'I18n.T("Clone.NoDeviceSelected")'),
 ('"没有发现可用的目标串口"', 'I18n.T("Clone.NoTarget")'),
 ('"请先选择目标端口"', 'I18n.T("Clone.SelectTargetFirst")'),
 ('"正在克隆，请勿拔线…"', 'I18n.T("Clone.InProgress")'),
 ('"克隆完成"', 'I18n.T("Clone.Done")'),
 ('"克隆结束，存在失败项（见日志）"', 'I18n.T("Clone.DoneWithFail")'),
 ('"克隆异常"', 'I18n.T("Clone.Failed")'),
])

# ================= ConfirmWindow =================
patch_xaml("ConfirmWindow", [
 ('Text="确认操作"', 'Text="' + B("Confirm.DefaultTitle") + '"'),
 ('Content="取消"', 'Content="' + B("Common.Cancel") + '"'),
 ('Content="确定"', 'Content="' + B("Common.OK") + '"'),
])
patch_cs("ConfirmWindow", [
 ('this("确认操作", "", "确定")', 'this(I18n.T("Confirm.DefaultTitle"), "", I18n.T("Common.OK"))'),
 ('string okText = "确定"', 'string okText = ""'),
])

# ConfirmWindow 默认参数处理：改为 null 并在构造里回退
s = open("ConfirmWindow.axaml.cs", encoding="utf-8").read()
s = s.replace('string okText = "")', 'string okText = null)')
if 'okText ??= I18n.T("Common.OK");' not in s:
    s = s.replace('InitializeComponent();',
                  'okText ??= I18n.T("Common.OK");\n        InitializeComponent();', 1)
open("ConfirmWindow.axaml.cs", "w", encoding="utf-8").write(s)

# ================= BlockEditWindow =================
patch_xaml("BlockEditWindow", [
 ('Text="新建分组"', 'Text="' + B("Block.TitleNew") + '"'),
 ('Text="分组就是设备上的一个「块」，用来归类一组凭据（例如：邮箱 / 银行 / 工作）。"',
  'Text="' + B("Block.Desc") + '"'),
 ('Text="分组名称"', 'Text="' + B("Block.NameLabel") + '"'),
 ('Watermark="最多 20 字节，不要包含 + 号"', 'Watermark="' + B("Block.NameWatermark") + '"'),
 ('Content="取消"', 'Content="' + B("Common.Cancel") + '"'),
 ('Content="确定"', 'Content="' + B("Common.OK") + '"'),
])
patch_cs("BlockEditWindow", [
 ('this("新建分组", "")', 'this(I18n.T("Block.TitleNew"), "")'),
 ('ShowError("请输入分组名称");', 'ShowError(I18n.T("Block.ErrEmpty"));'),
 ('ShowError("分组名不能包含 + 号（协议分隔符）");', 'ShowError(I18n.T("Block.ErrPlus"));'),
 ('ShowError("分组名最多 20 字节（UTF-8 下约 6 个汉字）");', 'ShowError(I18n.T("Block.ErrLen"));'),
])

# BlockEditWindow 标题参数化（调用方传中文"新建分组"）→ 调用点传 key
s = open("BlockEditWindow.axaml.cs", encoding="utf-8").read()
if 'HeaderText.Text = _title;' not in s:
    print("NOTE: BlockEditWindow header pattern needs manual check")

# ================= KeyEditWindow =================
patch_xaml("KeyEditWindow", [
 ('Text="所属分组：—"', 'Text="' + B("KeyEdit.BlockHint").replace("{0}", "—").replace("[KeyEdit.BlockHint]", "[KeyEdit.BlockHint]") + '"'),
 ('Text="凭据名（账号 / 用途）"', 'Text="' + B("KeyEdit.KeyLabel") + '"'),
 ('Watermark="例如：gmail / 招商银行 / GitHub"', 'Watermark="' + B("KeyEdit.KeyWatermark") + '"'),
 ('Text="值（密码 / 备注）"', 'Text="' + B("KeyEdit.ValueLabel") + '"'),
 ('Content="显示明文"', 'Content="' + B("KeyEdit.ShowPlain") + '"'),
 ('Watermark="内容会以明文存储在设备中"', 'Watermark="' + B("KeyEdit.ValueWatermark") + '"'),
 ('Content="取消"', 'Content="' + B("Common.Cancel") + '"'),
 ('Content="保存"', 'Content="' + B("Settings.Btn.Save") + '"'),
])
patch_cs("KeyEditWindow", [
 ('HeaderText.Text = _isEdit ? "编辑凭据" : "新建凭据";',
  'HeaderText.Text = I18n.T(_isEdit ? "KeyEdit.TitleEdit" : "KeyEdit.TitleNew");'),
 ('ShowError("凭据名不能为空");', 'ShowError(I18n.T("KeyEdit.ErrKeyEmpty"));'),
 ('ShowError("凭据名不能包含 + 号");', 'ShowError(I18n.T("KeyEdit.ErrKeyPlus"));'),
])

# KeyEditWindow BlockHint 动态拼接
s = open("KeyEditWindow.axaml.cs", encoding="utf-8").read()
import re as _re2
m = _re2.search(r'BlockHint\.Text = \$"所属分组：\{[^}]+\}";', s)
if m:
    s = s.replace(m.group(0), 'BlockHint.Text = I18n.T("KeyEdit.BlockHint", (targetBlock ?? blockName));', 1)
    open("KeyEditWindow.axaml.cs", "w", encoding="utf-8").write(s)
    print("BlockHint replaced")
else:
    print("BlockHint pattern not found")

# ================= HistoryWindow =================
patch_xaml("HistoryWindow", [
 ('Text="历史设备"', 'Text="' + B("History.Title") + '"'),
 ('Text="这里是曾经识别过的设备（按端口记录）。端口号可能会变（换 USB 口会变成 COM6 等），以设备名为准。"',
  'Text="' + B("History.Desc") + '"'),
 ('Text="选中一条记录后可连接或删除记录"', 'Text="' + B("History.Hint") + '"'),
 ('Content="删除记录"', 'Content="' + B("History.BtnDelete") + '"'),
 ('Content="连接"', 'Content="' + B("History.BtnConnect") + '"'),
])
patch_cs("HistoryWindow", [
 ('"还没有历史记录"', 'I18n.T("History.Empty")'),
 ('"请先选中一条记录"', 'I18n.T("History.SelectFirst")'),
 ('"记录已删除"', 'I18n.T("History.Deleted")'),
])
s = open("HistoryWindow.axaml.cs", encoding="utf-8").read()
m = _re2.search(r'\$"共 \{_items\.Count\} 条记录"', s)
if m:
    s = s.replace(m.group(0), 'I18n.T("History.Count", _items.Count)', 1)
    open("HistoryWindow.axaml.cs", "w", encoding="utf-8").write(s)
    print("History.Count replaced")

# ================= PortPickerWindow =================
patch_xaml("PortPickerWindow", [
 ('Text="手动连接"', 'Text="' + B("PortPicker.Title") + '"'),
 ('Text="插入设备后通常会自动识别。若自动识别没有反应（例如设备刚重启、端口被 STC-ISP 短暂占用），可以在这里手工指定端口。"',
  'Text="' + B("PortPicker.Desc") + '"'),
 ('Text="可用串口"', 'Text="' + B("PortPicker.Available") + '"'),
 ('Content="重新扫描"', 'Content="' + B("PortPicker.BtnRescan") + '"'),
 ('Text="选择端口后点击「连接」"', 'Text="' + B("PortPicker.Hint") + '"'),
 ('Content="取消"', 'Content="' + B("Common.Cancel") + '"'),
 ('Content="连接"', 'Content="' + B("PortPicker.BtnConnect") + '"'),
])

# ================= UnlockWindow =================
patch_xaml("UnlockWindow", [
 ('Text="ArchivumU · 密钥保险库"', 'Text="' + B("Unlock.Brand") + '"'),
 ('Text="请输入本机访问口令"', 'Text="' + B("Unlock.Title") + '"'),
 ('Text="这是打开上位机本身的本机口令，与设备密码相互独立。"', 'Text="' + B("Unlock.Desc") + '"'),
 ('Watermark="访问口令（至少 6 位）"', 'Watermark="' + B("Unlock.Watermark") + '"'),
 ('Watermark="再次输入口令"', 'Watermark="' + B("Unlock.Watermark2") + '"'),
 ('Content="本机记住 30 天，不再询问"', 'Content="' + B("Unlock.Remember") + '"'),
 ('Content="解锁"', 'Content="' + B("Unlock.Btn") + '"'),
])

# Forgot 提示是多行 Text 属性
s = open("UnlockWindow.axaml", encoding="utf-8").read()
m = _re2.search(r'Text="忘记口令\？[^"]*"', s)
if m:
    s = s.replace(m.group(0), 'Text="' + B("Unlock.Forgot") + '"', 1)
    open("UnlockWindow.axaml", "w", encoding="utf-8").write(s)
    print("Forgot replaced")

# ================= PasswordPromptWindow =================
patch_xaml("PasswordPromptWindow", [
 ('Text="输入设备密码"', 'Text="' + B("Pwd.Title") + '"'),
 ('Text="这台设备启用了密码保护。密码用于设备端 FeatTag 摘要校验，不保存在上位机（除非勾选记住）。"',
  'Text="' + B("Pwd.Desc") + '"'),
 ('Watermark="设备密码"', 'Watermark="' + B("Pwd.Watermark") + '"'),
 ('Content="记住这台设备的密码（本机弱混淆保存）"', 'Content="' + B("Pwd.Remember") + '"'),
 ('Content="取消"', 'Content="' + B("Common.Cancel") + '"'),
 ('Content="验证"', 'Content="' + B("Pwd.BtnVerify") + '"'),
])
patch_cs("PasswordPromptWindow", [
 ('ErrorText.Text = "请输入密码";', 'ErrorText.Text = I18n.T("Pwd.ErrEmpty");'),
])

# ================= BackupExportWindow 错误文案 =================
patch_cs("BackupExportWindow", [
 ('ShowError("备份密码至少 6 位 —— 它是唯一的保护，太短容易被暴力破解");',
  'ShowError(I18n.T("Backup.ErrMinLen"));'),
 ('ShowError("两次输入的密码不一致");', 'ShowError(I18n.T("Backup.ErrMismatch"));'),
])

print("ALL DONE")
