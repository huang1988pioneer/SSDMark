# SSDMark — SSD 效能監控

Windows 磁碟效能工具，深色儀表板介面：

- **磁碟區選擇**：側欄列出本機固定／抽取式磁碟區，一鍵切換
- **最大讀／寫速度**：半圓儀表顯示峰值（Quick Test SEQ1M 或傳輸曲線 Maximum）
- **SSD 資訊**：型號、介面、序號、檔案系統、剩餘容量
- **傳輸曲線**：HD Tune 風格循序讀寫曲線 + Min / Max / Avg / Access / Burst
- **Quick Test**：CrystalDiskMark 風格四項（SEQ / RND）

## 介面

參考「SSD 效能監控」風格的深色儀表板：

| 區域 | 說明 |
|------|------|
| 左側邊欄 | 磁碟區列表 + 導覽（效能總覽 / 傳輸曲線 / Quick Test / 設定） |
| 效能總覽 | SSD 資訊、最大讀寫儀表、讀寫曲線、進階指標 |
| 傳輸曲線 | 全寬 Transfer Rate 圖 + 統計卡 |
| Quick Test | 四列讀寫結果 + 單位切換 |
| 測試設定 | 測試大小、區塊、取樣、Direct I/O、寫入曲線 |

## 建置與執行

```powershell
cd D:\codex\SSDMark
dotnet build SSDMark\SSDMark.csproj -c Release
dotnet run -c Release --project SSDMark\SSDMark.csproj
```

```
SSDMark\bin\Release\net8.0-windows\SSDMark.exe
```

## 使用建議

1. 左側選擇磁碟區
2. **Quick Test**：快速得到最大循序讀寫（儀表會更新）
3. **傳輸曲線測試**：沿測試檔範圍掃描，繪製速度曲線
4. 系統碟會提示確認；建議開啟 **Direct I/O**
5. 測試結束可 **匯出報告**

## 注意

- 使用暫存檔（`SSDMark_*_Test.tmp`），結束後刪除
- **不是** raw 實體碟全碟掃描
- 儀表顯示的是**實測峰值**，非原廠規格標籤

## License

MIT
