from fastapi import FastAPI

from app.api.routes import router as optimization_router
from app.config import settings

app = FastAPI(
    title=settings.app_name,
    version=settings.app_version,
    description=(
        "Industrial 1D Roll Slitting (OR-Tools CP-SAT) and 2D Guillotine Sheet Cutting "
        "(rectpack + Kerf + Grain Direction) Optimization Microservice."
    ),
)

app.include_router(optimization_router)


@app.get("/health", tags=["System"])
def health_check() -> dict[str, str]:
    return {
        "status": "healthy",
        "service": settings.app_name,
        "version": settings.app_version,
    }
