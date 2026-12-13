# -*- coding: utf-8 -*-
"""ArchivumU v2 · PySide6 安装向导 GUI（入口）。--uninstall 走静默卸载。"""
import os
import sys

from core import (APP, APP_NAME, DEFAULT_DIR, L10N, VERSION, base_dir,
                  ch340_installed, do_install, do_uninstall, find_old_install,
                  payload_dir, set_autostart)

# CLI：静默卸载
if "--uninstall" in sys.argv:
    d = do_uninstall()
    print(f"uninstalled: {d}")
    sys.exit(0)

# CLI：静默安装（测试/无人值守）
if "--silent" in sys.argv:
    lang = "zh-CN"
    if "--lang" in sys.argv:
        lang = sys.argv[sys.argv.index("--lang") + 1]
    autostart = "--autostart" in sys.argv
    old = find_old_install()
    target = old or DEFAULT_DIR
    do_install(target, autostart, shortcuts=False)
    print(f"silent install ok -> {target} (lang={lang}, autostart={autostart}, old={old})")
    sys.exit(0)

from PySide6.QtCore import Qt
from PySide6.QtGui import QFont, QIcon, QPixmap
from PySide6.QtWidgets import (QApplication, QCheckBox, QComboBox, QFileDialog,
                               QHBoxLayout, QLabel, QLineEdit, QMessageBox,
                               QProgressBar, QPushButton, QVBoxLayout, QWidget)

_lang = "zh-CN"


def T(k):
    return L10N[_lang][k]


class Wizard(QWidget):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("ArchivumU v2")
        _ico = os.path.join(base_dir(), "session.ico")
        if os.path.isfile(_ico):
            self.setWindowIcon(QIcon(_ico))
        self.resize(560, 420)

        self.old_install = find_old_install()
        self.target_dir = self.old_install or DEFAULT_DIR

        root = QVBoxLayout(self)
        root.setContentsMargins(28, 24, 28, 20)

        # 头部：看板娘 + 标题
        head = QHBoxLayout()
        mascot = os.path.join(base_dir(), "payload", "session-chan.png")
        if os.path.isfile(mascot):
            pic = QLabel()
            pic.setPixmap(QPixmap(mascot).scaledToHeight(96, Qt.SmoothTransformation))
            pic.setFixedSize(114, 96)
            head.addWidget(pic)
        self.title = QLabel(f"{APP_NAME}  ·  v{VERSION}")
        f = QFont(); f.setPointSize(14); f.setBold(True)
        self.title.setFont(f)
        head.addWidget(self.title)
        head.addStretch()
        root.addLayout(head)

        # 语言选择
        row = QHBoxLayout()
        self.lang_label = QLabel(T("lang"))
        row.addWidget(self.lang_label)
        self.lang_box = QComboBox()
        self.lang_box.addItems(["简体中文", "繁體中文", "English", "Deutsch", "日本語", "Русский"])
        self.lang_codes = ["zh-CN", "zh-TW", "en-US", "de-DE", "ja-JP", "ru-RU"]
        self.lang_box.currentIndexChanged.connect(self.on_lang_changed)
        row.addWidget(self.lang_box)
        row.addStretch()
        root.addLayout(row)

        # 旧版本检测
        self.old_label = QLabel()
        self.old_label.setWordWrap(True)
        root.addWidget(self.old_label)

        # 安装目录
        drow = QHBoxLayout()
        self.dir_label = QLabel(T("dir_label"))
        drow.addWidget(self.dir_label)
        self.dir_edit = QLineEdit(self.target_dir)
        drow.addWidget(self.dir_edit, 1)
        browse = QPushButton(T("browse"))
        browse.clicked.connect(self.on_browse)
        drow.addWidget(browse)
        root.addLayout(drow)

        # 选项
        self.chk_autostart = QCheckBox(T("autostart"))
        self.chk_autostart.setChecked(True)
        root.addWidget(self.chk_autostart)
        self.chk_shortcut = QCheckBox(T("shortcut"))
        self.chk_shortcut.setChecked(True)
        root.addWidget(self.chk_shortcut)

        # CH340 状态
        self.ch340_label = QLabel()
        root.addWidget(self.ch340_label)
        self.ch340_btn = QPushButton()
        self.ch340_btn.clicked.connect(self.on_install_ch340)
        self.ch340_btn.setVisible(not ch340_installed())
        root.addWidget(self.ch340_btn)

        root.addStretch()
        self.progress = QProgressBar()
        self.progress.setVisible(False)
        root.addWidget(self.progress)

        # 按钮
        btns = QHBoxLayout()
        btns.addStretch()
        self.btn_cancel = QPushButton(T("cancel"))
        self.btn_cancel.clicked.connect(self.close)
        btns.addWidget(self.btn_cancel)
        self.btn_next = QPushButton(T("next_"))
        self.btn_next.setDefault(True)
        self.btn_next.clicked.connect(self.on_install)
        btns.addWidget(self.btn_next)
        root.addLayout(btns)

        self.refresh_texts()

    def on_lang_changed(self, idx):
        global _lang
        _lang = self.lang_codes[idx]
        self.refresh_texts()

    def refresh_texts(self):
        self.lang_label.setText(T("lang"))
        self.title.setText(f"{APP_NAME}  ·  v{VERSION}")
        self.old_label.setText(
            T("old_found").format(self.old_install) if self.old_install else T("old_none"))
        self.dir_label.setText(T("dir_label"))
        self.dir_edit.setText(self.target_dir)
        self.chk_autostart.setText(T("autostart"))
        self.chk_shortcut.setText(T("shortcut"))
        installed = ch340_installed()
        self.ch340_label.setText(T("ch340_found") if installed else T("ch340_missing"))
        self.ch340_btn.setText(T("ch340_install"))
        self.ch340_btn.setVisible(not installed)
        self.btn_cancel.setText(T("cancel"))
        self.btn_next.setText(T("next_"))
        self.setWindowTitle(T("title"))

    def on_browse(self):
        d = QFileDialog.getExistingDirectory(self, T("dir_label"), self.dir_edit.text())
        if d:
            self.dir_edit.setText(d)

    def on_install_ch340(self):
        src = os.path.join(payload_dir(), "Drivers", "ch341ser.exe")
        if os.path.isfile(src):
            import subprocess
            subprocess.Popen([src], cwd=os.path.dirname(src),
                             creationflags=0x20000000)  # require admin
        else:
            QMessageBox.warning(self, "CH340", T("ch340_missing"))

    def on_install(self):
        self.target_dir = self.dir_edit.text().strip() or DEFAULT_DIR
        self.progress.setVisible(True)
        self.progress.setRange(0, 100)
        self.btn_next.setEnabled(False)
        try:
            self.progress.setValue(30)
            QApplication.processEvents()
            do_install(self.target_dir, self.chk_autostart.isChecked(),
                       self.chk_shortcut.isChecked())
            self.progress.setValue(100)
            QMessageBox.information(self, T("title"), T("done"))
            self.btn_next.setText(T("close"))
            self.btn_next.clicked.disconnect()
            self.btn_next.clicked.connect(self.close)
            self.btn_next.setEnabled(True)
            self.btn_cancel.setVisible(False)
        except Exception as ex:
            self.progress.setVisible(False)
            self.btn_next.setEnabled(True)
            QMessageBox.critical(self, T("title"), str(ex))


def main():
    app = QApplication(sys.argv)
    w = Wizard()
    w.show()
    sys.exit(app.exec())


if __name__ == "__main__":
    main()
