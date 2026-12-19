# Add-in riêng của X-MCP (độc lập Dhcb-Tools)

Bridge HTTP chạy **trong** tiến trình AutoCAD (không COM, không cần Dhcb-Tools). Hub X-MCP tự dùng nó khi nó đang chạy,
nếu không thì dự phòng bằng bridge của Dhcb-Tools (`XMCP_CAD_BRIDGE=auto|xmcp|dhcb` để ép).

## Trạng thái (bản 0.3.1)

- **Đọc**: `drawing_info`, `layers`, `blocks`, `text`, `stats`.
- **Ghi có kiểm soát** (`POST /execute`, hub dùng qua `cad_preview` → `cad_commit`):
  - `layer_create`: tạo layer mới, không sửa layer có sẵn.
  - `layer_set`: đổi tắt/đóng băng/khoá/màu của layer đã có (từ chối layer xref và việc đóng băng layer hiện hành).
  - `text_replace`: thay chuỗi trong TEXT/MTEXT không gian mô hình, bỏ qua layer khoá, tối đa 5000 phần tử.
  - `block_insert`: chèn block từ kho block MEP (`name` dạng Hệ-PK-Loại-Cỡ / Hệ-ONG-Cỡ, `x`, `y`, tuỳ chọn `rotationDeg`, `scale`,
    `layer`, `colorIndex`) vào không gian mô hình; nhập định nghĩa từ `KHO-BLOCK-MEP.dwg` nếu bản vẽ chưa có, tạo layer cùng tên block nếu
    chưa có, từ chối layer khoá/đóng băng. Đường dẫn kho do hub điền (add-in chỉ nhận file tên `KHO-BLOCK-MEP.dwg`, không nhận UNC).
    Đã chạy thật: `docs/bang-chung/giai-doan-4/block-insert-that.md`.
  - `entity_delete`: xoá theo handle (tối đa 500); từ chối cả lệnh nếu có handle không thấy hoặc ở layer khoá.
  Mặc định `dryRun`: chỉ tính và cấp `previewToken`. Ghi thật cần token còn hạn 10 phút, dùng **một lần** (tiêu thụ trước khi
  ghi), khớp lệnh + cấu hình + tài liệu của lần xem trước; ghi trong một giao dịch, lỗi thì huỷ cả giao dịch.
  Chưa có job dài/`/cancel`; chưa gộp thành một bước UNDO riêng.
- **Giao diện (0.2.0)**: tab ribbon **X-MCP** với nút *Trạng thái* (lệnh `XMCPSTATUS`: bridge đang nghe ở đâu, hub 8930 có sống không)
  và *Log hub* (lệnh `XMCPLOG`: mở `%LOCALAPPDATA%\xmcp\hub.log`). Chỉ đọc, không đổi bản vẽ. Tab dựng lại khi đổi workspace.
- Chỉ AutoCAD 2026 (.NET 10), đã chạy thử thật trên AutoCAD 2026. Chưa có Revit, chưa có các năm AutoCAD khác.
- Nghe `127.0.0.1:8776` (đổi bằng `XMCP_AUTOCAD_PORT`), token riêng, từ chối `Origin`/`Sec-Fetch-Site`, từ chối `Host` lạ.

## Cài một lệnh (add-in + hub chạy nền)

```
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\cai-dat.ps1          # đóng AutoCAD trước
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\cai-dat.ps1 -ChiHub  # chỉ hub
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\cai-dat.ps1 -Go      # gỡ cả hai
```

Script build add-in, chép vào `ApplicationPlugins` (AutoCAD tự nạp mỗi lần mở), rồi đăng ký tác vụ `XMCP-Hub`:
hub (`127.0.0.1:8930`) bật khi đăng nhập Windows, chạy bằng `pythonw.exe` + `scripts/chay_hub.pyw` (không cửa sổ nào), chết thì dựng lại sau 5 giây
(Task Scheduler không tự chạy lại khi tiến trình con bị giết — đã thử). Nếu cả vòng lặp bị giết (đã gặp một lần: mã thoát
`0xC000013A`, kiểu Ctrl+C/đóng console, chưa rõ nguyên nhân), trigger lặp mỗi 5 phút của tác vụ chạy lại hub. Log: `%LOCALAPPDATA%\xmcp\hub.log`.
`cai-dat.ps1` chỉ dùng ASCII vì Windows PowerShell 5.1 đọc UTF-8 không BOM theo ANSI. Bản 0.3.0 là phiên bản gói (bundle);
`0.3.1-xmcp` trong `cad_status` là phiên bản giao thức bridge.

## Build và cài thủ công (không cần quyền quản trị)

Cần .NET SDK 10 và AutoCAD 2026 (build tham chiếu DLL của chính AutoCAD). Đóng AutoCAD trước khi cài.

```
cd addin/autocad
dotnet build -c Release -o ../../.build/xmcp-addin
```

Chép `XmcpBridge.AutoCAD.dll`, `.deps.json`, `.runtimeconfig.json` vào
`%APPDATA%\Autodesk\ApplicationPlugins\XmcpBridge.bundle\Contents\2026\` và `PackageContents.xml` vào
`%APPDATA%\Autodesk\ApplicationPlugins\XmcpBridge.bundle\`. Mở AutoCAD: dòng lệnh in `[XMCP] bridge nghe tại …`.

Gỡ: xoá thư mục `XmcpBridge.bundle`.

## Token

Lần chạy đầu add-in tạo `%APPDATA%\XMCP\autocad-bridge-token.txt` (256 bit ngẫu nhiên). Hub đọc file đó lúc gọi
(hoặc biến `XMCP_AUTOCAD_BRIDGE_TOKEN`); không in, không ghi log, không commit.

## Hợp đồng

Cùng dạng bridge hiện có để hub dùng chung mã: `GET /health` (không cần token), `GET /tools`,
`POST /query {query, params{limit,offset}, documentId?}`. Truy vấn quá 30 giây bị huỷ, không chạy muộn.
Việc chạy trên luồng chính của AutoCAD khi AutoCAD rảnh (sự kiện `Idle`), nên không chen vào lệnh đang chạy; chưa có
bản vẽ nào mở thì truy vấn quá hạn (504).
