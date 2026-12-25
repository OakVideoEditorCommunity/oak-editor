"""Regression checks for failures hidden by aggregate frame counts."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

good = """Vulkan 1920x1080 rgb10a2 depth=10 pq=1
final_age_ms=33.33
feedback requested=52200 presented=52200 discarded=0 max_gap_ms=33.33
end frames=52200 presented=52200 elapsed=1800.25 p95=0.144ms opens=1 closes=1
"""


class FeedbackTests(unittest.TestCase):
    def check(self, content, mode="steady"):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "client.log"
            path.write_text(content)
            result = subprocess.run([sys.executable, Path(__file__).with_name("check-playback.py"),
                                     mode, path, "30", "1800"], capture_output=True, text=True)
            return result.returncode == 0

    def test_presentation(self):
        self.assertTrue(self.check(good))
        for field in ("final_age_ms", "max_gap_ms"):
            self.assertFalse(self.check(good.replace(f"{field}=33.33", f"{field}=60000")))
        self.assertFalse(self.check(good.replace("pq=1", "pq=0")))
        self.assertFalse(self.check(good.replace("presented=52200", "presented=0")))
        self.assertFalse(self.check(good + "wl_buffer still attached"))

    def test_no_reconnect(self):
        self.assertFalse(self.check(good, "reconnect"))

    def test_cached_playback_is_not_streaming(self):
        self.assertFalse(self.check(good + "decoded=12 consumed=12 dropped=0 max_lag=0", "stream"))
        self.assertTrue(self.check(good + "decoded=52205 consumed=52200 dropped=0 max_lag=0", "stream"))
        self.assertFalse(self.check(good + "decoded=52205 consumed=52200 dropped=0 max_lag=2", "stream"))


if __name__ == "__main__":
    unittest.main()
