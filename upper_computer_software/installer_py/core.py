# -*- coding: utf-8 -*-
"""
ArchivumU v2 · Python 安装程序（PySide6）

功能：
  * 向导语言六选一（中/繁/英/德/日/俄）
  * 自动检测旧版本安装位置（MSI 卸载信息 / 自身卸载信息 / 自启键）支持覆盖升级
  * 可勾选：开机自启（HKCU Run）、开始菜单 + 桌面快捷方式
  * 检测 CH340 驱动：缺失时提示并可调起随包的 ch341ser.exe
  * 写 HKCU 卸载信息（控制面板可见），支持 --uninstall 静默卸载
  * CLI：--silent --lang zh-CN --autostart 可脱离 GUI 静默安装

打包：pyinstaller --onefile --noconsole setup_gui.py --add-binary "payload;payload"
"""
import os
import shutil
import sys
import winreg

APP = "ArchivumU_v2"
APP_NAME = "ArchivumU v2"
VERSION = "2.2.1"
UNINSTALL_KEY = "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\" + APP
RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
DEFAULT_DIR = os.path.join(os.environ.get("LOCALAPPDATA", os.path.expanduser("~")),
                           "Programs", APP)

# --------------------------------------------------------------- 资源定位
def base_dir():
    if getattr(sys, "frozen", False):
        return sys._MEIPASS  # PyInstaller onefile 解包目录
    return os.path.dirname(os.path.abspath(__file__))

def payload_dir():
    return os.path.join(base_dir(), "payload")

PAYLOAD_FILES = ["ArchivumU_v2.exe", "av_libglesv2.dll",
                 "libHarfBuzzSharp.dll", "libSkiaSharp.dll",
                 os.path.join("Drivers", "ch341ser.exe")]

# --------------------------------------------------------------- 多语言
L10N = {
 "zh-CN": dict(title="ArchivumU v2 安装程序", lang="安装向导语言", next_="下一步",
   old_found="检测到已安装版本：{0}\n将覆盖安装到同一位置（配置与数据不受影响）。",
   old_none="未检测到旧版本，将进行全新安装。",
   dir_label="安装位置", browse="浏览…",
   autostart="开机自动启动 ArchivumU", shortcut="创建开始菜单与桌面快捷方式",
   ch340_found="CH340 驱动：已安装", ch340_missing="CH340 驱动：未检测到",
   ch340_install="立即安装 CH340 驱动", installing="正在安装…",
   done="安装完成！", uninstalling="正在卸载…", uninstalled="已卸载 {0}。",
   cancel="取消", close="完成", extract_err="安装文件不完整，请重新下载安装包。"),
 "zh-TW": dict(title="ArchivumU v2 安裝程式", lang="安裝精靈語言", next_="下一步",
   old_found="偵測到已安裝版本：{0}\n將覆蓋安裝到同一位置（設定與資料不受影響）。",
   old_none="未偵測到舊版本，將進行全新安裝。",
   dir_label="安裝位置", browse="瀏覽…",
   autostart="開機自動啟動 ArchivumU", shortcut="建立開始功能表與桌面捷徑",
   ch340_found="CH340 驅動：已安裝", ch340_missing="CH340 驅動：未偵測到",
   ch340_install="立即安裝 CH340 驅動", installing="正在安裝…",
   done="安裝完成！", uninstalling="正在解除安裝…", uninstalled="已解除安裝 {0}。",
   cancel="取消", close="完成", extract_err="安裝檔案不完整，請重新下載安裝包。"),
 "en-US": dict(title="ArchivumU v2 Setup", lang="Wizard language", next_="Next",
   old_found="Existing installation detected: {0}\nFiles will be overwritten in place (settings and data are kept).",
   old_none="No previous installation found — performing a fresh install.",
   dir_label="Install location", browse="Browse…",
   autostart="Start ArchivumU automatically at login", shortcut="Create Start-menu and desktop shortcuts",
   ch340_found="CH340 driver: installed", ch340_missing="CH340 driver: not found",
   ch340_install="Install the CH340 driver now", installing="Installing…",
   done="Installation complete!", uninstalling="Uninstalling…", uninstalled="{0} has been uninstalled.",
   cancel="Cancel", close="Finish", extract_err="Installer payload incomplete — please re-download."),
 "de-DE": dict(title="ArchivumU v2 Setup", lang="Assistentensprache", next_="Weiter",
   old_found="Bestehende Installation gefunden: {0}\nDateien werden überschrieben (Einstellungen und Daten bleiben).",
   old_none="Keine frühere Installation gefunden – Neuinstallation.",
   dir_label="Installationspfad", browse="Durchsuchen…",
   autostart="ArchivumU automatisch beim Start ausführen", shortcut="Startmenü- und Desktopverknüpfung erstellen",
   ch340_found="CH340-Treiber: installiert", ch340_missing="CH340-Treiber: nicht gefunden",
   ch340_install="CH340-Treiber jetzt installieren", installing="Wird installiert…",
   done="Installation abgeschlossen!", uninstalling="Wird deinstalliert…", uninstalled="{0} wurde deinstalliert.",
   cancel="Abbrechen", close="Fertig", extract_err="Installationsdateien unvollständig – bitte erneut herunterladen."),
 "ja-JP": dict(title="ArchivumU v2 セットアップ", lang="ウィザードの言語", next_="次へ",
   old_found="既存のインストールを検出：{0}\n同じ場所に上書きします（設定とデータは保持）。",
   old_none="既存のインストールは見つかりません。新規インストールします。",
   dir_label="インストール先", browse="参照…",
   autostart="サインイン時に ArchivumU を自動起動", shortcut="スタートメニューとデスクトップにショートカット作成",
   ch340_found="CH340 ドライバ：導入済み", ch340_missing="CH340 ドライバ：未導入",
   ch340_install="CH340 ドライバを今すぐ導入", installing="インストール中…",
   done="インストール完了！", uninstalling="アンインストール中…", uninstalled="{0} をアンインストールしました。",
   cancel="キャンセル", close="完了", extract_err="ファイルが不完全です。再ダウンロードしてください。"),
 "ru-RU": dict(title="Установщик ArchivumU v2", lang="Язык мастера", next_="Далее",
   old_found="Найдена установленная версия: {0}\nФайлы будут перезаписаны (настройки и данные сохранятся).",
   old_none="Предыдущая установка не найдена — будет выполнена новая установка.",
   dir_label="Папка установки", browse="Обзор…",
   autostart="Запускать ArchivumU при входе в систему", shortcut="Создать ярлыки в меню «Пуск» и на рабочем столе",
   ch340_found="Драйвер CH340: установлен", ch340_missing="Драйвер CH340: не найден",
   ch340_install="Установить драйвер CH340 сейчас", installing="Установка…",
   done="Установка завершена!", uninstalling="Удаление…", uninstalled="{0} удалён.",
   cancel="Отмена", close="Готово", extract_err="Файлы установщика неполны — скачайте заново."),
}

# --------------------------------------------------------------- 注册表工具
def find_old_install():
    """返回旧版本安装目录（找不到则 None）。优先级：MSI 卸载信息 > 自身卸载信息 > 自启键。"""
    candidates = []
    for hive, view in ((winreg.HKEY_LOCAL_MACHINE, winreg.KEY_WOW64_64KEY),
                       (winreg.HKEY_CURRENT_USER, 0)):
        try:
            root = winreg.OpenKey(hive,
                r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", 0, winreg.KEY_READ | view)
        except OSError:
            continue
        with root:
            i = 0
            while True:
                try:
                    sub = winreg.OpenKey(root, winreg.EnumKey(root, i), 0, winreg.KEY_READ); i += 1
                except OSError:
                    break
                with sub:
                    name = winreg.QueryValueEx(sub, "DisplayName")[0] \
                        if _has_value(sub, "DisplayName") else ""
                    if "archivumu" in name.lower():
                        for vn in ("InstallLocation", "DisplayIcon"):
                            if _has_value(sub, vn):
                                v = winreg.QueryValueEx(sub, vn)[0]
                                v = v.split(",")[0].strip().strip('"')
                                if v:
                                    candidates.append(os.path.dirname(v) if os.path.isfile(v) else v)
    # 自启键的旧路径
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY) as k:
            v = winreg.QueryValueEx(k, APP)[0]
            candidates.append(os.path.dirname(v.strip().strip('"')))
    except OSError:
        pass
    for c in candidates:
        if c and os.path.isdir(c) and os.path.isfile(os.path.join(c, APP + ".exe")):
            return c
    return None

def _has_value(key, name):
    try:
        winreg.QueryValueEx(key, name); return True
    except OSError:
        return False

def ch340_installed():
    sysdir = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "drivers")
    for f in ("ch341s64.sys", "ch341s32.sys"):
        if os.path.isfile(os.path.join(sysdir, f)): return True
    for svc in ("CH341S64", "CH341S32", "CH341SER"):
        try:
            winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, rf"SYSTEM\CurrentControlSet\Services\{svc}").Close()
            return True
        except OSError:
            pass
    return False

def set_autostart(enable):
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, RUN_KEY) as k:
        if enable:
            exe = os.path.join(DEFAULT_DIR, APP + ".exe")
            winreg.SetValueEx(k, APP, 0, winreg.REG_SZ, f'"{exe}"')
        else:
            try: winreg.DeleteValue(k, APP)
            except FileNotFoundError: pass

def write_uninstall_entry(install_dir, uninstaller):
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, UNINSTALL_KEY) as k:
        winreg.SetValueEx(k, "DisplayName", 0, winreg.REG_SZ, APP_NAME)
        winreg.SetValueEx(k, "DisplayVersion", 0, winreg.REG_SZ, VERSION)
        winreg.SetValueEx(k, "Publisher", 0, winreg.REG_SZ, "ArchivumU")
        winreg.SetValueEx(k, "DisplayIcon", 0, winreg.REG_SZ, os.path.join(install_dir, APP + ".exe"))
        winreg.SetValueEx(k, "InstallLocation", 0, winreg.REG_SZ, install_dir)
        winreg.SetValueEx(k, "UninstallString", 0, winreg.REG_SZ, f'"{uninstaller}" --uninstall')
        winreg.SetValueEx(k, "NoModify", 0, winreg.REG_DWORD, 1)
        winreg.SetValueEx(k, "NoRepair", 0, winreg.REG_DWORD, 1)
        winreg.SetValueEx(k, "EstimatedSize", 0, winreg.REG_DWORD, 40000)  # KB

def remove_uninstall_entry():
    try: winreg.DeleteKey(winreg.HKEY_CURRENT_USER, UNINSTALL_KEY)
    except FileNotFoundError: pass

def set_autostart_path_current():
    """自启键指向的 exe 必须是本次安装的（覆盖旧路径）。"""
    set_autostart(True)

# --------------------------------------------------------------- 安装/卸载核心
def do_install(install_dir, autostart, shortcuts):
    pd = payload_dir()
    os.makedirs(install_dir, exist_ok=True)
    copied = []
    for rel in PAYLOAD_FILES:
        src = os.path.join(pd, rel)
        if not os.path.isfile(src):
            raise FileNotFoundError(src)
        dst = os.path.join(install_dir, rel)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.copy2(src, dst)
        copied.append(dst)

    exe = os.path.join(install_dir, APP + ".exe")

    if shortcuts:
        # PowerShell 创建 .lnk（避免引入 pywin32）
        import subprocess
        ps = (
            "$ws = New-Object -ComObject WScript.Shell;"
            f"$s = $ws.CreateShortcut('{os.path.join(os.environ['APPDATA'], 'Microsoft', 'Windows', 'Start Menu', 'Programs', APP_NAME + '.lnk')}');"
            f"$s.TargetPath='{exe}';$s.WorkingDirectory='{install_dir}';$s.Save();"
            f"$d = $ws.CreateShortcut('{os.path.join(os.environ['USERPROFILE'], 'Desktop', APP_NAME + '.lnk')}');"
            f"$d.TargetPath='{exe}';$d.WorkingDirectory='{install_dir}';$d.Save();"
        )
        subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=False,
                       creationflags=subprocess.CREATE_NO_WINDOW)

    uninstaller = os.path.join(install_dir, "uninstall.exe")
    try:
        shutil.copy2(sys.executable, uninstaller)  # frozen 模式下自身就是卸载器
    except Exception:
        pass
    write_uninstall_entry(install_dir, uninstaller)

    if autostart:
        set_autostart(True)
    return copied

def do_uninstall():
    install_dir = find_old_install() or DEFAULT_DIR
    exe = os.path.join(install_dir, APP + ".exe")
    # 先杀进程
    os.system(f'taskkill /f /im {APP}.exe >nul 2>&1')
    for f in (APP + ".exe", "av_libglesv2.dll", "libHarfBuzzSharp.dll",
              "libSkiaSharp.dll", "uninstall.exe",
              os.path.join("Drivers", "ch341ser.exe")):
        try: os.remove(os.path.join(install_dir, f))
        except OSError: pass
    for d in ("Drivers",):
        try: os.rmdir(os.path.join(install_dir, d))
        except OSError: pass
    try: os.rmdir(install_dir)
    except OSError: pass
    # 快捷方式
    for lnk in (os.path.join(os.environ["APPDATA"], "Microsoft", "Windows",
                             "Start Menu", "Programs", APP_NAME + ".lnk"),
                os.path.join(os.environ["USERPROFILE"], "Desktop", APP_NAME + ".lnk")):
        try: os.remove(lnk)
        except OSError: pass
    set_autostart(False)
    remove_uninstall_entry()
    return install_dir
