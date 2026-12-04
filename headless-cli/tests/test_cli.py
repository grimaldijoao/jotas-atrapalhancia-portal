import importlib.util
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent.parent
def load(name):
    spec = importlib.util.spec_from_file_location(name, ROOT / (name + ".py"))
    obj = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(obj)
    return obj

cli = load("snes_cli")
banana = load("banana_damage")

class TestCli(unittest.TestCase):
    def test_input_sequence(self):
        self.assertEqual(list(cli.sequence("-:2,RIGHT+B:12")), [(0,2),(0x81,12)])
        for malformed in ("BOGUS:1","Y:0","LEFT:-1","RIGHT"):
            with self.assertRaises(ValueError):
                list(cli.sequence(malformed))

    def test_wram_address(self):
        self.assertEqual(cli.region("0x7e05d3:4"), (0x5d3,4))
        self.assertEqual(cli.region("0x7f0001"), (0x10001,1))
        self.assertEqual(cli.region("0x05d3"), (0x5d3,1))
        with self.assertRaises(ValueError):
            cli.region("0x06:0")

    def test_tile_fingerprints(self):
        c = SimpleNamespace(frame=bytes(range(8)), geometry=(2,2,2))
        result = cli.video_metrics(c, 2)
        self.assertEqual(result["tiles"], [cli.sha(bytes((i,i+1))) for i in range(0,8,2)])

    def test_patch_rejects_other_rom(self):
        with self.assertRaisesRegex(ValueError, "exact headerless"):
            banana.make_ips(bytes(0x400000))

    def test_ips_serializes_big_endian_offsets(self):
        with patch.object(banana, "records", return_value=[(0xfe00, b"\x12")]):
            self.assertEqual(banana.make_ips(b""), b"PATCH\x00\xfe\x00\x00\x01\x12EOF")

if __name__ == "__main__":
    unittest.main()
