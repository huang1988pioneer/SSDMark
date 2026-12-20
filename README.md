<img src="SSDMark/Assets/SSDMark.png" alt="SSDMark 圖標" width="88">

# SSDMark — SSD 效能監控

SSDMark 是以 Avalonia 開發的磁碟效能工具，支援 **macOS、Windows 和 Linux**。

**[下載 SSDMark v1.3.1 DMG（macOS · Apple Silicon／arm64）](https://github.com/huang1988pioneer/SSDMark/releases/download/v1.3.1/SSDMark-v1.3.1-osx-arm64.dmg)** · [版本說明](https://github.com/huang1988pioneer/SSDMark/releases/tag/v1.3.1)

開啟 DMG，將 SSDMark.app 拖到「應用程式」資料夾，再按兩下啟動。此版本已內含 .NET，採用本機臨時簽章，尚未經 Apple 公證。

## v1.3.1 介面預覽

![SSDMark v1.3.1 效能總覽，左側為磁碟區清單，中間並排顯示讀取與寫入峰值及速度曲線](docs/images/overview.png)

*截圖使用模擬磁碟資訊與測試數據，僅供介面示範。*

## 如何查看效能

1. 在左側選擇磁碟區，確認上方的型號、介面和可用容量。
2. 執行 **快速測試**，比較四項循序與隨機讀寫結果。總覽分別顯示四項中最高的讀取和寫入速度。切換 MB/s、GB/s、IOPS 或 μs 時，長條會隨所選單位調整。延遲（μs）越低越好。
3. 執行 **傳輸曲線測試**，按 **查看完整曲線**，移動游標查看各取樣位置的讀寫速度。要同時顯示寫入曲線，請先在「測試設定」勾選「包含寫入曲線」。
4. 在總覽右上角匯出最近一次完成的測試。也可切到 **快速測試** 或 **傳輸曲線** 頁面，分別匯出該頁的文字或 CSV 報告。

執行期間，每個磁碟區各保留一份快速測試和傳輸曲線結果。停止重測會恢復上次完成的結果。移除磁碟、關閉程式或重新測試前，請先匯出需要留存的報告。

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

### 驗證介面和檔案清理

```bash
dotnet run --project tests/SSDMark.Checks
dotnet run --project tests/SSDMark.Checks -- --check-files
```

第一個指令以模擬磁碟與數據檢查介面。第二個指令在 macOS 或 Linux 的獨立暫存目錄測試 2 MiB 讀寫與取消時的檔案清理。

## Direct I/O

| 平台 | 行為 |
|------|------|
| Windows | `FILE_FLAG_NO_BUFFERING` + `WRITE_THROUGH` |
| macOS | `fcntl(F_NOCACHE)` + `WriteThrough` |
| Linux | `WriteThrough`（最佳努力） |

## 注意

- 使用暫存檔（`SSDMark_*_Test.tmp`），結束後刪除
- 傳輸曲線的位置對應暫存檔內的偏移量，不代表實體磁碟位置。
- 快速測試沿用 Q/T 項目名稱，實際以同步 I/O 分批執行。每批次數列在項目下方，Q/T 名稱不代表實際並行深度或執行緒數。
- 儀表顯示本次測試的實測峰值。

## License

MIT
