# Bằng chứng: `block_insert` chạy thật trên AutoCAD 2026 (2026-12-19)

Môi trường: AutoCAD 2026 thật, bản sao `Documents\xmcp-ban-sao\T053-ban-sao.dwg` (65.170 phần tử, **không lưu**), add-in từ nhánh
`feat/block-insert` (DLL trong `ApplicationPlugins` trùng SHA-256 với bản build), hub chạy bằng tác vụ `XMCP-Hub`, token `claude-code` có `cad_write`,
đi qua `/mcp/cad` bằng client MCP (không phải ghi trực tiếp vào bridge).

| Bước | Lệnh | Kết quả |
|---|---|---|
| Danh mục | `cad_catalog search=block_insert` | add-in khai `block_insert [GHI]` (1/10 mục) |
| Trước | `cad_query stats` | 65.170 phần tử; `BlockReference` 15.720 |
| Tên lạ | `cad_preview block_insert name=OG-PK-NOPE` | hub từ chối: "name phải là mã block có trong kho MEP" (chưa tới add-in) |
| Đường dẫn lạ | `cad_preview … khoPath=C:\Windows\win.ini` | hub bỏ `khoPath` của AI, tự điền đường dẫn kho của hub; add-in đọc đúng `KHO-BLOCK-MEP.dwg` |
| Xem trước | `cad_preview` tên `OG-PK-CO90-W400`, (100000, 50000) | "nhập định nghĩa từ KHO-BLOCK-MEP.dwg; tạo layer … (màu 7)", ảnh hưởng 1, cấp `previewToken` |
| Ghi | `cad_commit` | "ĐÃ GHI … đã đổi 1 phần tử" |
| Sau | `cad_query stats` | 65.171 phần tử; `BlockReference` 15.721 |
| Kiểm lại | `cad_preview` cùng lệnh | kế hoạch không còn "nhập định nghĩa" hay "tạo layer": định nghĩa và layer đã có |

Chưa kiểm: UNDO sau ghi (và `block_insert` có gộp được một bước UNDO không); chèn với layer đã khoá/đóng băng; bản vẽ nặng ở nhiều block;
đơn vị bản vẽ khác mm (kho vẽ theo mm); xoay, tỉ lệ khác 1 (đã có kiểm tham số ở xunit, chưa chạy trên AutoCAD).
Bản vẽ thử đã bị ghi trong bộ nhớ AutoCAD nhưng không lưu; đóng không lưu để bỏ thay đổi.
