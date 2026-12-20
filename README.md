<img src="SSDMark/Assets/SSDMark.png" alt="SSDMark 圖標" width="88">

# SSDMark — SSD 效能監控

SSDMark 是以 Avalonia 開發的磁碟效能工具，支援 **macOS、Windows 和 Linux**。

**[下載 SSDMark v1.3.0 DMG（macOS · Apple Silicon／arm64）](https://github.com/huang1988pioneer/SSDMark/releases/download/v1.3.0/SSDMark-v1.3.0-osx-arm64.dmg)** · [版本說明](https://github.com/huang1988pioneer/SSDMark/releases/tag/v1.3.0)

開啟 DMG，將 SSDMark.app 拖到「應用程式」資料夾，再按兩下啟動。此版本已內含 .NET，採用本機臨時簽章，尚未經 Apple 公證。

## v1.3.0 介面預覽

![SSDMark v1.3.0 效能總覽，左側為磁碟區清單，中間並排顯示讀取與寫入峰值及速度曲線](docs/images/overview.png)

*截圖使用模擬磁碟資訊與測試數據，僅供介面示範。*

## 如何查看效能

1. 在左側選擇磁碟區，確認上方的型號、介面和可用容量。
2. 執行 **快速測試**，比較四項循序與隨機讀寫結果。總覽以薄荷綠顯示讀取峰值，橘色顯示寫入峰值。
3. 執行 **傳輸曲線測試**，觀察不同位置的速度變化。要同時顯示寫入曲線，請先在「測試設定」勾選「包含寫入曲線」。
4. 測試完成後，按 **匯出報告** 儲存結果。

## 建置與執行

請先安裝 .NET 10 SDK，並在儲存庫根目錄執行下列指令。

### macOS

```bash
./scripts/package-macos.sh
open release/SSDMark.app
```

打包後可在 Finder 直接按兩下 **SSDMark.app** 啟動，無須開啟終端機。這個版本使用本機臨時簽章，未經 Apple 公證。

### 開發模式（macOS、Windows、Linux）

```bash
dotnet run -c Release --project SSDMark/SSDMark.csproj
```

## Direct I/O

| 平台 | 行為 |
|------|------|
| Windows | `FILE_FLAG_NO_BUFFERING` + `WRITE_THROUGH` |
| macOS | `fcntl(F_NOCACHE)` + `WriteThrough` |
| Linux | `WriteThrough`（最佳努力） |

## 注意

- 使用暫存檔（`SSDMark_*_Test.tmp`），結束後刪除
- **不是** raw 實體碟全碟掃描
- 儀表顯示的是**實測峰值**，非原廠規格標籤

## License

MIT
