# -*- coding: utf-8 -*-
"""生成六语言 i18n 字典（Assets/i18n/*.json）。用法：python _gen_i18n.py"""
import json
import os
import sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from _i18n_extra import EXTRA

os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "upper_computer_software", "ArchivumU_v2"))

# (key, zh, en, de, tw, ja, ru)
T = [
("App.Title","ArchivumU v2 · 密钥保险库","ArchivumU v2 · Key Vault","ArchivumU v2 · Schlüsseltresor","ArchivumU v2 · 金鑰保險庫","ArchivumU v2 · キーヴォールト","ArchivumU v2 · Ключница"),
("Main.Subtitle","密钥保险库 · 上位机 v2","Key vault · Desktop v2","Schlüsseltresor · Desktop v2","金鑰保險庫 · 上位機 v2","キーヴォールト · デスクトップ v2","Ключница · ПК v2"),
("Main.Devices","设备","Devices","Geräte","裝置","デバイス","Устройства"),
("Main.Status.Ready","就绪","Ready","Bereit","就緒","準備完了","Готово"),
("Main.Status.Busy","请稍候…","Please wait…","Bitte warten…","請稍候…","お待ちください…","Подождите…"),
("Main.Hint.Sidebar","插入设备后会自动识别并连接。也可以右键托盘图标快速切换设备。","Devices are detected automatically when plugged in. You can also switch devices from the tray icon.","Geräte werden beim Einstecken automatisch erkannt und verbunden. Über das Tray-Symbol können Sie ebenfalls wechseln.","插入裝置後會自動辨識並連線。也可以右鍵系統匣圖示快速切換裝置。","デバイスを接続すると自動的に認識して接続します。タスクトレイのアイコンからも切り替えできます。","Устройства определяются автоматически при подключении. Переключать можно и через значок в трее."),
("Main.Btn.Refresh","刷新","Refresh","Aktualisieren","重新整理","更新","Обновить"),
("Main.Btn.Unlock","解锁","Unlock","Entsperren","解鎖","ロック解除","Разблокировать"),
("Main.Btn.Init","初始化设备","Initialize device","Gerät initialisieren","初始化裝置","デバイスを初期化","Инициализировать устройство"),
("Main.Btn.More","更多","More","Mehr","更多","その他","Ещё"),
("Main.Btn.Disconnect","断开","Disconnect","Trennen","斷開","切断","Отключить"),
("Main.Btn.ShowHistory","显示历史设备","Show device history","Geräteverlauf anzeigen","顯示歷史裝置","デバイス履歴を表示","История устройств"),
("Main.Menu.ExportBackup","导出备份（.archups）…","Export backup (.archups)…","Backup exportieren (.archups)…","匯出備份（.archups）…","バックアップ書き出し (.archups)…","Экспорт резервной копии (.archups)…"),
("Main.Menu.RestoreBackup","从备份恢复到设备…","Restore from backup…","Aus Backup wiederherstellen…","從備份還原到裝置…","バックアップから復元…","Восстановить из резервной копии…"),
("Main.Menu.Defrag","整理空间（回收已删数据）","Reclaim space","Platz freigeben","整理空間（回收已刪資料）","領域を整理（削除済みを回収）","Освободить место"),
("Main.Menu.Format","格式化数据（保留密码与加密）","Format data (keeps name/password/encryption)","Daten formatieren (Name/Passwort bleiben)","格式化資料（保留密碼與加密）","データをフォーマット（名前/パスワード保持）","Форматировать данные (имя/пароль сохраняются)"),
("Main.Menu.Reinit","重新初始化（可改密码/加密）…","Re-initialize (change password/encryption)…","Neu initialisieren (Passwort/Verschlüsselung ändern)…","重新初始化（可改密碼/加密）…","再初期化（パスワード/暗号化を変更）…","Повторная инициализация…"),
("Main.Menu.Clone","克隆到其它设备…","Clone to another device…","Auf anderes Gerät klonen…","克隆到其它裝置…","別のデバイスへクローン…","Клонировать на другое устройство…"),
("Main.Storage.Title","存储占用","Storage usage","Belegung","儲存佔用","使用状況","Занято"),
("Main.Storage.Used","已用","Used","Belegt","已用","使用済み","Использовано"),
("Main.Storage.Free","空闲","Free","Frei","空閒","空き","Свободно"),
("Main.Storage.Total","数据区容量","Data area","Datenbereich","資料區容量","データ領域","Ёмкость данных"),
("Main.Storage.Blocks","分组数","Blocks","Gruppen","分組數","グループ数","Групп"),
("Main.Storage.Overview","设备概况","Device info","Geräteinfo","裝置概況","デバイス情報","Сведения"),
("Main.Storage.Keys","凭据","Credentials","Einträge","憑證","認証情報","Записи"),
("Main.Storage.Enc","加密","Encryption","Verschlüsselung","加密","暗号化","Шифрование"),
("Main.Storage.Port","端口","Port","Port","連接埠","ポート","Порт"),
("Main.AuthBanner","设备已启用密码保护：请点击「解锁」输入设备密码后才能读取凭据。","Password protection is on: click Unlock and enter the device password to read credentials.","Passwortschutz aktiv: auf Entsperren klicken und das Gerätepasswort eingeben.","裝置已啟用密碼保護：請點「解鎖」輸入裝置密碼後才能讀取憑證。","パスワード保護が有効です：「ロック解除」からパスワードを入力してください。","Пароль включён: нажмите Разблокировать и введите пароль устройства."),
("Main.Blocks","分组","Blocks","Gruppen","分組","グループ","Группы"),
("Main.LastOpen","上次打开","Last opened","Zuletzt geöffnet","上次開啟","最終オープン","Открыто"),
("Main.Value","值","Value","Wert","值","値","Значение"),
("Main.Actions","操作","Actions","Aktionen","操作","操作","Действия"),
("Main.EmptyBlock","这个分组还没有凭据，点右上角「新建凭据」添加。","No credentials in this block yet — use New credential in the top right.","Noch keine Einträge – oben rechts Neu klicken.","這個分組還沒有憑證，點右上角「新建憑證」新增。","このグループには認証情報がありません。右上の「新規作成」から追加してください。","В этой группе нет записей — создайте через Новая запись."),
("Main.EmptyBlocks","还没有分组，点左侧「＋」创建一个。","No blocks yet — use the + on the left.","Noch keine Gruppen – links + klicken.","還沒有分組，點左側「＋」建立一個。","グループがありません。左の「＋」で作成してください。","Групп пока нет — создайте через + слева."),
("Main.LockedTitle","设备已锁定","Device locked","Gerät gesperrt","裝置已鎖定","デバイスはロック中","Устройство заблокировано"),
("Main.LockedDesc","这台设备启用了密码保护，验证通过后才会读取分组与凭据。","This device is password protected; credentials load after verification.","Dieses Gerät ist passwortgeschützt; Daten erscheinen nach der Prüfung.","這台裝置啟用了密碼保護，驗證通過後才會讀取分組與憑證。","このデバイスはパスワード保護されています。認証後に読み込みます。","Устройство защищено паролем; данные загрузятся после проверки."),
("Main.PlugTitle","插入设备即可开始","Plug in a device to start","Gerät einstecken und los","插入裝置即可開始","デバイスを接続して開始","Подключите устройство"),
("Main.PlugDesc","把 ArchivumU 设备通过 USB 插入电脑，程序会自动识别并连接，同时弹出通知。也可以点右上角「手动连接」指定端口。","Plug the ArchivumU device into USB — it will be detected and connected automatically, with a notification. You can also use Manual connect to pick a port.","ArchivumU per USB einstecken – es wird automatisch erkannt und verbunden. Alternativ Manuell verbinden wählen.","把 ArchivumU 裝置透過 USB 插入電腦，程式會自動辨識並連線，同時彈出通知。也可以點右上角「手動連接」指定連接埠。","ArchivumU を USB で接続すると自動的に認識・接続し通知します。右上の「手動接続」でポート指定もできます。","Подключите ArchivumU по USB — определится автоматически, с уведомлением. Порт можно выбрать вручную."),
("Main.Btn.Scan","扫描串口","Scan ports","Ports suchen","掃描序列埠","ポートを検索","Поиск портов"),
("Main.Btn.Manual","手动连接","Manual connect","Manuell verbinden","手動連接","手動接続","Подключить вручную"),
("Main.Btn.ToTray","最小化到托盘","Minimize to tray","In Tray minimieren","最小化到系統匣","トレイへ最小化","Свернуть в трей"),
("Main.Btn.Rename","重命名","Rename","Umbenennen","重新命名","名前を変更","Переименовать"),
("Main.Btn.Delete","删除","Delete","Löschen","刪除","削除","Удалить"),
("Main.Btn.NewKey","新建凭据","New credential","Neuer Eintrag","新建憑證","新規作成","Новая запись"),
("Main.Btn.Copy","复制","Copy","Kopieren","複製","コピー","Копировать"),
("Main.Btn.Edit","编辑","Edit","Bearbeiten","編輯","編集","Изменить"),
("Main.Btn.UnlockDevice","解锁设备","Unlock device","Gerät entsperren","解鎖裝置","デバイスをロック解除","Разблокировать"),
("Main.Summary","{0} 个分组 · {1} 条凭据","{0} blocks · {1} credentials","{0} Gruppen · {1} Einträge","{0} 個分組 · {1} 條憑證","{0} グループ · {1} 件","{0} групп · {1} записей"),
("Main.DeviceReady","已就绪","ready","bereit","已就緒","接続済み","готово"),
("Main.DeviceLocked","已锁定","locked","gesperrt","已鎖定","ロック中","заблокировано"),
("Settings.Title","设置","Settings","Einstellungen","設定","設定","Настройки"),
("Settings.Tab.General","通用","General","Allgemein","一般","一般","Общие"),
("Settings.Tab.HotKey","快捷键","Hotkey","Tastenkürzel","快捷鍵","ホットキー","Горячая клавиша"),
("Settings.Tab.Backup","备份","Backup","Backup","備份","バックアップ","Резервная копия"),
("Settings.Tab.About","关于","About","Über","關於","情報","О программе"),
("Settings.General.Language","界面语言","Language","Sprache","介面語言","言語","Язык интерфейса"),
("Settings.General.AutoStart","开机自动启动（Windows 注册表 Run 键）","Start with Windows (registry Run key)","Mit Windows starten (Registry Run)","開機自動啟動（登錄檔 Run 鍵）","Windows 起動時に開始（レジストリ）","Запускать с Windows (ключ Run)"),
("Settings.General.AutoConnect","自动识别并连接新设备","Auto-detect and connect new devices","Neue Geräte automatisch erkennen und verbinden","自動辨識並連接新裝置","新しいデバイスを自動接続","Автоопределение и подключение устройств"),
("Settings.General.NotifyOnConnect","设备接入时弹出通知","Notify when a device connects","Bei Verbindung benachrichtigen","裝置接入時彈出通知","接続時に通知","Уведомлять при подключении"),
("Settings.General.CloseToTray","关闭窗口时最小化到托盘","Minimize to tray on close","Beim Schließen in Tray","關閉視窗時最小化到系統匣","閉じるとトレイへ","Сворачивать в трей при закрытии"),
("Settings.General.StartMinimized","启动后直接进入托盘","Start minimized to tray","Gestartet im Tray","啟動後直接進入系統匣","起動時にトレイへ","Запускать свёрнутым"),
("Settings.HotKey.Enable","启用全局快捷键（本窗口在后台时也生效）","Enable global hotkey (works in background)","Globales Tastenkürzel aktiv","全域快捷鍵有效（背景也生效）","グローバルホットキーを有効化","Глобальная горячая клавиша (работает в фоне)"),
("Settings.HotKey.Combo","召唤快速粘贴的热键","Hotkey for quick paste","Tastenkürzel für Schnelleinfügen","快速貼上的熱鍵","クイック貼り付けのホットキー","Клавиша быстрой вставки"),
("Settings.Backup.EncryptDefault","导出备份默认开启加密","Encrypt backups by default","Backups standardmäßig verschlüsseln","匯出備份預設加密","書き出し時に既定で暗号化","Шифровать копии по умолчанию"),
("Settings.Backup.Hint","备份文件（.archups）里是凭据的明文容器：不加密时任何拿到文件的人都能直接读出全部密码。加密使用 AES-256-GCM + PBKDF2(12 万轮)，密码不保存在任何地方。","A backup file (.archups) contains plaintext credentials; without encryption anyone who gets the file can read every password. Encryption uses AES-256-GCM + PBKDF2 (120k rounds); the password is never stored.","Eine .archups-Datei enthält Klartext-Zugangsdaten; ohne Verschlüsselung kann jeder sie lesen. AES-256-GCM + PBKDF2 (120k Runden); das Passwort wird nie gespeichert.","備份檔（.archups）內含憑證明文：不加密時任何人取得檔案都能讀出全部密碼。加密使用 AES-256-GCM + PBKDF2(12 萬輪)，密碼不會被保存。",".archups ファイルは平文の認証情報を含みます。暗号化しないと誰でも読めます。AES-256-GCM + PBKDF2(12万回)、パスワードは保存されません。","Файл .archups содержит пароли открытым текстом; без шифрования их прочтёт любой. AES-256-GCM + PBKDF2 (120 тыс. итераций), пароль нигде не хранится."),
("Settings.About.Version","版本","Version","Version","版本","バージョン","Версия"),
("Settings.About.Storage","存储格式 / 协议","Storage / protocol","Speicher / Protokoll","儲存格式 / 協定","ストレージ / プロトコル","Хранилище / протокол"),
("Settings.Btn.Save","保存","Save","Speichern","儲存","保存","Сохранить"),
("Settings.Btn.Cancel","取消","Cancel","Abbrechen","取消","キャンセル","Отмена"),
("Settings.RestartTitle","语言已更改","Language changed","Sprache geändert","語言已變更","言語が変更されました","Язык изменён"),
("Settings.RestartConfirm","立即重启应用以应用新语言？","Restart now to apply the new language?","Jetzt neu starten, um die Sprache anzuwenden?","立即重新啟動應用程式以套用新語言？","新しい言語を適用するため今すぐ再起動しますか？","Перезапустить сейчас для применения языка?"),
("Backup.ExportTitle","导出设备备份","Export device backup","Backup exportieren","匯出裝置備份","デバイスバックアップの書き出し","Экспорт резервной копии"),
("Backup.ExportDesc","备份包含全部分组参数与凭据的明文内容。恢复时按目标设备自己的加密算法重新加密，所以备份可以跨设备、跨算法使用。","A backup contains all blocks and credentials in plaintext. On restore they are re-encrypted with the target device's own algorithm, so backups work across devices and algorithms.","Ein Backup enthält alle Gruppen und Zugangsdaten im Klartext. Beim Wiederherstellen wird mit dem Algorithmus des Zielgeräts neu verschlüsselt.","備份包含全部分組參數與憑證的明文內容。還原時按目標裝置自己的加密演算法重新加密，所以備份可以跨裝置、跨演算法使用。","バックアップは全グループと認証情報の平文を含みます。復元時は対象デバイスの暗号化で再暗号化されます。","Резервная копия содержит группы и записи открытым текстом. При восстановлении выполняется шифрование алгоритмом целевого устройства."),
("Backup.EncryptCheck","加密备份文件（AES-256-GCM，密码错误时无法打开）","Encrypt the backup file (AES-256-GCM; wrong password cannot open it)","Backup verschlüsseln (AES-256-GCM; falsches Passwort öffnet nicht)","加密備份檔（AES-256-GCM，密碼錯誤時無法開啟）","バックアップを暗号化（AES-256-GCM、誤パスワードでは開けない）","Шифровать файл (AES-256-GCM; неверный пароль не откроет)"),
("Backup.PwdWatermark","备份文件密码（至少 6 位）","Backup file password (min 6 chars)","Backup-Passwort (mind. 6 Zeichen)","備份檔密碼（至少 6 位）","バックアップのパスワード（6 文字以上）","Пароль файла (мин. 6 символов)"),
("Backup.PwdWatermark2","再输入一次","Repeat it","Wiederholen","再輸入一次","もう一度入力","Повторите"),
("Backup.PwdHint","密码不保存在任何地方，忘了就解不开备份 —— 请务必记牢。","The password is never stored anywhere — if you forget it, the backup cannot be opened.","Das Passwort wird nie gespeichert – wer es vergisst, kann das Backup nicht öffnen.","密碼不會被保存，忘記就解不開備份 —— 務必記牢。","パスワードはどこにも保存されません。忘れると開けません。","Пароль нигде не хранится — забудете, не откроете."),
("Backup.PickFile","选择保存位置…","Choose save location…","Speicherort wählen…","選擇儲存位置…","保存先を選択…","Выбрать место сохранения…"),
("Backup.RestoreDesc","将把备份内容恢复到所选设备：同名分组复用，同名凭据覆盖为备份内容，恢复后按本设备当前算法重新加密。","Backup content will be restored to the selected device: same-name blocks are reused, same-name credentials are overwritten, and everything is re-encrypted with this device's current algorithm.","Der Backup-Inhalt wird auf das gewählte Gerät wiederhergestellt: gleichnamige Gruppen werden wiederverwendet, gleichnamige Einträge überschrieben.","將把備份內容還原到所選裝置：同名分組復用，同名憑證覆蓋為備份內容，還原後按本裝置目前演算法重新加密。","バックアップ内容を選択したデバイスへ復元します：同名グループは再利用、同名の認証情報は上書きされます。","Содержимое будет восстановлено на выбранное устройство: группы с теми же именами переиспользуются, записи перезаписываются."),
("Backup.FilePwd","该备份文件已加密，输入创建它时设置的备份密码。","This backup is encrypted. Enter the password used when it was created.","Dieses Backup ist verschlüsselt. Geben Sie das Erstellungs-Passwort ein.","該備份檔已加密，輸入建立它時設定的備份密碼。","このバックアップは暗号化されています。作成時のパスワードを入力してください。","Файл зашифрован. Введите пароль, заданный при создании."),
("Backup.Done","备份完成","Backup complete","Backup erstellt","備份完成","バックアップ完了","Резервная копия готова"),
("Backup.RestoreDone","恢复完成","Restore complete","Wiederhergestellt","還原完成","復元完了","Восстановление завершено"),
("QuickPaste.Title","快速粘贴","Quick paste","Schnelleinfügen","快速貼上","クイック貼り付け","Быстрая вставка"),
("QuickPaste.Desc","选择设备 → 分组 → 凭据，然后点「粘贴」。窗口会自动把内容粘贴到你之前正在使用的输入框里。","Pick device → block → credential, then Paste. The content is typed into the input box you were using before.","Gerät → Gruppe → Eintrag wählen, dann Einfügen. Der Inhalt landet im zuvor genutzten Eingabefeld.","選擇裝置 → 分組 → 憑證，然後點「貼上」。內容會自動貼到你之前使用的輸入框裡。","デバイス → グループ → 認証情報を選び「貼り付け」。以前使っていた入力欄に入力されます。","Устройство → группа → запись, затем Вставить. Текст попадёт в поле ввода, которое вы использовали."),
("QuickPaste.Device","设备","Device","Gerät","裝置","デバイス","Устройство"),
("QuickPaste.Block","分组","Block","Gruppe","分組","グループ","Группа"),
("QuickPaste.PastePassword","粘贴密码","Paste password","Passwort einfügen","貼上密碼","パスワードを貼り付け","Вставить пароль"),
("QuickPaste.CopyOnly","仅复制","Copy only","Nur kopieren","僅複製","コピーのみ","Только копировать"),
("QuickPaste.NeedUnlock","未解锁","Locked","Gesperrt","未解鎖","ロック中","Заблокировано"),
("QuickPaste.NoDevice","没有已连接的设备：先在主窗口连接并解锁。","No connected device: connect and unlock in the main window first.","Kein verbundenes Gerät: erst im Hauptfenster verbinden und entsperren.","沒有已連線的裝置：先在主視窗連線並解鎖。","接続中のデバイスがありません：先にメイン画面で接続・ロック解除を。","Нет подключённых устройств: сначала подключите и разблокируйте."),
("Common.OK","确定","OK","OK","確定","OK","ОК"),
("Common.Cancel","取消","Cancel","Abbrechen","取消","キャンセル","Отмена"),
("Common.Close","关闭","Close","Schließen","關閉","閉じる","Закрыть"),
("Main.Title","密钥保险库","Key Vault","Schlüsseltresor","金鑰保險庫","キーヴォールト","Ключница"),
("Main.Status.Connected","已连接","Connected","Verbunden","已連線","接続済み","Подключено"),
("Main.Status.Locked","已锁定","Locked","Gesperrt","已鎖定","ロック中","Заблокировано"),
("Main.Status.Disconnected","未连接","Not connected","Nicht verbunden","未連線","未接続","Нет связи"),
("Main.Status.RefreshedAt","已刷新 · {0}","Refreshed · {0}","Aktualisiert · {0}","已重新整理 · {0}","更新済み · {0}","Обновлено · {0}"),
("Main.Status.NeedUnlock","设备已锁定，请点击「解锁」输入密码","Device locked — click Unlock and enter the password","Gerät gesperrt – auf Entsperren klicken","裝置已鎖定，請點「解鎖」輸入密碼","デバイスはロック中。「ロック解除」でパスワード入力","Устройство заблокировано — разблокируйте"),
("Main.SearchPlaceholder","搜索凭据…","Search credentials…","Zugangsdaten suchen…","搜尋憑證…","認証情報を検索…","Поиск записей…"),
("Main.Summary2","{0} 条凭据","{0} credentials","{0} Einträge","{0} 條憑證","{0} 件","{0} записей"),
("Main.FwProto","固件 {0} · 协议 {1}","Firmware {0} · protocol {1}","Firmware {0} · Protokoll {1}","韌體 {0} · 協定 {1}","ファーム {0} · プロトコル {1}","Прошивка {0} · протокол {1}"),
("Key.Show","显示","Show","Anzeigen","顯示","表示","Показать"),
("Key.Hide","隐藏","Hide","Verbergen","隱藏","隠す","Скрыть"),
("Key.Bytes","{0} 字节","{0} bytes","{0} Bytes","{0} 位元組","{0} バイト","{0} байт"),
("Key.Chars","{0} 字符","{0} chars","{0} Zeichen","{0} 字元","{0} 文字","{0} символов"),
("Key.Encrypted","加密","Encrypted","Verschlüsselt","加密","暗号化","Шифрование"),
("Settings.General.Section","界面与启动","Interface & startup","Oberfläche & Start","介面與啟動","画面と起動","Интерфейс и запуск"),
("Settings.Backup.DefaultDir","备份默认保存目录","Default backup folder","Standard-Backup-Ordner","備份預設儲存目錄","バックアップ既定フォルダ","Папка для копий"),
("Settings.Backup.DirWatermark","留空 = 文档目录","empty = Documents folder","leer = Dokumente","留空 = 文件目錄","空 = ドキュメント","пусто = Документы"),
("Settings.Backup.PickDir","选择目录…","Choose folder…","Ordner wählen…","選擇目錄…","フォルダを選択…","Выбрать папку…"),
("Settings.About.Line1","上位机 2.2.0 · 配合固件 2.2.0（P2.2 / 存储 S3.0）","Desktop 2.2.0 · for firmware 2.2.0 (P2.2 / storage S3.0)","Desktop 2.2.0 · für Firmware 2.2.0 (P2.2 / Speicher S3.0)","上位機 2.2.0 · 配合韌體 2.2.0（P2.2 / 儲存 S3.0）","PC 2.2.0 · ファーム 2.2.0 向け（P2.2 / S3.0）","ПК 2.2.0 · для прошивки 2.2.0 (P2.2 / S3.0)"),
("Settings.About.Line2","上位机负责全部加解密（AES-256-GCM / RC4 / XOR / 凯撒），下位机只存密文与元数据。设备密码与本机口令相互独立。","The desktop app does all crypto (AES-256-GCM / RC4 / XOR / Caesar); the device only stores ciphertext and metadata. Device password and local passcode are independent.","Die Desktop-App macht die gesamte Krypto (AES-256-GCM / RC4 / XOR / Cäsar); das Gerät speichert nur Chiffretext. Gerätepasswort und lokales Passwort sind unabhängig.","上位機負責全部加解密（AES-256-GCM / RC4 / XOR / 凱撒），下位機只存密文與中繼資料。裝置密碼與本機口令相互獨立。","暗号化はすべて PC 側（AES-256-GCM / RC4 / XOR / シーザー）。デバイスは暗号文のみ保存。デバイスのパスワードとローカルパスコードは独立。","Вся криптография на ПК (AES-256-GCM / RC4 / XOR / Цезарь); устройство хранит только шифротекст. Пароль устройства и локальный код независимы."),
("QuickPaste.SelectFirst","先在列表里选中一条凭据。","Select a credential in the list first.","Erst einen Eintrag in der Liste wählen.","先在列表中選擇一條憑證。","まず一覧で認証情報を選択してください。","Сначала выберите запись в списке."),
("QuickPaste.MetaFmt","{0} 字节 · 加密","{0} bytes · encrypted","{0} Bytes · verschlüsselt","{0} 位元組 · 加密","{0} バイト · 暗号化","{0} байт · шифрование"),
("QuickPaste.UnlockHint","这台设备未解锁：先在主窗口解锁。","This device is locked: unlock it in the main window first.","Dieses Gerät ist gesperrt: erst im Hauptfenster entsperren.","這台裝置未解鎖：先在主視窗解鎖。","このデバイスはロック中：先にメイン画面でロック解除を。","Устройство заблокировано: разблокируйте в главном окне."),
("QuickPaste.NoBlock","这个设备还没有分组。","This device has no blocks yet.","Dieses Gerät hat noch keine Gruppen.","這個裝置還沒有分組。","このデバイスにはグループがありません。","На устройстве нет групп."),
("QuickPaste.LoadFail","读取失败","Read failed","Lesefehler","讀取失敗","読み込み失敗","Ошибка чтения"),
("Ch340.Title","未检测到 CH340 驱动","CH340 driver not found","CH340-Treiber nicht gefunden","未偵測到 CH340 驅動","CH340 ドライバが未検出","Драйвер CH340 не найден"),
("Ch340.Msg","设备板载的 USB 串口需要 CH340/CH341 驱动。没有它，插入设备后不会出现串口。是否现在运行官方驱动安装程序？","The board's USB-serial chip needs the CH340/CH341 driver. Without it no COM port appears. Run the official driver installer now?","Der USB-Seriell-Chipsatz benötigt den CH340/CH341-Treiber. Ohne ihn erscheint kein COM-Port. Offiziellen Installer jetzt starten?","裝置板載的 USB 序列埠需要 CH340/CH341 驅動。沒有它，插入裝置後不會出現序列埠。是否立即執行官方驅動安裝程式？","基板の USB シリアルには CH340/CH341 ドライバが必要です。無いと COM ポートが現れません。公式ドライバのインストーラを実行しますか？","USB-чипу платы нужен драйвер CH340/CH341. Без него COM-порт не появится. Запустить официальный установщик?"),
("Main.Menu.InstallCh340","安装 CH340 驱动…","Install CH340 driver…","CH340-Treiber installieren…","安裝 CH340 驅動…","CH340 ドライバをインストール…","Установить драйвер CH340…"),
("Common.Install","安装","Install","Installieren","安裝","インストール","Установить"),
("Common.Later","稍后再说","Later","Später","稍後再說","後で","Позже"),
("Ch340.InstallDone","驱动安装完成","Driver installed","Treiber installiert","驅動安裝完成","ドライバ導入完了","Драйвер установлен"),
("Ch340.InstallDoneMsg","请重新插拔设备，然后点「扫描串口」。","Replug the device, then click Scan ports.","Gerät neu einstecken, dann Ports suchen.","請重新插拔裝置，然後點「掃描序列埠」。","デバイスを再接続し、ポートを検索してください。","Переподключите устройство и выполните поиск портов."),
("Ch340.NotInstalledYet","驱动尚未安装完成","Driver not installed yet","Treiber nicht installiert","驅動尚未安裝完成","ドライバは未導入","Драйвер ещё не установлен"),
("Tray.ConnectedDevices","已连接设备（{0}）","Connected devices ({0})","Verbundene Geräte ({0})","已連線裝置（{0}）","接続中のデバイス（{0}）","Подключено ({0})"),
("Tray.NoDevices","没有发现设备","No devices found","Keine Geräte gefunden","沒有發現裝置","デバイスが見つかりません","Устройства не найдены"),
("Tray.ClickToConnect","未连接，点击尝试连接","Not connected — click to try","Nicht verbunden – zum Versuch klicken","未連線，點擊嘗試連線","未接続・クリックで再試行","Нет связи — нажмите для повтора"),
("Tray.ShowMain","显示主窗口","Show main window","Hauptfenster anzeigen","顯示主視窗","メイン画面を表示","Показать окно"),
("Tray.RefreshDevices","刷新设备","Refresh devices","Geräte aktualisieren","重新整理裝置","デバイスを更新","Обновить устройства"),
("Tray.Exit","退出 ArchivumU","Exit ArchivumU","ArchivumU beenden","退出 ArchivumU","ArchivumU を終了","Выход из ArchivumU"),
("Tray.Version","版本 {0}","Version {0}","Version {0}","版本 {0}","バージョン {0}","Версия {0}"),
]

langs = {"zh": "zh-CN", "en": "en-US", "de": "de-DE", "tw": "zh-TW", "ja": "ja-JP", "ru": "ru-RU"}
idx = {"zh": 0, "en": 1, "de": 2, "tw": 3, "ja": 4, "ru": 5}

existing = {}
for code in ("zh-CN", "en-US"):
    path = f"Assets/i18n/{code}.json"
    if os.path.exists(path):
        existing[code] = json.load(open(path, encoding="utf-8"))

out = {c: {} for c in langs.values()}
for key, *tr in T + EXTRA:
    for code, i in idx.items():
        out[langs[code]][key] = tr[i]

# 旧词条合并（新表没覆盖的保留），en 以新表为准
for code in ("zh-CN", "en-US"):
    for k, v in existing.get(code, {}).items():
        out[code].setdefault(k, v)
out["zh-CN"]["Settings.General.Language"] = "界面语言"
out["en-US"]["Settings.General.Language"] = "Language"

for code, data in out.items():
    path = f"Assets/i18n/{code}.json"
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2, sort_keys=True)
    print(code, len(data), "keys")
