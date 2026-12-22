from fastapi import APIRouter, Depends, HTTPException, status

from app.models.cutting_2d import Solve2DRequest, Solve2DResponse
from app.models.slitting_1d import Solve1DRequest, Solve1DResponse
from app.security import verify_api_key
from app.solvers.solver_1d import solve_1d_slitting
from app.solvers.solver_2d import solve_2d_cutting

router = APIRouter(prefix="/api/v1", tags=["Optimization"])


@router.post(
    "/solve/1d",
    response_model=Solve1DResponse,
    dependencies=[Depends(verify_api_key)],
    summary="Optimize 1D Roll Slitting (Mother Roll -> Child Rolls)",
)
def solve_1d_endpoint(request: Solve1DRequest) -> Solve1DResponse:
    try:
        return solve_1d_slitting(request)
    except ValueError as exc:
        raise HTTPException(
            status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
            detail=str(exc),
        ) from exc


@router.post(
    "/solve/2d",
    response_model=Solve2DResponse,
    dependencies=[Depends(verify_api_key)],
    summary="Optimize 2D Guillotine Sheet Cutting with Kerf & Grain Direction",
)
def solve_2d_endpoint(request: Solve2DRequest) -> Solve2DResponse:
    try:
        return solve_2d_cutting(request)
    except ValueError as exc:
        raise HTTPException(
            status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
            detail=str(exc),
        ) from exc
