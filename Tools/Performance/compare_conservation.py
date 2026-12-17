#!/usr/bin/env python3
"""Formal anti-cost-shifting conservation judge for URUI baseline vs candidate benchmarks."""

from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
from typing import Any


def _is_finite_number(value: Any) -> bool:
    return not isinstance(value, bool) and isinstance(value, (int, float)) and math.isfinite(value)


def _env_hash(env: dict[str, Any] | None) -> str:
    canonical = json.dumps(env or {}, sort_keys=True, ensure_ascii=False)
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def _guardrail_exceeded(
    base_val: float | None,
    cand_val: float | None,
    rel_limit: float,
    abs_slack: float,
) -> tuple[bool, str | None]:
    if base_val is None or cand_val is None:
        return False, None
    if not _is_finite_number(base_val) or not _is_finite_number(cand_val):
        return True, "non_finite"
    allowed = base_val + max(rel_limit * abs(base_val), abs_slack)
    if cand_val > allowed:
        return True, f"baseline={base_val:.4f}, candidate={cand_val:.4f}, allowed<={allowed:.4f}"
    return False, None


def judge_case(
    baseline_env: dict[str, Any],
    candidate_env: dict[str, Any],
    base_case: dict[str, Any],
    cand_case: dict[str, Any],
    exemptions: dict[str, dict[str, float]] | None = None,
) -> dict[str, Any]:
    name = cand_case.get("name", "<unknown>")
    exemptions = exemptions or {}
    case_exempt = exemptions.get(name, {})

    # Gate 0: correctness and comparability
    if not cand_case.get("pixelAndFunctionalPassed", False):
        return {"name": name, "verdict": "REJECT", "reason": "REGRESSION_OR_CORRECTNESS_FAIL"}

    if _env_hash(baseline_env) != _env_hash(candidate_env):
        return {"name": name, "verdict": "INCOMPLETE", "reason": "ENV_MISMATCH"}

    rounds = cand_case.get("rounds", 0)
    base_rounds = base_case.get("rounds", 0)
    if not isinstance(rounds, int) or rounds < 3 or not isinstance(base_rounds, int) or base_rounds < 3:
        return {"name": name, "verdict": "INCOMPLETE", "reason": "INSUFFICIENT_ROUNDS"}

    # Gate 1: probe self-verification (no fake-zero or uncalibrated metrics)
    if cand_case.get("checkGcProbe", False):
        probe_bytes = cand_case.get("gcProbeCapturedBytes", 0)
        if not _is_finite_number(probe_bytes) or probe_bytes < 4096:
            return {"name": name, "verdict": "INCOMPLETE", "reason": "GC_ALLOC_PROBE_NOT_ACTIVE"}

    if cand_case.get("touchesGpuOrShader", False) and not cand_case.get("gpuTimeAvailable", False):
        if not cand_case.get("gpuCountersVerifiedSeparately", False):
            return {"name": name, "verdict": "INCOMPLETE", "reason": "GPU_TIME_MISSING_FOR_GPU_CHANGE"}

    # Gate 2: statistical gain on primary metric (lower is better)
    primary_metric = cand_case.get("primaryMetric") or base_case.get("primaryMetric") or "primaryP95"
    a_primary = base_case.get("primaryP95")
    b_primary = cand_case.get("primaryP95")
    if not _is_finite_number(a_primary) or not _is_finite_number(b_primary):
        return {"name": name, "verdict": "INCOMPLETE", "reason": "MISSING_PRIMARY_METRIC"}

    min_abs = cand_case.get("primaryMinAbsDelta", base_case.get("primaryMinAbsDelta", 0.05))
    min_rel = cand_case.get("primaryMinRelDelta", base_case.get("primaryMinRelDelta", 0.05))
    a_iqr = base_case.get("interRoundIqr", 0.0) or 0.0
    b_iqr = cand_case.get("interRoundIqr", 0.0) or 0.0
    noise_floor = max(float(a_iqr), float(b_iqr))
    primary_gain = float(a_primary) - float(b_primary)
    required_gain = max(float(min_rel) * abs(float(a_primary)), float(min_abs), 1.5 * noise_floor)
    if primary_gain <= required_gain:
        return {
            "name": name,
            "verdict": "NO_SIGNIFICANT_GAIN",
            "reason": "WITHIN_NOISE_OR_BELOW_THRESHOLD",
            "primaryMetric": primary_metric,
            "baseline": a_primary,
            "candidate": b_primary,
            "gain": primary_gain,
            "requiredGain": required_gain,
            "noiseFloor": noise_floor,
        }

    # Gate 3: 6-dimension cost-conservation guardrails
    base_m = base_case.get("metrics", {})
    cand_m = cand_case.get("metrics", {})

    checks = [
        ("MainThread_P95", "frameMainP95Ms", 0.03, 0.05),
        ("RenderThread_P95", "renderThreadP95Ms", 0.03, 0.05),
        ("GpuFrame_P95", "gpuFrameP95Ms", 0.03, 0.05),
        ("ColdOpen_P95", "coldOpenP95Ms", 0.05, 1.00),
        ("ManagedGcBytes", "managedGcBytesPerFrame", 0.00, 0.0),
        ("NativeTotalLiveBytes", "nativeTotalLiveBytes", 0.01, 4096.0),
        ("TotalGfxBytes", "totalGfxBytes", 0.02, 4096.0),
        ("TotalUploadBytes", "totalUploadBytes", 0.05, 1024.0),
        ("P99_Tail_Hitch", "syncP99Ms", 0.05, 0.05),
    ]
    failed_dims: list[dict[str, Any]] = []
    for label, key, rel_lim, abs_lim in checks:
        effective_rel = case_exempt.get(f"{label}.rel", rel_lim)
        effective_abs = case_exempt.get(f"{label}.abs", abs_lim)
        exceeded, detail = _guardrail_exceeded(base_m.get(key), cand_m.get(key), effective_rel, effective_abs)
        if exceeded:
            failed_dims.append({"dimension": label, "metric": key, "detail": detail})

    if failed_dims:
        return {
            "name": name,
            "verdict": "COST_SHIFTED",
            "reason": "GUARDRAIL_EXCEEDED",
            "failedDimensions": failed_dims,
            "primaryMetric": primary_metric,
            "baseline": a_primary,
            "candidate": b_primary,
            "gain": primary_gain,
        }

    # Gate 4: outer frame conservation (if both SyncP95 and FrameMainP95 exist)
    unaccounted_delta = None
    a_sync = base_m.get("syncP95Ms")
    b_sync = cand_m.get("syncP95Ms")
    a_frame = base_m.get("frameMainP95Ms")
    b_frame = cand_m.get("frameMainP95Ms")
    if all(_is_finite_number(v) for v in (a_sync, b_sync, a_frame, b_frame)) and float(a_frame) > 0.0 and float(b_frame) > 0.0:
        core_saving = float(a_sync) - float(b_sync)
        frame_saving = float(a_frame) - float(b_frame)
        unaccounted_delta = core_saving - frame_saving
        if core_saving > 0 and unaccounted_delta > max(0.25 * core_saving, 0.08):
            return {
                "name": name,
                "verdict": "COST_SHIFTED",
                "reason": "LEAKED_TO_UNACCOUNTED_OUTER_FRAME",
                "coreSavingMs": core_saving,
                "frameSavingMs": frame_saving,
                "unaccountedDeltaMs": unaccounted_delta,
            }

    rel_pct = (primary_gain / float(a_primary) * 100.0) if float(a_primary) > 0 else 0.0
    return {
        "name": name,
        "verdict": "NET_WIN",
        "primaryMetric": primary_metric,
        "baseline": a_primary,
        "candidate": b_primary,
        "gain": primary_gain,
        "relativeGainPct": round(rel_pct, 2),
        "noiseFloor": noise_floor,
        "unaccountedDeltaMs": unaccounted_delta,
        "metricsBaseline": base_m,
        "metricsCandidate": cand_m,
    }


def evaluate_reports(
    baseline: dict[str, Any],
    candidate: dict[str, Any],
    exemptions: dict[str, dict[str, float]] | None = None,
) -> dict[str, Any]:
    base_env = baseline.get("environment", {})
    cand_env = candidate.get("environment", {})
    base_cases = {c.get("name"): c for c in baseline.get("cases", []) if c.get("name")}
    results: list[dict[str, Any]] = []
    for cand_case in candidate.get("cases", []):
        name = cand_case.get("name")
        base_case = base_cases.get(name)
        if not base_case:
            results.append({"name": name, "verdict": "INCOMPLETE", "reason": "MISSING_BASELINE_CASE"})
            continue
        results.append(judge_case(base_env, cand_env, base_case, cand_case, exemptions=exemptions))

    summary_counts: dict[str, int] = {}
    for row in results:
        v = row["verdict"]
        summary_counts[v] = summary_counts.get(v, 0) + 1

    overall = "PASSED" if results and all(r["verdict"] == "NET_WIN" for r in results) else "FAILED"
    if results and all(r["verdict"] in ("NET_WIN", "NO_SIGNIFICANT_GAIN") for r in results) and any(
        r["verdict"] == "NET_WIN" for r in results
    ):
        # Flag if any case regressed/shifted vs merely flat
        pass

    return {
        "schemaVersion": 1,
        "overall": overall,
        "counts": summary_counts,
        "environment": cand_env,
        "results": results,
    }


def render_markdown(report: dict[str, Any]) -> str:
    lines = [
        "# URUI 优化前后性能与防开销转移守恒对账报告",
        "",
        f"- 综合判定：**{report['overall']}**",
        f"- 分类统计：`{json.dumps(report['counts'], ensure_ascii=False)}`",
        "",
        "| 用例 | 判定 | 主指标 | 优化前 (Baseline) | 优化后 (Candidate) | 净收益 / 原因 |",
        "| :--- | :--- | :--- | ---: | ---: | :--- |",
    ]
    for row in report["results"]:
        base_v = f"{row['baseline']:.4g}" if _is_finite_number(row.get("baseline")) else "-"
        cand_v = f"{row['candidate']:.4g}" if _is_finite_number(row.get("candidate")) else "-"
        if row["verdict"] == "NET_WIN":
            note = f"-{row['gain']:.4g} ({row['relativeGainPct']}%)"
        elif row["verdict"] == "COST_SHIFTED":
            dims = ", ".join(d["dimension"] for d in row.get("failedDimensions", []))
            note = f"{row['reason']}: {dims}" if dims else row["reason"]
        else:
            note = row.get("reason", "-")
        lines.append(
            f"| {row['name']} | {row['verdict']} | {row.get('primaryMetric', '-')} | {base_v} | {cand_v} | {note} |"
        )
    return "\n".join(lines) + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--markdown", type=Path)
    parser.add_argument("--exemptions", type=Path)
    parser.add_argument("--allow-flat", action="store_true", help="Allow NO_SIGNIFICANT_GAIN without failing exit code")
    args = parser.parse_args()

    baseline = json.loads(args.baseline.read_text(encoding="utf-8"))
    candidate = json.loads(args.candidate.read_text(encoding="utf-8"))
    exemptions = json.loads(args.exemptions.read_text(encoding="utf-8")) if args.exemptions else None
    report = evaluate_reports(baseline, candidate, exemptions=exemptions)

    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    md = render_markdown(report)
    if args.markdown:
        args.markdown.parent.mkdir(parents=True, exist_ok=True)
        args.markdown.write_text(md, encoding="utf-8")
    print(json.dumps({"overall": report["overall"], "counts": report["counts"]}, ensure_ascii=False))

    blocking_verdicts = {"REJECT", "INCOMPLETE", "COST_SHIFTED"}
    if not args.allow_flat:
        blocking_verdicts.add("NO_SIGNIFICANT_GAIN")
    has_blocker = any(r["verdict"] in blocking_verdicts for r in report["results"])
    return 1 if (not report["results"] or has_blocker) else 0


if __name__ == "__main__":
    raise SystemExit(main())
