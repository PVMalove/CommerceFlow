FROM ghcr.io/astral-sh/uv:0.12.21 AS uv
FROM python:3.12-slim-bookworm
COPY --from=uv /uv /uvx /bin/
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg ca-certificates \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --create-home --uid 10001 support \
    && mkdir -p /models && chown support:support /models
WORKDIR /app
ENV UV_LINK_MODE=copy PATH="/app/.venv/bin:$PATH" PYTHONDONTWRITEBYTECODE=1
COPY pyproject.toml uv.lock ./
# Whisper imports Triton only for CUDA kernels. This worker runs on CPU.
RUN --mount=type=cache,target=/root/.cache/uv \
    uv sync --locked --no-dev --no-install-project --no-install-package triton
COPY transcription.py ./
USER support
EXPOSE 8090
CMD ["uvicorn", "transcription:app", "--host", "0.0.0.0", "--port", "8090", "--no-access-log"]
