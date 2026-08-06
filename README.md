# SSDMark — SSD 效能監控

跨平台磁碟效能工具（**Avalonia**），深色儀表板介面：

- **磁碟區選擇**：側欄列出本機固定／抽取式磁碟區，一鍵切換
- **最大讀／寫速度**：半圓儀表顯示峰值（Quick Test SEQ1M 或傳輸曲線 Maximum）
- **SSD 資訊**：型號、介面、序號、檔案系統、剩餘容量
- **傳輸曲線**：HD Tune 風格循序讀寫曲線 + Min / Max / Avg / Access / Burst
- **Quick Test**：CrystalDiskMark 風格四項（SEQ / RND）

支援 **macOS / Windows / Linux**。

## 建置與執行

### macOS

```bash
cd SSDMark
dotnet build SSDMark/SSDMark.csproj -c Release
dotnet run -c Release --project SSDMark/SSDMark.csproj
```

或直接：

```bash
dotnet run -c Release --project SSDMark/SSDMark.csproj
```

### Windows

```powershell
dotnet build SSDMark\SSDMark.csproj -c Release
dotnet run -c Release --project SSDMark\SSDMark.csproj
```

### 發佈單檔（macOS arm64）

```bash
dotnet publish SSDMark/SSDMark.csproj -c Release -r osx-arm64 --self-contained true -o publish/osx-arm64
./publish/osx-arm64/SSDMark
```

目標框架：`net10.0`（與本機已安裝的 .NET 執行階段一致）。


## 使用建議

1. 左側選擇磁碟區
2. **Quick Test**：快速得到最大循序讀寫（儀表會更新）
3. **傳輸曲線測試**：沿測試檔範圍掃描，繪製速度曲線
4. 系統碟會提示確認；建議開啟 **Direct I/O**
5. 測試結束可 **匯出報告**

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
