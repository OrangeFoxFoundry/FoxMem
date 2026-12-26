"""Checks for the llama-server pin. Run with: python -m unittest discover packaging/windows"""

from datetime import datetime, timedelta, timezone
import hashlib
import json
import unittest

import engine

NOW = datetime(2026, 1, 31, tzinfo=timezone.utc)


def report(*ages):
    stamps = [{"timestamp": (NOW - timedelta(days=age)).isoformat()} for age in ages]
    return json.dumps([{"verificationResult": {"verifiedTimestamps": stamps}}])


class EngineTests(unittest.TestCase):
    def test_rejects_a_changed_archive(self):
        expected = hashlib.sha256(b"archive").hexdigest()
        engine.check_hash(b"archive", expected)
        with self.assertRaises(ValueError):
            engine.check_hash(b"archive!", expected)

    def test_rejects_builds_that_are_new_or_undated(self):
        engine.check_age(report(14), NOW)
        for ages in [(13,), (30, 1), ()]:
            with self.assertRaises(ValueError):
                engine.check_age(report(*ages), NOW)

    def test_ships_only_the_expected_files(self):
        names = engine.FILES + ["ggml-cpu-x64.dll", "ggml-cpu-zen4.dll"]
        extra = ["ggml-rpc.dll", "ggml-rpc-server.exe", "llama-connect.exe", "../ggml-cpu-x64.dll"]
        self.assertEqual(sorted(names), engine.select(names + extra))
        for missing in ["llama.dll", "ggml-cpu-x64.dll"]:
            with self.assertRaises(ValueError):
                engine.select([name for name in names if name != missing])

    def test_requires_every_licence(self):
        blocks = [f"License for {name}\n====\n\nTerms of {name}\n\0".encode() for name in sorted(engine.LICENCES)]
        self.assertEqual("Terms of llama.cpp", engine.read_licences(b"\0".join(blocks))["llama.cpp"])
        with self.assertRaises(ValueError):
            engine.read_licences(b"\0".join(blocks[1:]))


if __name__ == "__main__":
    unittest.main()
