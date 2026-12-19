# PROGRESS.md — X-MCP

> Giai đoạn hiện tại: hub + CAD đọc/ghi có kiểm soát xong về mã, đã chạy thật trên AutoCAD 2026 · Cập nhật: 2026-12-19 · Nhánh: docs/progress-gon

## Đang làm

- Không có việc dở. `main` được bảo vệ: chỉ vào qua PR, CI `gate` xanh, cấm force-push/xoá nhánh, lịch sử tuyến tính, áp cả admin.
- Hub (`/mcp`, 10 tool): `T-010`…`T-019` (lõi, CLI, cấu hình client), `T-040` claim, `T-041` cảnh báo trước commit, `T-042` hook đầu phiên, `T-043` ảnh chụp việc dở. Ảnh chụp chỉ chạy khi hub khởi động với `XMCP_ALLOW_SNAPSHOTS=1` và lời gọi có `snapshot=true`.
- Khoá nhánh (#40): `branch_work` ở `/mcp/branch` (`status/acquire/renew/checkpoint/release`, `lease_id`) và `xmcp branch-run` tự gia hạn. Chỉ là lời hứa phối hợp; hub không ghi lên GitHub.
- CAD (`/mcp/cad`, 6 tool: `cad_status/catalog/query/preview/commit/job`): ghi cần quyền `cad_write` (`xmcp token create --cad-write`, `xmcp token grant`), `dryRun` do hub đặt, mỗi token ghi một lần, sổ `cad_op` ghi trước khi gửi, timeout = "chưa rõ" và cấm gửi lại. `cad_query` từ chối `show_entities` và `selection` có `handles` (đổi giao diện AutoCAD).
- Quản lý AI: `xmcp token create-all [--cad-write]` (claude-code, codex, antigravity) và `xmcp token grant (--all | tên…) [--revoke]`. Clone là dùng: `.mcp.json` (Claude Code) và `.codex/config.toml` (Codex) nối tới hub `127.0.0.1:8930` bằng biến `XMCP_TOKEN`, repo không chứa token; README mục "Bắt đầu nhanh". Host lạ bị chặn 421 ở `/mcp`, `/mcp/cad`, `/mcp/branch`.
- Ba bridge, hub chọn theo `XMCP_CAD_BRIDGE=auto|xmcp|dhcb`; khi ghi thì theo tên lệnh để xem trước và ghi tới cùng một bridge: (1) add-in C# riêng `addin/autocad` 0.3.1 (ADR-0002; AutoCAD 2026; cổng 8776; đọc 5 truy vấn, ghi `layer_create`/`layer_set`/`text_replace`/`entity_delete`; lúc ghi kế hoạch tính lại phải trùng lần xem trước, không thì `E-PREVIEW-CHANGED`; logic thuần có test: `dotnet test addin/tests/XmcpPure.Tests`), (2) bridge Dhcb-Tools (cổng 8766), (3) `dxf_bridge.py` đọc DXF văn bản (`XMCP_DXF_DIR`). Build/cài add-in: `addin/README.md`.
- Cài và vận hành (0.3.0): `XMCP-Setup-<bản>.exe` (Inno Setup, `scripts/build-installer.py`) cài add-in + hub (Python nhúng) không cần quyền quản trị; tác vụ `XMCP-Hub` chạy ngầm bằng `pythonw` + `scripts/chay_hub.pyw` (Job Object, dựng lại sau 5 giây, trigger lặp 5 phút). Add-in có tab ribbon X-MCP (`XMCPSTATUS`, `XMCPLOG`). `xmcp setup codex|antigravity [--cad-write]` cấp token và lưu thẳng vào client, không in token. Biến token `XMCP_TOKEN_<TÊN AI>` (`_CLAUDE_CODE`, `_CODEX`, `_ANTIGRAVITY`); `XMCP_TOKEN` trơn chỉ là biến chung của `prime|precommit|stdio|branch-run`. Chưa thử: bộ cài trên máy sạch (và trình gỡ), Antigravity thật, Grok chưa hỗ trợ, bộ cài chưa ký số.
- Chuyển từ Dhcb-Tools (bậc 1, xong): kho block MEP (DWG, `danh-muc.json`, `quy-tac.json`) vào `src/xmcp/data/kho_block_mep/` (Apache-2.0, `NGUON.md`) và tool đọc `cad_block_catalog` ở `/mcp/cad` (7 tool). Script `nhan_dien_phu_kien.py` ở `tools/kho-block-mep/`. Bậc 2 xong: lệnh ghi `block_insert` ở add-in (chèn block từ kho qua xem trước, đã chạy thật: `giai-doan-4/block-insert-that.md`; chưa kiểm UNDO, layer khoá, xoay/tỉ lệ ≠ 1 trên AutoCAD). Còn lại, theo bậc: (3) lệnh ghi Dhcb còn dùng bridge cũ: `LayerImport`, `DrawingCleanup`, sửa thuộc tính, (4) Revit (chưa có host thật để thử). Không chép cả Dhcb-Tools một lần: mỗi bậc một PR có bằng chứng chạy thật.
- Bằng chứng chạy thật: `docs/bang-chung/` — `giai-doan-0/client-that.md` (Codex CLI nối hub, `T-004` một phần), `giai-doan-1/ban-giao-that.md` (`T-020`: bàn giao Claude→Codex qua hub), `giai-doan-3/doc-that.md` (đọc AutoCAD), `giai-doan-4/ghi-that.md` (`T-053`, qua Dhcb-Tools) và `ghi-addin-rieng.md` (add-in riêng, qua hub). Đã chạy trên bản sao bản vẽ.
- Rà độc lập lần 2 đã sửa (`ghi-addin-rieng-04.md`): ghi gắn với trạng thái lúc xem trước, MText giữ mã định dạng, `entity_delete` chỉ nhận phần tử ở mô hình/layout, tham số sai kiểu bị từ chối, trần 256 xem trước, `cad_catalog` khi chỉ có add-in riêng, `branch-run` bỏ qua Ctrl+C và thử gia hạn lại khi hub chập chờn.
- Rà độc lập (reviewer-alt) đã sửa xong: DXF, cổng snapshot, huỷ giữa `cad_commit`, đường dẫn repo, stdio xác thực lại token mỗi lần gọi, git của `prime`/`handoff_*` chạy ở luồng phụ.

## Tiếp theo

1. Add-in: UNDO sau ghi chưa kiểm và chưa gộp một bước (API .NET không có đường gọn, cần thử); thử `text_replace` với MText có mã định dạng chen giữa; đo thời gian ghi trên bản vẽ nặng; job dài và `/cancel`.
2. Lệnh ghi còn ở Dhcb-Tools (import layer CSV, sửa thuộc tính phần tử, vẽ) để bỏ hẳn nó; `layer_set` đã qua hub, `entity_delete` mới kiểm thẳng add-in; add-in cho Revit và các năm AutoCAD khác (chưa có host thật để thử).
3. `T-034` còn lại: phiên Claude Code tương tác gọi tool CAD và Antigravity (Codex đã đọc/ghi thật, Claude Code đã nối: `docs/bang-chung/giai-doan-4/client-that-cad.md`); thử `cad_job` với job chạy lâu; DXF xuất từ AutoCAD thật.
4. Chưa làm có chủ ý: `T-044` (tuyến chỉ đọc cho X-Office, giao diện chưa rõ), `T-033`/`T-045` (CAD qua WSL, hoãn theo ADR-0001), bridge COM (chậm, thêm `pywin32`, không test được trên CI).

## Quyết định

- ADR-0001: hub chạy trên Windows (phương án C). ADR-0002: X-MCP độc lập Dhcb-Tools bằng add-in chạy trong AutoCAD.
- Hub thụ động: chỉ nghe `127.0.0.1`, không chạy script của repo khác (`loop_verdict` luôn `None`; git chạy với `core.fsmonitor` tắt), không ghi vào repo khác trừ ảnh chụp đã bật tường minh, không ghi lên GitHub.
- `xmcp stdio` mở thẳng kho SQLite (WAL, `BEGIN IMMEDIATE`); `search` chỉ trả tin AI gọi gửi/nhận, bàn giao thì cả hub thấy; `mcp==2.4.0` ghim đúng phiên bản (K-01, K-02; nâng từ 2.3.0 ngày 2026-12-19, snapshot tools bỏ các `title` sinh tự động).
- `merge_hard_exceptions: auto` theo chọn của chủ dự án (LOOP-STOP-005): máy merge PR chạm auth khi CI xanh; lớp đỡ là CI + bảo vệ `main`. Đổi thành `human` nếu hub bắt đầu giữ dữ liệu thật.
- `ai_attribution: forbid`: commit không ghi tên model/URL phiên. Mã công cụ điều phối cũ đã gỡ, giữ `LICENSE` (mã cũ ở commit `2fd4801`).
- `xmcp doctor` chỉ đọc, không đọc nội dung token. K-03…K-14 trong kế hoạch vẫn là đề xuất.

## Bàn giao phiên

- Commit cuối trên `main`: xem `git log -1 origin/main`. CI: `.github/workflows/ci.yml` chạy gate trên mỗi PR.
- Lệnh kiểm nhanh (Windows: `.venv/Scripts/…`): `ruff format src tests`, `ruff check src tests`, `mypy`, `coverage run -m unittest discover -s tests -t .`, `coverage report` (fail_under 97). Lần cuối: 326 test OK, coverage 98%.
- Phần C# của add-in không nằm trong CI (cần AutoCAD cài sẵn): kiểm bằng cách chạy thật, ghi ở `docs/bang-chung/`.
- Chưa kiểm: Revit; AutoCAD ngoài 2026; Antigravity nối hub; nhiều CLI khác hãng cùng lúc; bộ conformance MCP chính thức.
- Câu hỏi cần người: 7 câu ở mục 5 của kế hoạch.
