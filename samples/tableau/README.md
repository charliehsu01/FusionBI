# 轉移報表測試工作簿

給「轉移報表」功能測試用的 Tableau 工作簿：台灣四區的銷售資料，2024–2025 年。
工作簿是照 Tableau 2024.1 的 XML 格式產生的，資料是隨機產生的假資料，伺服器名稱與帳號都是假的。

| 檔案 | 內容 |
| --- | --- |
| `銷售分析.twb` | 工作簿 XML，直接連 SQL Server，沒有擷取 |
| `銷售分析.twbx` | 封裝工作簿：`.twb`、擷取檔、`Image/logo.png` |
| `data/SalesDW.sql` | SQL Server 建表與資料（資料庫 `SalesDW`） |
| `data/*.csv` | 同一份資料的 CSV（UTF-8） |
| `generate.py` | 重新產生以上檔案：`python3 samples/tableau/generate.py` |
| `../../data/samples/migration/` | 內建範例資料「範例：Tableau 轉移練習」：`customers`、`products`、`orders`、`target_actual`（自訂 SQL 的結果）與 `sample.twbx`，給轉移報表頁的「用範例工作簿試試」用，也由 `generate.py` 產生 |

`.twbx` 裡的 `.hyper` 只是佔位檔，不是真的擷取，用來確認轉移時有略過它。
這份工作簿不保證能用 Tableau Desktop 開啟。

## 資料

| 資料表 | 列數 | 欄位 |
| --- | --- | --- |
| `customers` | 160 | customer_id, customer_name, segment, city, region, sales_rep |
| `products` | 36 | product_id, product_name, category, sub_category, unit_price |
| `orders` | 1,961 | order_id, order_date, ship_date, customer_id, product_id, quantity, discount, sales, profit, shipping_cost |
| `sales_targets` | 96 | region, target_month, target_amount |

對數字用：2024 年銷售額 23,354,364、利潤率 20.7%；2025 年銷售額 28,213,906、利潤率 19.9%。

## 工作簿裡有什麼

**資料來源**

- `銷售資料`：orders、customers、products 三張表，用關聯（object-graph）連起來；同時保留舊版的 join。欄位有中文名稱，`segment` 有值的別名，`shipping_cost` 隱藏，`city` 有地理角色。
- `業績目標（自訂 SQL）`：自訂 SQL 查詢，裡面引用了參數 `起始月份`。
- 資料來源篩選：`只看自己的區域`（列層級安全性）。
- 參數：`前 N 名`（範圍）、`分析指標`（清單）、`起始月份`（日期）。

**計算欄位與預期轉換結果**

| 欄位 | 公式重點 | 預期 |
| --- | --- | --- |
| 利潤率 | `SUM/SUM` | 規則轉換 |
| 出貨天數 | `DATEDIFF('day', …)` | 規則轉換 |
| 訂單規模 | `IF … ELSEIF … END` | 規則轉換 |
| 客群中文 | `CASE … WHEN` | 規則轉換 |
| 運費佔比 | `IIF` | 規則轉換 |
| 城市區域 | 字串 `+` | 規則轉換（改成 `\|\|`） |
| 訂單數 | `COUNTD` | 規則轉換 |
| 訂單月份 | `DATETRUNC('month', …)` | 規則轉換 |
| 折扣後單價 | `SUM/SUM` | 規則轉換 |
| 客戶首購日 | `{ FIXED … }` | AI 轉換，需要確認 |
| 新客戶 | 引用「客戶首購日」 | 依賴順序正確；需要確認 |
| 累計銷售 | `RUNNING_SUM` | AI 轉換（視窗函數），需要確認 |
| 去年同期銷售 | `LOOKUP(…, -12)` | AI 轉換，需要確認 |
| 年增率 | 引用表計算 | 需要確認 |
| 銷售排名 | `RANK` | AI 轉換（視窗函數），需要確認 |
| 只看自己的區域 | `USERNAME()`、`ISMEMBEROF` | 不轉換，列在未轉移項目 |
| 達成率（業績目標） | `SUM/SUM` | 規則轉換 |

**工作表與預期圖表**

| 工作表 | Tableau | 預期 FusionBI |
| --- | --- | --- |
| KPI 銷售額 / 利潤率 / 訂單數 | 文字、單一度量（隱藏工作表） | KPI |
| 各類別銷售 | 長條（橫向），依銷售排序 | 橫條圖 |
| 月銷售趨勢 | 折線，兩個度量，日期篩選 | 折線圖 |
| 區域銷售佔比 | 圓餅 | 圓餅圖 |
| 各區月銷售 | 長條 + 顏色維度 | 堆疊長條 |
| 前 N 名商品 | 長條 + 前 N 篩選（參數） | 排名清單或橫條圖，前 10 名 |
| 訂單明細 | 文字表，度量名稱 / 度量值 | 表格 |
| 客戶分布地圖 | 地圖 | 不支援，改成表格並標示 |
| 出貨天數與銷售 | 圓點，兩個度量 | 散佈圖 |
| 累計銷售與年增率 | 折線，表計算 | 折線圖，需要確認 |
| 各區目標達成 | 長條（自訂 SQL 來源） | 橫條圖 |
| 客群熱度 | 方塊，顏色為度量 | 熱圖 |

**儀表板**

| 儀表板 | 重點 |
| --- | --- |
| 銷售總覽 | 固定 1200×800；文字標題、圖片（不轉）、三個 KPI、區域篩選、參數滑桿、四張圖 |
| 商品與客戶 | 自動大小、巢狀直向 / 橫向容器、網頁物件（不轉）、一張浮動工作表 |
| 目標追蹤 | 固定 1024×768，兩張圖 |
| 年度回顧 | 故事（兩個故事點），不轉，列在未轉移項目 |

**動作**：篩選（轉成交叉篩選）、醒目提示、網址（後兩種列在未轉移項目）。

## 接上資料

- 最快：在轉移報表頁按「**用範例工作簿試試**」，資料表會直接對應到內建的練習資料。

- 有 SQL Server：執行 `data/SalesDW.sql`，建立 `SalesDW` 資料庫，再到 FusionBI 設定資料庫連線並開放四張表。
- 沒有 SQL Server：可以先把 `data/*.csv` 上傳成資料集，用來試計算欄位與圖表。
