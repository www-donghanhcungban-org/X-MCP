"""Kho block MEP (chép từ Dhcb-Tools, xem `data/kho_block_mep/NGUON.md`): danh mục và quy tắc nhận diện, CHỈ ĐỌC.

Hub không ghi vào bản vẽ ở đây. File DWG của kho (`dwg_path`) dành cho việc chèn block bằng add-in về sau.
"""

from __future__ import annotations

import json
from functools import cache
from importlib import resources
from pathlib import Path
from typing import Any

MAX_LIMIT = 100


class KhoBlockError(ValueError):
    """Tham số tra kho không hợp lệ."""


def data_dir() -> Path:
    return Path(str(resources.files("xmcp") / "data" / "kho_block_mep"))


def dwg_path() -> Path:
    return data_dir() / "KHO-BLOCK-MEP.dwg"


@cache
def load_catalog() -> dict[str, Any]:
    data = json.loads((data_dir() / "danh-muc.json").read_text(encoding="utf-8"))
    if not isinstance(data, dict) or not isinstance(data.get("danh_muc"), list):
        raise KhoBlockError("danh-muc.json không có dạng {'danh_muc': [...]}")
    return data


@cache
def load_rules() -> dict[str, Any]:
    data = json.loads((data_dir() / "quy-tac.json").read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise KhoBlockError("quy-tac.json không phải đối tượng JSON")
    return data


def has_block(code: str) -> bool:
    """`code` có đúng là mã (`ma`) của một block trong danh mục không (so khớp chính xác, phân biệt hoa thường)."""
    return any(isinstance(i, dict) and i.get("ma") == code for i in load_catalog()["danh_muc"])


def _haystack(item: dict[str, Any]) -> str:
    return " ".join(str(item.get(k, "")) for k in ("ma", "ten", "co", "nhan_dien", "nhom")).lower()


def search(
    *, he: str | None = None, nhom: str | None = None, text: str | None = None
) -> list[dict[str, Any]]:
    """Lọc danh mục: `he` khớp mã hệ (OG/NN/OD), `nhom` khớp tên nhóm (chứa), `text` chứa trong mã/tên/cỡ/nhận diện."""
    items = [i for i in load_catalog()["danh_muc"] if isinstance(i, dict)]
    if he:
        items = [i for i in items if str(i.get("he_code", "")).lower() == he.strip().lower()]
    if nhom:
        items = [i for i in items if nhom.strip().lower() in str(i.get("nhom", "")).lower()]
    if text:
        needle = text.strip().lower()
        items = [i for i in items if needle in _haystack(i)]
    return items


def render(
    *,
    he: str | None = None,
    nhom: str | None = None,
    text: str | None = None,
    limit: int = 20,
    offset: int = 0,
    include_rules: bool = False,
) -> str:
    if isinstance(limit, bool) or not isinstance(limit, int) or not 1 <= limit <= MAX_LIMIT:
        raise KhoBlockError(f"limit là số nguyên trong [1, {MAX_LIMIT}]")
    if isinstance(offset, bool) or not isinstance(offset, int) or offset < 0:
        raise KhoBlockError("offset là số nguyên không âm")
    items = search(he=he, nhom=nhom, text=text)
    page = items[offset : offset + limit]
    total = len(load_catalog()["danh_muc"])
    lines = [f"Kho block MEP: {len(items)}/{total} mục khớp, hiện {len(page)} từ vị trí {offset}."]
    lines.append("mã | hệ | nhóm | tên | cỡ | đơn vị tính")
    for i in page:
        lines.append(" | ".join(str(i.get(k, "-")) for k in ("ma", "he_code", "nhom", "ten", "co", "dvt")))
    if offset + limit < len(items):
        lines.append(f"(còn {len(items) - offset - limit} mục; tăng offset={offset + limit} để xem tiếp)")
    lines.append(str(load_catalog().get("quy_uoc", "")))
    if include_rules:
        lines.append("Quy tắc nhận diện (quy-tac.json):")
        lines.append(json.dumps(load_rules(), ensure_ascii=False, separators=(",", ":")))
    return "\n".join(lines)
