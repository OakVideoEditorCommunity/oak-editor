"""Exercise the SDK export guard, including stale and invalid SDKs."""
from pathlib import Path
from runpy import run_path
import unittest


check = run_path(str(Path(__file__).resolve().parents[1] / "Quercus.NET/check-exports.py"))["missing"]
bindings = """
[LibraryImport("quercus_engine", EntryPoint = "quercus_a")]
[LibraryImport("quercus_engine", EntryPoint = "quercus_b")]
"""


class Exports(unittest.TestCase):
    def test_present(self):
        for kind in ("T", "W", "i"):
            with self.subTest(kind=kind):
                self.assertEqual([], check(bindings, f"quercus_a {kind} 1 3\nquercus_b@@VER T 2 3"))

    def test_incompatible(self):
        for symbol in ("quercus_ab T", "quercus_a@OLD T", "quercus_a D", "quercus_a U", ""):
            with self.subTest(symbol=symbol):
                self.assertEqual(["quercus_a"], check(bindings, symbol + "\nquercus_b T"))

    def test_unrecognized(self):
        for invalid in ("", bindings + '[LibraryImport("other")]'):
            with self.assertRaises(ValueError):
                check(invalid, "")


if __name__ == "__main__":
    unittest.main()
