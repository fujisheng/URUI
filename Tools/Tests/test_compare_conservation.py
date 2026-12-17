import importlib.util
from pathlib import Path
import unittest


def load_module():
    path = Path(__file__).resolve().parents[1] / "Performance/compare_conservation.py"
    spec = importlib.util.spec_from_file_location("compare_conservation", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def make_case(name="case_a", primary=10.0, **overrides):
    case = {
        "name": name,
        "rounds": 3,
        "pixelAndFunctionalPassed": True,
        "primaryMetric": "syncP95Ms",
        "primaryP95": primary,
        "interRoundIqr": 0.1,
        "metrics": {
            "syncP95Ms": primary,
            "frameMainP95Ms": primary + 2.0,
            "renderThreadP95Ms": 3.0,
            "gpuFrameP95Ms": 4.0,
            "coldOpenP95Ms": 20.0,
            "managedGcBytesPerFrame": 0,
            "nativeTotalLiveBytes": 100000,
            "totalGfxBytes": 200000,
            "totalUploadBytes": 4096,
            "syncP99Ms": primary + 0.5,
        },
    }
    case.update(overrides)
    return case


class CompareConservationTests(unittest.TestCase):
    def setUp(self):
        self.mod = load_module()
        self.env = {"os": "macOS", "cpu": "Apple M3", "colorSpace": "Linear"}

    def test_net_win_passes_all_gates(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0)]}
        cand_case = make_case(primary=6.0)
        cand_case["metrics"]["frameMainP95Ms"] = 8.0
        cand_case["metrics"]["syncP99Ms"] = 6.5
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("PASSED", report["overall"])
        self.assertEqual("NET_WIN", report["results"][0]["verdict"])

    def test_detects_cpu_to_gpu_cost_shifting(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0)]}
        cand_case = make_case(primary=6.0)
        cand_case["metrics"]["frameMainP95Ms"] = 8.0
        cand_case["metrics"]["gpuFrameP95Ms"] = 6.0  # +50% GPU regression
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("FAILED", report["overall"])
        self.assertEqual("COST_SHIFTED", report["results"][0]["verdict"])
        self.assertEqual("GpuFrame_P95", report["results"][0]["failedDimensions"][0]["dimension"])

    def test_detects_unaccounted_outer_frame_leak(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0)]}
        cand_case = make_case(primary=5.0)
        # Core sync saved 5.0 ms, but outer FrameMain only saved 1.0 ms -> 4.0 ms leaked outside URUI
        cand_case["metrics"]["frameMainP95Ms"] = 11.0
        cand_case["metrics"]["syncP99Ms"] = 5.5
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("COST_SHIFTED", report["results"][0]["verdict"])
        self.assertEqual("LEAKED_TO_UNACCOUNTED_OUTER_FRAME", report["results"][0]["reason"])

    def test_missing_gpu_for_gpu_change_is_incomplete(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0)]}
        cand_case = make_case(primary=6.0, touchesGpuOrShader=True, gpuTimeAvailable=False)
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("INCOMPLETE", report["results"][0]["verdict"])
        self.assertEqual("GPU_TIME_MISSING_FOR_GPU_CHANGE", report["results"][0]["reason"])

    def test_inactive_gc_probe_is_incomplete(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0)]}
        cand_case = make_case(primary=6.0, checkGcProbe=True, gcProbeCapturedBytes=0)
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("INCOMPLETE", report["results"][0]["verdict"])
        self.assertEqual("GC_ALLOC_PROBE_NOT_ACTIVE", report["results"][0]["reason"])

    def test_within_noise_is_no_significant_gain(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0, interRoundIqr=2.0)]}
        cand_case = make_case(primary=9.0, interRoundIqr=2.0)
        cand_case["metrics"]["frameMainP95Ms"] = 11.0
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("NO_SIGNIFICANT_GAIN", report["results"][0]["verdict"])

    def test_gate0_failure_rejects(self):
        base = {"environment": self.env, "cases": [make_case(primary=10.0)]}
        cand_case = make_case(primary=5.0, pixelAndFunctionalPassed=False)
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("REJECT", report["results"][0]["verdict"])

    def test_unmeasured_zero_outer_frame_is_not_false_positive(self):
        base_case = make_case(primary=10.0)
        base_case["metrics"]["frameMainP95Ms"] = 0.0
        cand_case = make_case(primary=5.0)
        cand_case["metrics"]["frameMainP95Ms"] = 0.0
        cand_case["metrics"]["syncP99Ms"] = 5.5
        base = {"environment": self.env, "cases": [base_case]}
        cand = {"environment": self.env, "cases": [cand_case]}
        report = self.mod.evaluate_reports(base, cand)
        self.assertEqual("NET_WIN", report["results"][0]["verdict"])
        self.assertIsNone(report["results"][0]["unaccountedDeltaMs"])


if __name__ == "__main__":
    unittest.main()
