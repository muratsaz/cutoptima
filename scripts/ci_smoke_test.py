#!/usr/bin/env python3
"""
End-to-end live smoke test for CutOptima running via Docker Compose.
Verifies 1D & 2D optimization, plan approval, QuestPDF download, and operator completion
through the Nginx frontend proxy. Exits non-zero on any failure.
"""
from __future__ import annotations

import json
import os
import sys
import urllib.error
import urllib.request

BASE_URL = os.environ.get("CUTOPTIMA_SMOKE_BASE_URL", "http://127.0.0.1:5173").rstrip("/")
PLANNER_USER = os.environ.get("CUTOPTIMA_SMOKE_PLANNER_USER", "planner")
PLANNER_PASS = os.environ["SEED_PLANNER_PASSWORD"]
OPERATOR_USER = os.environ.get("CUTOPTIMA_SMOKE_OPERATOR_USER", "operator")
OPERATOR_PASS = os.environ["SEED_OPERATOR_PASSWORD"]


def http_req(
    method: str,
    path: str,
    token: str | None = None,
    body: dict | None = None,
) -> tuple[int, bytes, dict[str, str]]:
    url = f"{BASE_URL}{path}"
    headers = {}
    data = None
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if body is not None:
        headers["Content-Type"] = "application/json"
        data = json.dumps(body).encode("utf-8")

    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=30) as resp:
            return resp.status, resp.read(), dict(resp.headers.items())
    except urllib.error.HTTPError as e:
        return e.code, e.read(), dict(e.headers.items())


def assert_status(actual: int, expected: int, label: str, payload: bytes) -> None:
    if actual != expected:
        snippet = payload.decode("utf-8", errors="replace")[:400]
        raise AssertionError(f"[{label}] expected HTTP {expected}, got {actual}: {snippet}")


def login(username: str, password: str) -> str:
    status, data, _ = http_req("POST", "/api/auth/login", body={"username": username, "password": password})
    assert_status(status, 200, f"login:{username}", data)
    return json.loads(data)["accessToken"]


def main() -> int:
    print(f"Running CutOptima live smoke test against {BASE_URL} ...")

    # 1. Health check via Nginx
    status, data, _ = http_req("GET", "/health")
    assert_status(status, 200, "health", data)

    # 2. Login Planner & Operator
    planner_token = login(PLANNER_USER, PLANNER_PASS)
    operator_token = login(OPERATOR_USER, OPERATOR_PASS)

    # 3. Fetch seeded machines, stocks, orders
    s, d, _ = http_req("GET", "/api/machine-profiles", planner_token)
    assert_status(s, 200, "get-machines", d)
    machines = json.loads(d)

    s, d, _ = http_req("GET", "/api/stocks", planner_token)
    assert_status(s, 200, "get-stocks", d)
    stocks = json.loads(d)

    s, d, _ = http_req("GET", "/api/orders", planner_token)
    assert_status(s, 200, "get-orders", d)
    orders = json.loads(d)

    m1d = next(m for m in machines if m["code"] == "MCH-SLIT-01")
    m2d = next(m for m in machines if m["code"] == "MCH-GUIL-01")
    s1d = next(x for x in stocks if x["code"] == "STK-BOPP-1600")
    s2d = next(x for x in stocks if x["code"] == "STK-MDF-2800x2100")
    o1d = next(o for o in orders if o["orderNumber"] == "ORD-1D-001")
    o2d = next(o for o in orders if o["orderNumber"] == "ORD-2D-001")

    for label, m, st, od in [("1D", m1d, s1d, o1d), ("2D", m2d, s2d, o2d)]:
        # Optimize
        s, d, _ = http_req(
            "POST",
            "/api/cutting-jobs/optimize",
            planner_token,
            {
                "machineProfileId": m["id"],
                "stockItemIds": [st["id"]],
                "orderIds": [od["id"]],
                "optimizationMode": "MinWaste",
                "maxSolveSeconds": 10,
            },
        )
        assert_status(s, 201, f"optimize-{label}", d)
        job = json.loads(d)
        job_id = job["id"]
        assert job["sanityCheckPassed"] is True, f"{label} sanityCheckPassed must be true"
        assert len(job["patterns"]) > 0, f"{label} must produce at least one pattern"

        # Approve (Planner)
        s, d, _ = http_req("POST", f"/api/cutting-jobs/{job_id}/approve", planner_token)
        assert_status(s, 200, f"approve-{label}", d)
        approved = json.loads(d)
        assert approved["productionStatus"] == "Approved", f"{label} expected Approved"

        # PDF Download (Operator)
        s, pdf_bytes, headers = http_req("GET", f"/api/cutting-jobs/{job_id}/pdf", operator_token)
        assert_status(s, 200, f"pdf-{label}", pdf_bytes)
        assert pdf_bytes.startswith(b"%PDF-"), f"{label} response is not a valid PDF"
        assert len(pdf_bytes) > 5000, f"{label} PDF too small ({len(pdf_bytes)} bytes)"

        # Complete (Operator)
        s, d, _ = http_req("POST", f"/api/cutting-jobs/{job_id}/complete", operator_token)
        assert_status(s, 200, f"complete-{label}", d)
        completed = json.loads(d)
        assert completed["productionStatus"] == "Executed", f"{label} expected Executed"

        print(f"  [OK] {label} full flow verified (job={job['jobNumber']}, pdf={len(pdf_bytes)} bytes)")

    print("CutOptima live smoke test PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
