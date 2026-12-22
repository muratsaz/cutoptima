from fastapi.testclient import TestClient

from app.config import settings
from app.main import app

client = TestClient(app)


def test_health_endpoint() -> None:
    resp = client.get("/health")
    assert resp.status_code == 200
    body = resp.json()
    assert body["status"] == "healthy"


def test_solve_1d_endpoint() -> None:
    payload = {
        "stocks": [{"id": "R1", "width_mm": 1200, "length_m": 1500, "quantity": 10, "unit_cost": 300}],
        "orders": [
            {"id": "O1", "label": "350mm", "width_mm": 350, "quantity": 4},
            {"id": "O2", "label": "250mm", "width_mm": 250, "quantity": 6},
        ],
        "constraints": {
            "edge_trim_left_mm": 10,
            "edge_trim_right_mm": 10,
            "kerf_mm": 1,
            "max_knives": 6,
            "edge_trims_count_toward_max_knives": True,
            "min_remnant_width_mm": 250,
        },
        "optimization_mode": "min_waste",
    }
    resp = client.post("/api/v1/solve/1d", json=payload)
    assert resp.status_code == 200
    data = resp.json()
    assert data["status"] in ("OPTIMAL", "FEASIBLE")
    assert data["sanity_check"]["passed"] is True
    assert data["unfulfilled_orders"] == []
    assert data["total_rolls_used"] >= 1


def test_solve_2d_endpoint_returns_cut_steps_and_remnants() -> None:
    payload = {
        "stocks": [{"id": "SH1", "width_mm": 2440, "height_mm": 1220, "quantity": 5, "unit_cost": 900}],
        "orders": [
            {"id": "P1", "label": "Panel A", "width_mm": 800, "height_mm": 600, "quantity": 2, "allow_rotation": True},
            {"id": "P2", "label": "Panel B", "width_mm": 500, "height_mm": 400, "quantity": 2, "allow_rotation": False},
        ],
        "constraints": {
            "kerf_mm": 4,
            "edge_trim_mm": 5,
            "min_remnant_width_mm": 300,
            "min_remnant_height_mm": 300,
        },
        "optimization_mode": "min_waste",
    }
    resp = client.post("/api/v1/solve/2d", json=payload)
    assert resp.status_code == 200
    data = resp.json()
    assert data["status"] == "FEASIBLE"
    assert data["sanity_check"]["passed"] is True
    assert data["total_sheets_used"] == 1
    assert len(data["patterns"][0]["cut_steps"]) > 0
    assert len(data["remnants_generated"]) > 0


def test_api_key_protection_when_enabled(monkeypatch) -> None:
    monkeypatch.setattr(settings, "require_api_key", True)
    monkeypatch.setattr(settings, "solver_api_key", "secret-test-key")

    payload = {
        "stocks": [{"id": "R1", "width_mm": 1000, "quantity": 2}],
        "orders": [{"id": "O1", "width_mm": 300, "quantity": 2}],
    }
    resp_unauth = client.post("/api/v1/solve/1d", json=payload)
    assert resp_unauth.status_code == 401

    resp_auth = client.post(
        "/api/v1/solve/1d",
        json=payload,
        headers={"X-Api-Key": "secret-test-key"},
    )
    assert resp_auth.status_code == 200
