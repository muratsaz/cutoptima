from fastapi import FastAPI

from app.api.routes import router as optimization_router
from app.config import settings
from app.solvers import solver_2d


class _ArrivalTimestampMiddleware:
    """Zero-overhead ASGI middleware recording exact request arrival time on the event loop."""

    def __init__(self, app):
        self.app = app

    async def __call__(self, scope, receive, send):
        if scope["type"] == "http":
            state = scope.setdefault("state", {})
            state["arrival_time"] = solver_2d._QUEUE_CLOCK()
        await self.app(scope, receive, send)


app = FastAPI(
    title=settings.app_name,
    version=settings.app_version,
    description=(
        "Industrial 1D Roll Slitting (OR-Tools CP-SAT) and 2D Guillotine Sheet Cutting "
        "(rectpack + Kerf + Grain Direction) Optimization Microservice."
    ),
)

app.add_middleware(_ArrivalTimestampMiddleware)
app.include_router(optimization_router)


@app.get("/health", tags=["System"])
def health_check() -> dict[str, str]:
    return {
        "status": "healthy",
        "service": settings.app_name,
        "version": settings.app_version,
    }
