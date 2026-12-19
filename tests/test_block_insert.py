"""`block_insert`: hub tự điền đường dẫn kho DWG, không nhận khoPath từ AI, và chỉ nhận mã block có trong kho."""

from __future__ import annotations

import unittest
from pathlib import Path

from xmcp import cad_write, kho_block
from xmcp.auth import issue_agent
from xmcp.store import Store


class BlockInsertPrepareTest(unittest.TestCase):
    def setUp(self) -> None:
        self.store = Store.open(":memory:")
        self.addCleanup(self.store.close)
        self.writer, _ = issue_agent(self.store, "writer", "claude-code", cad_write=True)
        self.reader, _ = issue_agent(self.store, "reader", "codex")

    def test_hub_injects_its_own_kho_path(self) -> None:
        command, cfg = cad_write.prepare_preview(
            self.writer, "block_insert", {"name": " OG-ONG-W150 ", "x": 0, "y": 0}
        )
        self.assertEqual(command, "block_insert")
        self.assertEqual(cfg["name"], "OG-ONG-W150")  # đã cắt khoảng trắng
        self.assertEqual(Path(cfg["khoPath"]), kho_block.dwg_path())
        self.assertTrue(cfg["dryRun"])

    def test_ai_supplied_kho_path_is_discarded_in_any_casing(self) -> None:
        evil = r"\\attacker\share\KHO-BLOCK-MEP.dwg"
        for key in ("khoPath", "KHOPATH", "khopath"):
            _, cfg = cad_write.prepare_preview(
                self.writer, "block_insert", {"name": "OG-ONG-W150", "x": 1, "y": 2, key: evil}
            )
            self.assertEqual(Path(cfg["khoPath"]), kho_block.dwg_path(), key)
            self.assertEqual([k for k in cfg if k.lower() == "khopath"], ["khoPath"], key)

    def test_kho_path_is_dropped_for_other_commands_too(self) -> None:
        _, cfg = cad_write.prepare_preview(self.writer, "layer_create", {"name": "A", "khoPath": "x"})
        self.assertNotIn("khoPath", cfg)

    def test_rejects_unknown_or_malformed_block_names(self) -> None:
        for bad in (None, 5, "", "OG-ONG-W1", "og-ong-w150", "../OG-ONG-W150", "OG-ONG-\nW150"):
            with self.assertRaises(cad_write.CadWriteError, msg=repr(bad)):
                cad_write.prepare_preview(self.writer, "block_insert", {"name": bad, "x": 0, "y": 0})

    def test_still_requires_cad_write(self) -> None:
        with self.assertRaises(cad_write.CadWriteError):
            cad_write.prepare_preview(self.reader, "block_insert", {"name": "OG-ONG-W150"})

    def test_has_block_is_exact(self) -> None:
        self.assertTrue(kho_block.has_block("OG-ONG-W150"))
        self.assertFalse(kho_block.has_block("OG-ONG-W15"))
        self.assertFalse(kho_block.has_block("og-ong-w150"))


if __name__ == "__main__":
    unittest.main()
