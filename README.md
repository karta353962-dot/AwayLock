# AwayLock

離開座位時自動鎖定 Windows 電腦。
用一般網路攝影機偵測人臉，看不到你超過設定的時間，就自動鎖定螢幕。

*Automatically lock your Windows PC when you walk away, using your webcam and the face detector built into Windows. ([English](#english))*

---

## 特色

- **完全本機運作**：使用 Windows 內建的人臉偵測（`Windows.Media.FaceAnalysis`），不連網、不存任何照片或影片。
- **不需要安裝任何套件**：只用 Windows 內建的 .NET Framework 編譯器和系統元件。
- **不會誤鎖**：只要你還在用鍵盤或滑鼠，即使暫時偵測不到臉，也不會鎖定（可以關閉這個選項）。
- **跟 Windows Hello 相容**：只用一般彩色鏡頭，不占用紅外線鏡頭，人臉解鎖照常可用。
- **省電、保護隱私**：電腦鎖定或暫停偵測時會自動關閉鏡頭。
- **鏡頭卡住會自動重開**：鏡頭停止送畫面時會自動重新開啟，這段時間也不會被當成「離開」。
- **設定視窗**：即時鏡頭預覽（標出偵測到的人臉）、倒數進度、調整秒數、事件紀錄。

## 系統需求

- Windows 10 1607 以上或 Windows 11（x64）
- 一個彩色網路攝影機
- .NET Framework 4.x（Windows 內建）

## 安裝

```powershell
git clone https://github.com/karta353962-dot/AwayLock.git
cd AwayLock
powershell -ExecutionPolicy Bypass -File .\build.ps1     # 編譯，輸出到 bin\AwayLock.exe
powershell -ExecutionPolicy Bypass -File .\install.ps1   # 安裝到 %LOCALAPPDATA%\Programs\AwayLock 並開機自動啟動
```

只想試用、不安裝：直接執行 `bin\AwayLock.exe`。

不想開機自動啟動：`install.ps1 -NoStartup`。

移除：

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1                  # 保留設定
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 -RemoveSettings  # 連設定一起刪除
```

## 使用方式

啟動後右下角工作列會出現一個小眼睛圖示：

| 圖示顏色 | 意思 |
|---|---|
| 🟢 綠色 | 有看到你 |
| 🟡 黃色 | 沒看到你，正在倒數 |
| ⚪ 灰色 | 已暫停／電腦已鎖定／正在開啟鏡頭 |
| 🟠 橘紅 | 發生錯誤（例如鏡頭沒接），每 10 秒自動重試 |

- **雙擊圖示**：開啟設定視窗
- **右鍵圖示**：開啟設定、暫停／繼續偵測、開機自動啟動、結束程式

### 鎖定條件

同時符合以下兩點才會鎖定：

1. 連續 N 秒（預設 30 秒，可調整 5 秒到 5 分鐘）**有拿到鏡頭畫面，但畫面中沒有人臉**
2. 鍵盤滑鼠也有 N 秒沒動作（可在設定視窗關閉這個條件）

### 命令列參數

| 參數 | 說明 |
|---|---|
| `--settings` | 啟動時直接開啟設定視窗 |
| `--test` | 測試模式：倒數到了只跳通知，不會真的鎖定 |
| `--selftest` | 自我測試約 15 秒，把偵測結果寫到 `%TEMP%\awaylock_selftest.txt` 後自動結束 |

### 檔案位置

| 檔案 | 位置 |
|---|---|
| 設定 | `%APPDATA%\AwayLock\settings.txt` |
| 目前狀態（排查問題用） | `%APPDATA%\AwayLock\status.txt` |
| 安裝位置 | `%LOCALAPPDATA%\Programs\AwayLock\` |
| 開機自動啟動 | 登錄 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `AwayLock` 值 |

## 隱私

- 鏡頭畫面只在記憶體中處理，用完就丟掉，**不會存檔，也不會傳到網路**。
- 程式不會連網。
- 鏡頭預覽只在設定視窗開著時顯示。
- 執行時鏡頭指示燈會亮著，這是 Windows 的隱私保護，屬於正常現象。

## 專案結構

```
AwayLock/
├── src/AwayLock.cs          全部原始碼（單一檔案）
├── build.ps1                編譯腳本
├── install.ps1              安裝腳本
├── uninstall.ps1            移除腳本
├── tools/monitor.ps1        觀察偵測狀態的小工具（開發用）
├── README.md
└── LICENSE                  MIT
```

## 技術說明

- 用 `MediaFrameReader` 讀取鏡頭畫面，再交給 `FaceDetector` 偵測人臉。
- 鏡頭以 `SharedReadOnly` 模式開啟，視訊會議等程式可以同時使用鏡頭；開不了才改用一般模式。
- 鏡頭約 4 秒沒有送畫面就自動重新開啟。拿不到畫面的時間不算進倒數。
- .NET Framework 要 `await` WinRT 非同步作業，通常需要 Windows SDK 的 `Windows.winmd`。本專案自己實作了 `GetAwaiter`，只需要 `C:\Windows\System32\WinMetadata` 裡的系統內建 winmd 就能編譯。

## 授權

[MIT License](LICENSE)

---

## English

**AwayLock** locks your Windows PC when you leave your desk.
It watches your webcam with the face detector built into Windows. When it sees no face for N seconds and the keyboard and mouse have been idle, it locks the workstation.

- Fully local: no network, no images saved.
- No dependencies: builds with the C# compiler that ships with Windows.
- Uses only the color camera, so Windows Hello (IR camera) keeps working.
- Turns the camera off while the PC is locked or detection is paused.
- Restarts the camera automatically if it stops delivering frames.
- Settings window with live preview, face boxes, countdown, timeout slider and event log.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1     # or: bin\AwayLock.exe
```

Command-line options: `--settings`, `--test` (never actually locks), `--selftest`.

Licensed under the [MIT License](LICENSE).
