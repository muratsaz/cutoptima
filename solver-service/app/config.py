from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    model_config = SettingsConfigDict(env_file=".env", extra="ignore")

    app_name: str = "CutOptima Solver Service"
    app_version: str = "1.0.0"
    solver_api_key: str = "cutoptima-dev-solver-key-change-me"
    require_api_key: bool = False
    solver_log_level: str = "INFO"


settings = Settings()
