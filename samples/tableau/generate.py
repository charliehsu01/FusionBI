"""產生「轉移報表」功能用的 Tableau 測試工作簿與資料。

輸出（都在這個資料夾）：
  銷售分析.twb      工作簿 XML（連 SQL Server，無擷取）
  銷售分析.twbx     封裝工作簿：.twb + 擷取檔佔位 + 圖片
  data/*.csv        四張資料表
  data/SalesDW.sql  SQL Server 建表與資料
  ../../data/samples/migration/  轉移報表「用範例工作簿試試」用的內建範例資料（CSV + sample.twbx）

執行：python3 samples/tableau/generate.py
內容是手寫出來、照 Tableau 2024.1 格式的假工作簿，資料都是隨機產生的。
"""

from __future__ import annotations

import csv
import io
import random
import struct
import zipfile
import zlib
import xml.etree.ElementTree as ET
from datetime import date, timedelta
from pathlib import Path

HERE = Path(__file__).resolve().parent
USER_NS = "http://www.tableausoftware.com/xml/user"
ET.register_namespace("user", USER_NS)
U = "{%s}" % USER_NS

rng = random.Random(42)

# ---------------------------------------------------------------- 資料

REGIONS = {
    "北區": ["台北市", "新北市", "桃園市", "新竹市", "基隆市"],
    "中區": ["台中市", "彰化縣", "南投縣", "苗栗縣"],
    "南區": ["台南市", "高雄市", "屏東縣", "嘉義市"],
    "東區": ["花蓮縣", "台東縣", "宜蘭縣"],
}
REPS = {"北區": "amy@fusionbi.test", "中區": "cat@fusionbi.test",
        "南區": "dan@fusionbi.test", "東區": "amy@fusionbi.test"}
SEGMENTS = ["Corporate", "Consumer", "Home Office"]
SURNAMES = "陳林黃張李王吳劉蔡楊許鄭謝洪郭邱曾廖賴徐"
COMPANY = ["科技", "貿易", "實業", "商行", "設計", "工程", "顧問", "餐飲"]

CATALOG = {
    "3C 家電": {"筆記型電腦": (28000, 52000), "螢幕": (4500, 15000),
               "耳機": (900, 8000), "行動電源": (500, 1800)},
    "辦公用品": {"影印紙": (120, 450), "文具組": (80, 600),
               "收納盒": (150, 900), "白板": (800, 3500)},
    "家具": {"辦公椅": (2500, 18000), "書桌": (3500, 22000),
           "書櫃": (2800, 12000), "會議桌": (12000, 45000)},
}
COST_RATIO = {"3C 家電": (0.78, 0.9), "辦公用品": (0.55, 0.7), "家具": (0.62, 0.8)}


def make_customers():
    rows = []
    for i in range(1, 161):
        region = rng.choice(list(REGIONS))
        segment = rng.choices(SEGMENTS, weights=[3, 5, 2])[0]
        if segment == "Corporate":
            name = rng.choice(["宏", "聯", "達", "信", "邦", "富"]) + rng.choice(["泰", "興", "昌", "源", "華"]) + rng.choice(COMPANY) + "股份有限公司"
        else:
            name = rng.choice(SURNAMES) + rng.choice("志家怡雅冠宗建俊淑美") + rng.choice("明豪婷玲宏文君華")
        rows.append({
            "customer_id": i, "customer_name": name, "segment": segment,
            "city": rng.choice(REGIONS[region]), "region": region,
            "sales_rep": REPS[region],
        })
    return rows


def make_products():
    rows, pid = [], 1
    for cat, subs in CATALOG.items():
        for sub, (lo, hi) in subs.items():
            for n in range(1, 4):
                price = round(rng.uniform(lo, hi), -1)
                rows.append({"product_id": pid, "product_name": f"{sub} {chr(64 + n)} 款",
                             "category": cat, "sub_category": sub, "unit_price": int(price)})
                pid += 1
    return rows


def make_orders(customers, products):
    rows, oid = [], 100001
    day = date(2024, 1, 1)
    while day <= date(2025, 12, 31):
        base = 3.2 if day.year == 2024 else 3.7           # 2025 年成長
        if day.month in (11, 12):
            base *= 1.5                                    # 年底旺季
        if day.weekday() >= 5:
            base *= 0.4
        for _ in range(int(rng.gauss(base, 1.2)) if base > 0 else 0):
            c = rng.choice(customers)
            p = rng.choice(products)
            qty = rng.randint(1, 3) if p["unit_price"] > 10000 else rng.randint(1, 12)
            disc = rng.choice([0, 0, 0, 0, 0.05, 0.1, 0.2])
            sales = round(p["unit_price"] * qty * (1 - disc))
            lo, hi = COST_RATIO[p["category"]]
            cost = sales * rng.uniform(lo, hi) + (p["unit_price"] * qty * disc * 0.6)
            rows.append({
                "order_id": oid, "order_date": day.isoformat(),
                "ship_date": (day + timedelta(days=rng.choice([1, 1, 2, 2, 3, 4, 5, 7]))).isoformat(),
                "customer_id": c["customer_id"], "product_id": p["product_id"],
                "quantity": qty, "discount": disc, "sales": sales,
                "profit": round(sales - cost), "shipping_cost": round(60 + sales * 0.015),
            })
            oid += 1
        day += timedelta(days=1)
    return rows


def make_target_actual(targets, orders, customers):
    """自訂 SQL「業績目標」查詢的結果：目標加上實際金額（內建範例用，因為範例資料不能跑 SQL Server 語法）。"""
    region_of = {c["customer_id"]: c["region"] for c in customers}
    actual: dict[tuple[str, str], int] = {}
    for o in orders:
        key = (region_of[o["customer_id"]], o["order_date"][:7] + "-01")
        actual[key] = actual.get(key, 0) + o["sales"]
    return [{**t, "actual_amount": actual.get((t["region"], t["target_month"]), 0)} for t in targets]


def make_targets(orders, customers):
    region_of = {c["customer_id"]: c["region"] for c in customers}
    actual: dict[tuple[str, str], int] = {}
    for o in orders:
        key = (region_of[o["customer_id"]], o["order_date"][:7] + "-01")
        actual[key] = actual.get(key, 0) + o["sales"]
    return [{"region": r, "target_month": m, "target_amount": int(round(v * rng.uniform(0.9, 1.15), -3))}
            for (r, m), v in sorted(actual.items(), key=lambda kv: (kv[0][1], kv[0][0]))]


# ---------------------------------------------------------------- 工作簿

DS = "federated.0k2m9x41a8d1xt1b3zq7c0"
DS2 = "federated.1p8v3n05w2h7gq1d6m4ra9"
CONN = "sqlserver.0yq1u6l1s5n9ar17d0pmk"
DSREF = f"[{DS}]"
OBJ = {"orders": "orders_8C1A6F2E0B7D4E59A3C1F0B2D9E4A7C6",
       "customers": "customers_2F7B9D1C4E6A4B38B0D5C7E9A1F3B5D2",
       "products": "products_5A3E8C1F7B2D4C69A4E0B6D8F2C1E9A7"}

# (表, 欄位, 資料型別, remote-type, 角色, 型別, 中文名稱)
COLUMNS = [
    ("orders", "order_id", "integer", 3, "dimension", "ordinal", "訂單編號"),
    ("orders", "order_date", "date", 7, "dimension", "ordinal", "訂單日期"),
    ("orders", "ship_date", "date", 7, "dimension", "ordinal", "出貨日期"),
    ("orders", "customer_id", "integer", 3, "dimension", "ordinal", None),
    ("orders", "product_id", "integer", 3, "dimension", "ordinal", None),
    ("orders", "quantity", "integer", 3, "measure", "quantitative", "數量"),
    ("orders", "discount", "real", 5, "measure", "quantitative", "折扣"),
    ("orders", "sales", "real", 5, "measure", "quantitative", "銷售額"),
    ("orders", "profit", "real", 5, "measure", "quantitative", "利潤"),
    ("orders", "shipping_cost", "real", 5, "measure", "quantitative", "運費"),
    ("customers", "customer_id", "integer", 3, "dimension", "ordinal", None),
    ("customers", "customer_name", "string", 130, "dimension", "nominal", "客戶名稱"),
    ("customers", "segment", "string", 130, "dimension", "nominal", "客群"),
    ("customers", "city", "string", 130, "dimension", "nominal", "城市"),
    ("customers", "region", "string", 130, "dimension", "nominal", "區域"),
    ("customers", "sales_rep", "string", 130, "dimension", "nominal", "業務"),
    ("products", "product_id", "integer", 3, "dimension", "ordinal", None),
    ("products", "product_name", "string", 130, "dimension", "nominal", "商品名稱"),
    ("products", "category", "string", 130, "dimension", "nominal", "類別"),
    ("products", "sub_category", "string", 130, "dimension", "nominal", "子類別"),
    ("products", "unit_price", "real", 5, "measure", "quantitative", "單價"),
]

# 計算欄位：(內部名稱, 中文名稱, 資料型別, 角色, 型別, 公式, 備註)
# 備註說明這個欄位在轉換時預期會怎樣，README 也有同一張表。
CALCS = [
    ("Calculation_1024508918011904", "利潤率", "real", "measure", "quantitative",
     "SUM([profit]) / SUM([sales])", "聚合比率"),
    ("Calculation_1024508918034433", "出貨天數", "integer", "measure", "quantitative",
     "DATEDIFF('day', [order_date], [ship_date])", "日期函數"),
    ("Calculation_1024508918047746", "訂單規模", "string", "dimension", "nominal",
     "IF [sales] >= 50000 THEN '大單'\nELSEIF [sales] >= 10000 THEN '中單'\nELSE '一般' END", "IF / ELSEIF"),
    ("Calculation_1024508918059011", "客群中文", "string", "dimension", "nominal",
     "CASE [segment]\nWHEN 'Corporate' THEN '企業'\nWHEN 'Consumer' THEN '個人'\nELSE '小型辦公室' END", "CASE"),
    ("Calculation_1024508918062596", "運費佔比", "real", "measure", "quantitative",
     "IIF(SUM([sales]) = 0, 0, SUM([shipping_cost]) / SUM([sales]))", "IIF"),
    ("Calculation_1024508918077189", "城市區域", "string", "dimension", "nominal",
     "[city] + ' / ' + [region]", "字串相加"),
    ("Calculation_1024508918080774", "訂單數", "integer", "measure", "quantitative",
     "COUNTD([order_id])", "COUNTD"),
    ("Calculation_1024508918094215", "客戶首購日", "date", "dimension", "ordinal",
     "{ FIXED [customer_id] : MIN([order_date]) }", "LOD FIXED"),
    ("Calculation_1024508918107528", "新客戶", "boolean", "dimension", "nominal",
     "YEAR([Calculation_1024508918094215]) = YEAR([order_date])", "引用其他計算欄位"),
    ("Calculation_1024508918111877", "累計銷售", "real", "measure", "quantitative",
     "RUNNING_SUM(SUM([sales]))", "表計算"),
    ("Calculation_1024508918125090", "去年同期銷售", "real", "measure", "quantitative",
     "LOOKUP(ZN(SUM([sales])), -12)", "表計算 LOOKUP"),
    ("Calculation_1024508918136451", "年增率", "real", "measure", "quantitative",
     "(ZN(SUM([sales])) - [Calculation_1024508918125090]) / ABS([Calculation_1024508918125090])", "依賴表計算"),
    ("Calculation_1024508918140932", "銷售排名", "integer", "measure", "quantitative",
     "RANK(SUM([sales]))", "RANK"),
    ("Calculation_1024508918153217", "只看自己的區域", "boolean", "dimension", "nominal",
     "USERNAME() = [sales_rep] OR ISMEMBEROF('業務主管')", "列層級安全性"),
    ("Calculation_1024508918164580", "折扣後單價", "real", "measure", "quantitative",
     "SUM([sales]) / SUM([quantity])", "聚合"),
    ("Calculation_1024508918177903", "訂單月份", "date", "dimension", "ordinal",
     "DATETRUNC('month', [order_date])", "DATETRUNC"),
]
CALC = {c[1]: c[0] for c in CALCS}


def sub(parent, tag, text=None, **attrs):
    el = ET.SubElement(parent, tag, {k.replace("__", ":") if not k.startswith("{") else k: str(v)
                                     for k, v in attrs.items() if v is not None})
    if text is not None:
        el.text = text
    return el


def ci(field, deriv, kind, pivot="key"):
    """column-instance 的名稱，例如 [sum:sales:qk]。"""
    short = {"None": "none", "Sum": "sum", "CountD": "ctd", "Month-Trunc": "tmn", "Year": "yr",
             "User": "usr", "Avg": "avg", "Month": "mn", "Day-Trunc": "tdy"}[deriv]
    return f"[{short}:{field}:{kind}]"


def build_parameters(root_ds):
    ds = sub(root_ds, "datasource", hasconnection="false", inline="true", name="Parameters", version="18.1")
    sub(ds, "aliases", enabled="yes")
    p1 = sub(ds, "column", caption="前 N 名", datatype="integer", name="[Parameter 1]",
             **{"param-domain-type": "range"}, role="measure", type="quantitative", value="10")
    sub(p1, "calculation", **{"class": "tableau"}, formula="10")
    sub(p1, "range", granularity="5", max="30", min="5")
    p2 = sub(ds, "column", caption="分析指標", datatype="string", name="[Parameter 2]",
             **{"param-domain-type": "list"}, role="measure", type="nominal", value='"銷售額"')
    sub(p2, "calculation", **{"class": "tableau"}, formula='"銷售額"')
    members = sub(p2, "members")
    for m in ("銷售額", "利潤", "數量"):
        sub(members, "member", value=f'"{m}"')


def metadata_record(parent, table, col, dtype, rtype):
    local = f"[{col}]" if table == "orders" or col not in ("customer_id", "product_id") else f"[{col} ({table})]"
    rec = sub(parent, "metadata-record", **{"class": "column"})
    sub(rec, "remote-name", col)
    sub(rec, "remote-type", str(rtype))
    sub(rec, "local-name", local)
    sub(rec, "parent-name", f"[{table}]")
    sub(rec, "remote-alias", col)
    sub(rec, "ordinal", str(next(i for i, c in enumerate(COLUMNS, 1) if c[:2] == (table, col))))
    sub(rec, "local-type", dtype)
    sub(rec, "aggregation", "Sum" if dtype in ("integer", "real") else "Count")
    sub(rec, "contains-null", "true")
    sub(rec, "_.fcp.ObjectModelEncapsulateLegacy.true...object-id", f"[{OBJ[table]}]")


def build_sales_ds(root_ds):
    ds = sub(root_ds, "datasource", caption="銷售資料", inline="true", name=DS, version="18.1")
    conn = sub(ds, "connection", **{"class": "federated"})
    named = sub(sub(conn, "named-connections"), "named-connection", caption="sql-bi.corp.example.local", name=CONN)
    sub(named, "connection", authentication="sqlserver", **{"class": "sqlserver"}, dbname="SalesDW",
        **{"odbc-native-protocol": "", "one-time-sql": ""}, server="sql-bi.corp.example.local",
        username="tableau_reader", workgroup_auth_mode="as-is")
    # 舊版相容用的 join（Tableau 2020.2 之後仍會寫一份）
    legacy = sub(conn, "_.fcp.ObjectModelEncapsulateLegacy.false...relation", join="inner", type="join")
    cl = sub(sub(legacy, "clause", type="join"), "expression", op="=")
    sub(cl, "expression", op="[orders].[product_id]")
    sub(cl, "expression", op="[products].[product_id]")
    inner = sub(legacy, "relation", join="inner", type="join")
    cl2 = sub(sub(inner, "clause", type="join"), "expression", op="=")
    sub(cl2, "expression", op="[orders].[customer_id]")
    sub(cl2, "expression", op="[customers].[customer_id]")
    for t in ("orders", "customers"):
        sub(inner, "relation", connection=CONN, name=t, table=f"[dbo].[{t}]", type="table")
    sub(legacy, "relation", connection=CONN, name="products", table="[dbo].[products]", type="table")
    sub(conn, "_.fcp.ObjectModelEncapsulateLegacy.true...relation", connection=CONN, name="orders",
        table="[dbo].[orders]", type="table")
    cols_el = sub(conn, "cols")
    for t, c, *_ in COLUMNS:
        local = f"[{c}]" if t == "orders" or c not in ("customer_id", "product_id") else f"[{c} ({t})]"
        sub(cols_el, "map", key=local, value=f"[{t}].[{c}]")
    recs = sub(conn, "metadata-records")
    for t, c, dtype, rtype, *_ in COLUMNS:
        metadata_record(recs, t, c, dtype, rtype)

    sub(ds, "aliases", enabled="yes")
    for t, c, dtype, _, role, typ, caption in COLUMNS:
        if caption is None:
            continue
        attrs = dict(caption=caption, datatype=dtype, name=f"[{c}]", role=role, type=typ)
        if c == "city":
            attrs["semantic-role"] = "[City].[Name]"
        if c in ("sales", "profit", "shipping_cost", "unit_price"):
            attrs["default-format"] = "n#,##0"
        if c == "discount":
            attrs["default-format"] = "p0%"
        if c == "shipping_cost":
            attrs["hidden"] = "true"
        col = sub(ds, "column", **attrs)
        if c == "segment":
            al = sub(col, "aliases")
            for k, v in (("Corporate", "企業"), ("Consumer", "個人"), ("Home Office", "小型辦公室")):
                sub(al, "alias", key=f'"{k}"', value=v)
    for name, caption, dtype, role, typ, formula, _ in CALCS:
        attrs = dict(caption=caption, datatype=dtype, name=f"[{name}]", role=role, type=typ)
        if caption in ("利潤率", "運費佔比", "年增率"):
            attrs["default-format"] = "p0.0%"
        col = sub(ds, "column", **attrs)
        sub(col, "calculation", **{"class": "tableau"}, formula=formula)
        if caption in ("累計銷售", "去年同期銷售", "年增率", "銷售排名"):
            sub(col, "table-calc", ordering_type="Rows")
    sub(ds, "column-instance", column="[region]", derivation="None", name="[none:region:nk]",
        pivot="key", type="nominal")
    sub(ds, "layout", **{"dim-ordering": "alphabetic", "measure-ordering": "alphabetic", "show-structure": "true"})
    sub(ds, "semantic-values").append(ET.fromstring(
        '<semantic-value key="[Country].[Name]" value="&quot;台灣&quot;" />'))
    # 資料來源篩選：列層級安全性
    f = sub(ds, "filter", **{"class": "categorical"}, column=f"[{CALC['只看自己的區域']}]",
            **{"filter-group": "14"})
    sub(f, "groupfilter", function="member", level=f"[{CALC['只看自己的區域']}]", member="true",
        **{U + "ui-domain": "database", U + "ui-enumeration": "inclusive", U + "ui-marker": "enumerate"})
    # 物件模型（關聯）
    for t, oid in OBJ.items():
        sub(ds, "_.fcp.ObjectModelTableType.true...column", caption=t, datatype="table",
            name=f"[__tableau_internal_object_id__].[{oid}]", role="measure", type="quantitative")
    og = sub(ds, "_.fcp.ObjectModelEncapsulateLegacy.true...object-graph")
    objs = sub(og, "objects")
    for t, oid in OBJ.items():
        o = sub(objs, "object", caption=t, id=oid)
        sub(sub(o, "properties", context=""), "relation", connection=CONN, name=t,
            table=f"[dbo].[{t}]", type="table")
    rels = sub(og, "relationships")
    for other, key in (("customers", "customer_id"), ("products", "product_id")):
        r = sub(rels, "relationship")
        e = sub(r, "expression", op="=")
        sub(e, "expression", op=f"[{key}]")
        sub(e, "expression", op=f"[{key} ({other})]")
        sub(r, "first-end-point", **{"object-id": OBJ["orders"]})
        sub(r, "second-end-point", **{"object-id": OBJ[other]})
    return ds


def build_target_ds(root_ds):
    ds = sub(root_ds, "datasource", caption="業績目標（自訂 SQL）", inline="true", name=DS2, version="18.1")
    conn = sub(ds, "connection", **{"class": "federated"})
    named = sub(sub(conn, "named-connections"), "named-connection", caption="sql-bi.corp.example.local", name=CONN)
    sub(named, "connection", authentication="sqlserver", **{"class": "sqlserver"}, dbname="SalesDW",
        server="sql-bi.corp.example.local", username="tableau_reader")
    sql = ("SELECT t.region,\n       t.target_month,\n       t.target_amount,\n"
           "       SUM(o.sales) AS actual_amount\nFROM dbo.sales_targets t\n"
           "LEFT JOIN dbo.customers c ON c.region = t.region\n"
           "LEFT JOIN dbo.orders o ON o.customer_id = c.customer_id\n"
           "     AND o.order_date >= t.target_month\n"
           "     AND o.order_date < DATEADD(month, 1, t.target_month)\n"
           "WHERE t.target_month >= <[Parameters].[Parameter 3]>\n"
           "GROUP BY t.region, t.target_month, t.target_amount")
    sub(conn, "relation", connection=CONN, name="自訂 SQL 查詢", type="text").text = sql
    recs = sub(conn, "metadata-records")
    for i, (c, dtype, rtype) in enumerate((("region", "string", 130), ("target_month", "date", 7),
                                           ("target_amount", "real", 5), ("actual_amount", "real", 5)), 1):
        rec = sub(recs, "metadata-record", **{"class": "column"})
        for tag, val in (("remote-name", c), ("remote-type", str(rtype)), ("local-name", f"[{c}]"),
                         ("parent-name", "[自訂 SQL 查詢]"), ("ordinal", str(i)), ("local-type", dtype)):
            sub(rec, tag, val)
    sub(ds, "aliases", enabled="yes")
    for c, cap, dtype, role, typ in (("region", "區域", "string", "dimension", "nominal"),
                                     ("target_month", "目標月份", "date", "dimension", "ordinal"),
                                     ("target_amount", "目標金額", "real", "measure", "quantitative"),
                                     ("actual_amount", "實際金額", "real", "measure", "quantitative")):
        sub(ds, "column", caption=cap, datatype=dtype, name=f"[{c}]", role=role, type=typ)
    col = sub(ds, "column", caption="達成率", datatype="real", name="[Calculation_2048117735120384]",
              role="measure", type="quantitative", **{"default-format": "p0%"})
    sub(col, "calculation", **{"class": "tableau"}, formula="SUM([actual_amount]) / SUM([target_amount])")
    return ds


def add_param3(root_ds):
    params = root_ds.find("datasource[@name='Parameters']")
    p3 = sub(params, "column", caption="起始月份", datatype="date", name="[Parameter 3]",
             **{"param-domain-type": "any"}, role="measure", type="quantitative", value="#2025-01-01#")
    sub(p3, "calculation", **{"class": "tableau"}, formula="#2025-01-01#")


class Sheet:
    """一張工作表。fields: (欄位, derivation, kind) 依需要宣告 column-instance。"""

    def __init__(self, name, mark, rows="", cols="", ds=DS):
        self.name, self.mark, self.rows, self.cols, self.ds = name, mark, rows, cols, ds
        self.instances: list[tuple[str, str, str]] = []
        self.encodings: list[tuple[str, str]] = []
        self.filters: list[ET.Element] = []
        self.sorts: list[dict] = []
        self.title = None

    def use(self, field, deriv="None", kind="nk"):
        self.instances.append((field, deriv, kind))
        return f"[{self.ds}].{ci(field, deriv, kind)}"

    def build(self, parent):
        ws = sub(parent, "worksheet", name=self.name)
        if self.title:
            lt = sub(sub(ws, "layout-options"), "title")
            sub(sub(lt, "formatted-text"), "run", self.title)
        table = sub(ws, "table")
        view = sub(table, "view")
        dss = sub(view, "datasources")
        caption = "銷售資料" if self.ds == DS else "業績目標（自訂 SQL）"
        sub(dss, "datasource", caption=caption, name=self.ds)
        if any("Parameter" in f for f, *_ in self.instances):
            sub(dss, "datasource", name="Parameters")
        dep = sub(view, "datasource-dependencies", datasource=self.ds)
        declared, seen = set(), set()
        for field, deriv, kind in self.instances:
            if "Parameter" in field or (field, deriv, kind) in seen:
                continue
            seen.add((field, deriv, kind))
            if field not in declared:
                declared.add(field)
                calc = next((c for c in CALCS if c[0] == field), None)
                if calc:
                    col = sub(dep, "column", caption=calc[1], datatype=calc[2], name=f"[{field}]",
                              role=calc[3], type=calc[4])
                    sub(col, "calculation", **{"class": "tableau"}, formula=calc[5])
                else:
                    meta = next((c for c in COLUMNS if c[1] == field), None)
                    if meta:
                        sub(dep, "column", caption=meta[6] or field, datatype=meta[2], name=f"[{field}]",
                            role=meta[4], type=meta[5])
                    else:
                        sub(dep, "column", name=f"[{field}]")
            name = ci(field, deriv, kind)
            sub(dep, "column-instance", column=f"[{field}]", derivation=deriv, name=name, pivot="key",
                type={"nk": "nominal", "qk": "quantitative", "ok": "ordinal"}[kind])
        for f in self.filters:
            view.append(f)
        for s in self.sorts:
            sub(view, "sort", **s)
        sub(view, "aggregation", value="true")
        sub(table, "style")
        panes = sub(table, "panes")
        pane = sub(panes, "pane", **{"selection-relaxation-option": "selection-relaxation-allow"})
        sub(sub(pane, "view"), "breakdown", value="auto")
        sub(pane, "mark", **{"class": self.mark})
        if self.encodings:
            enc = sub(pane, "encodings")
            for kind, col in self.encodings:
                sub(enc, kind, column=col)
        sub(table, "rows", self.rows or None)
        sub(table, "cols", self.cols or None)
        sub(ws, "simple-id", uuid="{%08X-0000-4000-8000-%012X}" % (zlib.crc32(self.name.encode()), len(self.name)))


def categorical_filter(column, level, members):
    f = ET.Element("filter", {"class": "categorical", "column": column})
    g = sub(f, "groupfilter", function="union", **{U + "ui-domain": "database",
                                                    U + "ui-enumeration": "inclusive", U + "ui-marker": "enumerate"})
    for m in members:
        sub(g, "groupfilter", function="member", level=level, member=f'"{m}"')
    return f


def top_filter(column, level, by):
    f = ET.Element("filter", {"class": "categorical", "column": column})
    g = sub(f, "groupfilter", count="[Parameters].[Parameter 1]", end="top", function="end", units="records",
            **{U + "ui-marker": "end", U + "ui-top-by-field": "true"})
    g2 = sub(g, "groupfilter", direction="DESC", expression=by, function="order", **{U + "ui-marker": "order"})
    sub(g2, "groupfilter", function="level-members", level=level,
        **{U + "ui-enumeration": "all", U + "ui-marker": "enumerate"})
    return f


def date_filter(column, lo, hi):
    f = ET.Element("filter", {"class": "quantitative", "column": column, "included-values": "in-range"})
    sub(f, "min", f"#{lo}#")
    sub(f, "max", f"#{hi}#")
    return f


def build_sheets():
    sheets = []

    s = Sheet("KPI 銷售額", "Text")
    s.encodings.append(("text", s.use("sales", "Sum", "qk")))
    s.title = "總銷售額"
    sheets.append(s)

    s = Sheet("KPI 利潤率", "Text")
    s.encodings.append(("text", s.use(CALC["利潤率"], "User", "qk")))
    s.title = "利潤率"
    sheets.append(s)

    s = Sheet("KPI 訂單數", "Text")
    s.encodings.append(("text", s.use(CALC["訂單數"], "User", "qk")))
    s.title = "訂單數"
    sheets.append(s)

    s = Sheet("各類別銷售", "Bar")
    cat = s.use("category")
    s.rows, s.cols = cat, s.use("sales", "Sum", "qk")
    s.encodings += [("color", cat), ("text", s.use("sales", "Sum", "qk"))]
    s.sorts.append({"class": "computed", "column": cat, "direction": "DESC",
                    "using": f"[{DS}].[sum:sales:qk]"})
    sheets.append(s)

    s = Sheet("月銷售趨勢", "Line")
    s.cols = s.use("order_date", "Month-Trunc", "qk")
    s.rows = "(" + s.use("sales", "Sum", "qk") + " + " + s.use("profit", "Sum", "qk") + ")"   # 多度量
    s.encodings.append(("tooltip", s.use(CALC["利潤率"], "User", "qk")))
    s.filters.append(date_filter(f"[{DS}].[none:order_date:qk]", "2024-01-01", "2025-12-31"))
    s.use("order_date", "None", "qk")
    sheets.append(s)

    s = Sheet("區域銷售佔比", "Pie")
    reg = s.use("region")
    s.encodings += [("color", reg), ("wedge-size", s.use("sales", "Sum", "qk")), ("text", reg)]
    sheets.append(s)

    s = Sheet("各區月銷售", "Bar")
    s.cols = s.use("order_date", "Month-Trunc", "qk")
    s.rows = s.use("sales", "Sum", "qk")
    s.encodings.append(("color", s.use("region")))
    s.filters.append(categorical_filter(f"[{DS}].[none:region:nk]", "[none:region:nk]",
                                        ["北區", "中區", "南區", "東區"]))
    sheets.append(s)

    s = Sheet("前 N 名商品", "Bar")
    prod = s.use("product_name")
    s.rows, s.cols = prod, s.use("sales", "Sum", "qk")
    s.use("[Parameters].[Parameter 1]")
    s.filters.append(top_filter(prod, "[none:product_name:nk]", "SUM([sales])"))
    s.sorts.append({"class": "computed", "column": prod, "direction": "DESC", "using": f"[{DS}].[sum:sales:qk]"})
    s.title = "銷售前 <[Parameters].[Parameter 1]> 名商品"
    sheets.append(s)

    s = Sheet("訂單明細", "Text")
    s.rows = "(" + " / ".join([s.use("order_id", "None", "ok"), s.use("order_date", "Day-Trunc", "ok"),
                         s.use("customer_name"), s.use("product_name")]) + ")"
    s.cols = f"[{DS}].[:Measure Names]"
    s.encodings.append(("text", f"[{DS}].[Multiple Values]"))
    f = ET.Element("filter", {"class": "categorical", "column": f"[{DS}].[:Measure Names]"})
    g = sub(f, "groupfilter", function="union", **{U + "ui-enumeration": "inclusive", U + "ui-marker": "enumerate"})
    for m in ("[sum:quantity:qk]", "[sum:sales:qk]", "[sum:profit:qk]"):
        sub(g, "groupfilter", function="member", level="[:Measure Names]", member=f'"[{DS}].{m}"')
    s.filters.append(f)
    for fld in ("quantity", "sales", "profit"):
        s.use(fld, "Sum", "qk")
    sheets.append(s)

    s = Sheet("客戶分布地圖", "Circle")
    s.rows, s.cols = f"[{DS}].[Latitude (generated)]", f"[{DS}].[Longitude (generated)]"
    s.encodings += [("lod", s.use("city")), ("size", s.use("sales", "Sum", "qk")), ("color", s.use("region"))]
    sheets.append(s)

    s = Sheet("出貨天數與銷售", "Circle")
    s.cols = s.use(CALC["出貨天數"], "Avg", "qk")
    s.rows = s.use("sales", "Sum", "qk")
    s.encodings += [("lod", s.use("customer_name")), ("color", s.use(CALC["客群中文"]))]
    sheets.append(s)

    s = Sheet("累計銷售與年增率", "Line")
    s.cols = s.use("order_date", "Month-Trunc", "qk")
    s.rows = "(" + s.use(CALC["累計銷售"], "User", "qk") + " + " + s.use(CALC["年增率"], "User", "qk") + ")"
    sheets.append(s)

    s = Sheet("各區目標達成", "Bar", ds=DS2)
    reg = s.use("region")
    s.rows, s.cols = reg, s.use("Calculation_2048117735120384", "User", "qk")
    s.encodings.append(("color", s.use("Calculation_2048117735120384", "User", "qk")))
    sheets.append(s)

    s = Sheet("客群熱度", "Square")
    s.rows, s.cols = s.use(CALC["客群中文"]), s.use("category")
    s.encodings += [("color", s.use("sales", "Sum", "qk")), ("text", s.use("sales", "Sum", "qk"))]
    sheets.append(s)
    return sheets


def zone(parent, zid, x, y, w, h, **attrs):
    return sub(parent, "zone", h=str(h), id=str(zid), w=str(w), x=str(x), y=str(y), **attrs)


def build_dashboards(root):
    dbs = sub(root, "dashboards")
    # 1. 銷售總覽 1200x800。座標以 100000 為全寬、全高。
    d = sub(dbs, "dashboard", name="銷售總覽")
    sub(d, "style")
    sub(d, "size", maxheight="800", maxwidth="1200", minheight="800", minwidth="1200")
    zs = sub(d, "zones")
    top = zone(zs, 1, 0, 0, 100000, 100000, **{"type-v2": "layout-basic"})
    t = zone(top, 2, 800, 1000, 80000, 6000, **{"type-v2": "text"})
    sub(sub(t, "formatted-text"), "run", "銷售總覽", bold="true", fontsize="20")
    zone(top, 3, 85000, 1000, 14200, 6000, **{"type-v2": "bitmap", "param": "Image/logo.png"})
    for i, name in enumerate(("KPI 銷售額", "KPI 利潤率", "KPI 訂單數")):
        zone(top, 10 + i, 800 + i * 26200, 8000, 25600, 14000, name=name, **{"show-title": "true"})
    zone(top, 20, 80000, 8000, 19200, 7000, name="各區月銷售", param=f"[{DS}].[none:region:nk]",
         mode="checkdropdown", **{"type-v2": "filter", "values": "database"})
    zone(top, 21, 80000, 15000, 19200, 7000, param="[Parameters].[Parameter 1]", mode="slider",
         **{"type-v2": "paramctrl"})
    zone(top, 30, 800, 23000, 39200, 37000, name="各類別銷售")
    zone(top, 31, 40800, 23000, 58400, 37000, name="月銷售趨勢")
    zone(top, 40, 800, 61000, 39200, 38000, name="區域銷售佔比")
    zone(top, 41, 40800, 61000, 58400, 38000, name="各區月銷售")

    # 2. 商品與客戶：自動大小、直向版面容器
    d = sub(dbs, "dashboard", name="商品與客戶")
    sub(d, "style")
    sub(d, "size", sizing_mode="automatic")
    zs = sub(d, "zones")
    top = zone(zs, 1, 0, 0, 100000, 100000, param="vert", **{"type-v2": "layout-flow"})
    row1 = zone(top, 2, 0, 0, 100000, 50000, param="horz", **{"type-v2": "layout-flow"})
    zone(row1, 3, 0, 0, 40000, 50000, name="前 N 名商品")
    zone(row1, 4, 40000, 0, 30000, 50000, name="出貨天數與銷售")
    zone(row1, 5, 70000, 0, 30000, 50000, name="客戶分布地圖")
    row2 = zone(top, 6, 0, 50000, 100000, 50000, param="horz", **{"type-v2": "layout-flow"})
    zone(row2, 7, 0, 50000, 60000, 50000, name="訂單明細")
    zone(row2, 8, 60000, 50000, 40000, 25000, name="客群熱度")
    zone(row2, 9, 60000, 75000, 40000, 25000, **{"type-v2": "web",
                                                 "url": "https://intranet.corp.example.local/sales/faq"})
    zone(zs, 50, 70000, 2000, 28000, 30000, name="累計銷售與年增率", **{"is-floating": "true"})

    # 3. 目標追蹤：只有一張工作表的儀表板
    d = sub(dbs, "dashboard", name="目標追蹤")
    sub(d, "size", maxheight="768", maxwidth="1024", minheight="768", minwidth="1024")
    zs = sub(d, "zones")
    top = zone(zs, 1, 0, 0, 100000, 100000, **{"type-v2": "layout-basic"})
    zone(top, 2, 1000, 1000, 98000, 60000, name="各區目標達成")
    zone(top, 3, 1000, 62000, 98000, 37000, name="累計銷售與年增率")

    # 4. 故事
    st = sub(dbs, "dashboard", name="年度回顧", **{"type-v2": "storyboard"})
    sub(st, "size", maxheight="964", maxwidth="1016", minheight="964", minwidth="1016")
    zs = sub(st, "zones")
    fz = zone(zs, 1, 0, 0, 100000, 100000, **{"type-v2": "flipboard"})
    fb = sub(fz, "flipboard", **{"active-id": "2", "nav-type": "caption", "show-nav-arrows": "true"})
    sps = sub(fb, "story-points")
    sub(sps, "story-point", **{"captured-sheet": "銷售總覽", "id": "1"}, caption="2025 年營收成長")
    sub(sps, "story-point", **{"captured-sheet": "目標追蹤", "id": "2"}, caption="各區目標達成")


def build_actions(root):
    acts = sub(root, "actions")
    a = sub(acts, "action", caption="點類別篩選趨勢", name="[Action1_5E1B0C]")
    sub(a, "activation", **{"auto-clear": "true"}, type="on-select")
    sub(a, "source", dashboard="銷售總覽", type="sheet", worksheet="各類別銷售")
    cmd = sub(a, "command", command="tsc:tsl-filter")
    sub(cmd, "param", name="special-fields", value="all")
    sub(cmd, "param", name="target", value="銷售總覽")
    a = sub(acts, "action", caption="醒目提示區域", name="[Action2_7C3D1E]")
    sub(a, "activation", type="on-hover")
    sub(a, "source", dashboard="銷售總覽", type="sheet", worksheet="區域銷售佔比")
    cmd = sub(a, "command", command="tsc:brush")
    sub(cmd, "param", name="field-captions", value="區域")
    a = sub(acts, "action", caption="開啟商品頁", name="[Action3_9A4F2B]")
    sub(a, "activation", type="on-menu")
    sub(a, "source", dashboard="商品與客戶", type="sheet", worksheet="前 N 名商品")
    sub(a, "link", expression="https://shop.example.local/search?q=<product_name>")


def build_windows(root, sheets):
    wins = sub(root, "windows", **{"source-height": "30"})
    for name in ("銷售總覽", "商品與客戶", "目標追蹤"):
        w = sub(wins, "window", **{"class": "dashboard"}, name=name)
        sub(w, "viewpoints")
    sub(wins, "window", **{"class": "dashboard"}, name="年度回顧")
    for s in sheets:
        attrs = {"class": "worksheet", "name": s.name}
        if s.name.startswith("KPI"):
            attrs["hidden"] = "true"          # 只在儀表板用的工作表會被隱藏
        w = sub(wins, "window", **attrs)
        sub(sub(w, "cards"), "edge", name="left")


def build_workbook(extract: bool) -> bytes:
    root = ET.Element("workbook", {"original-version": "18.1", "source-build": "2024.1.3 (20241.24.0510.0916)",
                                   "source-platform": "win", "version": "18.1"})
    man = sub(root, "document-format-change-manifest")
    for tag in ("_.fcp.ObjectModelEncapsulateLegacy.true...ObjectModelEncapsulateLegacy",
                "_.fcp.ObjectModelTableType.true...ObjectModelTableType", "SheetIdentifierTracking",
                "WindowsPersistSimpleIdentifiers"):
        sub(man, tag)
    prefs = sub(root, "preferences")
    sub(prefs, "preference", name="ui.encoding.shelf.height", value="24")
    sub(root, "repository-location", id="SalesAnalysis", path="/t/corp/workbooks", revision="1.4",
        site="corp")
    root_ds = sub(root, "datasources")
    build_parameters(root_ds)
    add_param3(root_ds)
    ds = build_sales_ds(root_ds)
    build_target_ds(root_ds)
    if extract:
        ex = sub(ds, "extract", count="-1", enabled="true", units="records")
        sub(ex, "connection", access_mode="readonly", authentication="auth-none", author_locale="zh_TW",
            **{"class": "hyper"}, dbname=f"Data/Extracts/{DS.replace('.', '_')}.hyper",
            **{"default-settings": "hyper", "schema": "Extract", "sslmode": "",
               "tablename": "Extract", "update-time": "12/28/2025 02:00:05 AM", "username": "tableau_reader"})
    sheets = build_sheets()
    ws = sub(root, "worksheets")
    for s in sheets:
        s.build(ws)
    build_dashboards(root)
    build_actions(root)
    build_windows(root, sheets)
    ET.indent(root, "  ")
    body = ET.tostring(root, encoding="unicode")
    return ("<?xml version='1.0' encoding='utf-8' ?>\n\n" + body + "\n").encode("utf-8")


def logo_png() -> bytes:
    """畫一個 64x32 的綠色方塊 PNG（不靠外部套件）。"""
    w, h = 64, 32
    raw = b"".join(b"\x00" + bytes((30, 130, 90, 255)) * w for _ in range(h))

    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


# ---------------------------------------------------------------- 輸出

def write_csv(path: Path, rows):
    with path.open("w", newline="", encoding="utf-8-sig") as f:
        w = csv.DictWriter(f, fieldnames=list(rows[0]))
        w.writeheader()
        w.writerows(rows)


def sql_value(v):
    if isinstance(v, str):
        return "N'" + v.replace("'", "''") + "'"
    return str(v)


def write_sql(path: Path, tables):
    ddl = """-- SalesDW 測試資料庫（SQL Server）。由 generate.py 產生。
IF DB_ID(N'SalesDW') IS NULL CREATE DATABASE SalesDW;
GO
USE SalesDW;
GO
DROP TABLE IF EXISTS dbo.orders, dbo.sales_targets, dbo.customers, dbo.products;
GO
CREATE TABLE dbo.customers (
  customer_id   INT PRIMARY KEY,
  customer_name NVARCHAR(100) NOT NULL,
  segment       NVARCHAR(20)  NOT NULL,
  city          NVARCHAR(20)  NOT NULL,
  region        NVARCHAR(10)  NOT NULL,
  sales_rep     NVARCHAR(100) NOT NULL
);
CREATE TABLE dbo.products (
  product_id   INT PRIMARY KEY,
  product_name NVARCHAR(100) NOT NULL,
  category     NVARCHAR(20)  NOT NULL,
  sub_category NVARCHAR(20)  NOT NULL,
  unit_price   DECIMAL(12,2) NOT NULL
);
CREATE TABLE dbo.orders (
  order_id      INT PRIMARY KEY,
  order_date    DATE NOT NULL,
  ship_date     DATE NOT NULL,
  customer_id   INT NOT NULL REFERENCES dbo.customers(customer_id),
  product_id    INT NOT NULL REFERENCES dbo.products(product_id),
  quantity      INT NOT NULL,
  discount      DECIMAL(4,2) NOT NULL,
  sales         DECIMAL(14,2) NOT NULL,
  profit        DECIMAL(14,2) NOT NULL,
  shipping_cost DECIMAL(12,2) NOT NULL
);
CREATE TABLE dbo.sales_targets (
  region        NVARCHAR(10)  NOT NULL,
  target_month  DATE          NOT NULL,
  target_amount DECIMAL(14,2) NOT NULL,
  PRIMARY KEY (region, target_month)
);
GO
"""
    out = io.StringIO()
    out.write(ddl)
    for name, rows in tables:
        cols = ", ".join(rows[0])
        for i in range(0, len(rows), 500):   # SQL Server 一次 INSERT 最多 1000 列
            out.write(f"INSERT INTO dbo.{name} ({cols}) VALUES\n")
            out.write(",\n".join("(" + ", ".join(sql_value(v) for v in r.values()) + ")" for r in rows[i:i + 500]))
            out.write(";\n")
        out.write("GO\n")
    path.write_text(out.getvalue(), encoding="utf-8")


def main():
    customers, products = make_customers(), make_products()
    orders = make_orders(customers, products)
    targets = make_targets(orders, customers)
    data = HERE / "data"
    data.mkdir(exist_ok=True)
    tables = [("customers", customers), ("products", products), ("orders", orders), ("sales_targets", targets)]
    for name, rows in tables:
        write_csv(data / f"{name}.csv", rows)
    write_sql(data / "SalesDW.sql", tables)

    (HERE / "銷售分析.twb").write_bytes(build_workbook(extract=False))
    with zipfile.ZipFile(HERE / "銷售分析.twbx", "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("銷售分析.twb", build_workbook(extract=True))
        # 擷取檔只是佔位：FusionBI 不讀 .hyper，只要確認它被略過。
        z.writestr(f"Data/Extracts/{DS.replace('.', '_')}.hyper",
                   b"HyPe" + b"\x00" * 12 + "測試用佔位檔，不是真的 Hyper 擷取。".encode("utf-8"))
        z.writestr("Image/logo.png", logo_png())
    # 內建範例：轉移報表頁的「用範例工作簿試試」
    sample = HERE.parent.parent / "data" / "samples" / "migration"
    sample.mkdir(parents=True, exist_ok=True)
    for name, rows in [("customers", customers), ("products", products), ("orders", orders),
                       ("target_actual", make_target_actual(targets, orders, customers))]:
        write_csv(sample / f"{name}.csv", rows)
    (sample / "sample.twbx").write_bytes((HERE / "銷售分析.twbx").read_bytes())
    print(f"customers {len(customers)}, products {len(products)}, orders {len(orders)}, targets {len(targets)}")


if __name__ == "__main__":
    main()
